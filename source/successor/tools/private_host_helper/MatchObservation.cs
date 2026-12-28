using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using AmongUs.GameOptions;
using EHR.Modules;
using HarmonyLib;
using UnityEngine;
using E = global::EHR;
using Host = global::EHR.Main;
using Opt = global::EHR.Options;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private static BepInEx.Logging.ManualLogSource events;
    private sealed record Settings(IntPtr Player, uint Net, float Crew, float Imp, int Talk, int Vote,
        PersonalOptions Values);
    private static readonly Settings[] settings = new Settings[15];

    // The pinned mod uses internal extension members. Cache delegates to its
    // read-only button queries. Never call the action handlers as predicates.
    private static class Access
    {
        private static Type Module(string name) =>
            typeof(Host).Assembly.GetType("EHR." + name, true);
        private static T Bind<T>(string name, params Type[] extra) where T : Delegate
        {
            var args = new Type[extra.Length + 1];
            args[0] = typeof(PlayerControl);
            extra.CopyTo(args, 1);
            return Module("ExtendedPlayerControl").GetMethod(name, BindingFlags.Public | BindingFlags.Static,
                null, args, null).CreateDelegate<T>();
        }
        internal static readonly Func<PlayerControl, bool> Blocked = Bind<Func<PlayerControl, bool>>("IsRoleBlocked");
        internal static readonly Func<PlayerControl, bool> Kill = Bind<Func<PlayerControl, bool>>("CanUseKillButton");
        internal static readonly Func<PlayerControl, bool> Vent = Bind<Func<PlayerControl, bool>>("CanUseImpostorVentButton");
        internal static readonly Func<PlayerControl, int, bool> CanEnter =
            Bind<Func<PlayerControl, int, bool>>("CanUseVent", typeof(int));
        internal static readonly Func<PlayerControl, float> Range = Bind<Func<PlayerControl, float>>("GetKillDistance");
        internal static readonly Func<PlayerControl, bool> AbilityWait = Bind<Func<PlayerControl, bool>>("HasAbilityCD");
        internal static readonly Func<PlayerControl, bool> Judge = Bind<Func<PlayerControl, bool>>("UsesJudgeAbilityAsTrigger");
        internal static readonly Func<PlayerControl, bool> MeetingShift = Bind<Func<PlayerControl, bool>>("UsesMeetingShapeshift");
        private static Func<E.CustomRoles, bool> RoleCheck(string method) =>
            Module("CustomRolesHelper").GetMethod(method, BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(E.CustomRoles) }, null).CreateDelegate<Func<E.CustomRoles, bool>>();
        internal static readonly Func<PlayerControl, bool> PetAttack = Bind<Func<PlayerControl, bool>>("UsesPetInsteadOfKill");
        internal static readonly Func<E.CustomRoles, bool> PetSkill = RoleCheck("PetActivatedAbility");
        internal static readonly Func<E.CustomRoles, bool> VoteSelector = RoleCheck("CancelsVote");
        internal static readonly Func<PlayerControl, float> Charges = Bind<Func<PlayerControl, float>>("GetAbilityUseLimit");
        internal static readonly Func<PlayerControl, RoleTypes> Basis = Bind<Func<PlayerControl, RoleTypes>>("GetRoleTypes");
        internal static readonly Func<PlayerControl, PlayerControl> BodySource =
            Bind<Func<PlayerControl, PlayerControl>>("GetRealKiller");
        internal static readonly Func<PlayerControl, E.CustomRoleTypes> Faction =
            Bind<Func<PlayerControl, E.CustomRoleTypes>>("GetCustomRoleTypes");
        internal static readonly FieldInfo Reports = AccessTools.Field(Module("ReportDeadBodyPatch"), "CanReport");
        internal static readonly FieldInfo Ghosts = AccessTools.Field(Module("Modules.GhostRolesManager"), "AssignedGhostRoles");
        internal static string Ghost(byte actor)
        {
            if (Ghosts?.GetValue(null) is IDictionary assigned && assigned.Contains(actor) &&
                assigned[actor] is ITuple pair && pair[0] is E.CustomRoles ghost) return ghost.ToString();
            return "";
        }
        internal static bool Report(byte actor) =>
            Reports?.GetValue(null) is Dictionary<byte, bool> allowed && allowed.TryGetValue(actor, out bool can) && can;
    }

    private void InstallPersonalObservers()
    {
        events = Log;
        _ = Access.Kill;
        patches.Patch(AccessTools.Method(typeof(PlayerGameOptionsSender), "BuildGameOptions"),
            postfix: new HarmonyMethod(typeof(PrivateHostPlugin), nameof(OptionsBuilt)));
        patches.Patch(AccessTools.Method(typeof(ChatController), "AddChat",
            new[] { typeof(PlayerControl), typeof(string), typeof(bool) }),
            postfix: new HarmonyMethod(typeof(PrivateHostPlugin), nameof(Spoken)));
        patches.Patch(AccessTools.Method(typeof(PlayerControl), "MurderPlayer"),
            postfix: new HarmonyMethod(typeof(PrivateHostPlugin), nameof(Murdered)));
        patches.Patch(AccessTools.Method(typeof(E.Roles.Empress), nameof(E.Roles.Empress.OnVanish)),
            postfix: new HarmonyMethod(typeof(PrivateHostPlugin), nameof(SpellSwitched)));
        ObserveSnowballs();
        InstallModeFeedback();
    }

    // Observe options as sent. Calling BuildGameOptions ourselves would mutate mod state.
    private static void OptionsBuilt(PlayerGameOptionsSender __instance, IGameOptions __result)
    {
        if (map == null || __instance == null || __result == null) return;
        try
        {
            var player = __instance.player;
            if (player && player.AmOwner && quietRoster.Count > 0) ReadMeetingTimes(__result);
            if (!player || player.AmOwner || player.PlayerId >= settings.Length) return;
            bool bound = false;
            foreach (var slot in slots)
                if (slot.Matches(player)) { bound = true; break; }
            if (!bound) return;
            float Get(FloatOptionNames key) =>
                __result.TryGetFloat(key, out float value) && float.IsFinite(value) ? Math.Max(0, value) : 0;
            var opts = new PersonalOptions(Get(FloatOptionNames.KillCooldown), Get(FloatOptionNames.EngineerCooldown),
                Get(FloatOptionNames.EngineerInVentMaxTime), Get(FloatOptionNames.ShapeshifterCooldown),
                Get(FloatOptionNames.ShapeshifterDuration), Get(FloatOptionNames.PhantomCooldown),
                Get(FloatOptionNames.PhantomDuration), Get(FloatOptionNames.GuardianAngelCooldown),
                Opt.UsePets.GetBool(), __result.GetBool(BoolOptionNames.GhostsDoTasks),
                Get(FloatOptionNames.ScientistCooldown), Get(FloatOptionNames.ScientistBatteryCharge),
                Get(FloatOptionNames.TrackerDelay), Get(FloatOptionNames.TrackerDuration), Get(FloatOptionNames.TrackerCooldown),
                Get(FloatOptionNames.JudgeTaskRequirementPercentage), Get(FloatOptionNames.SpiritGuideCooldownSeconds));
            settings[player.PlayerId] = new Settings(player.Pointer, player.NetId, Get(FloatOptionNames.CrewLightMod),
                Get(FloatOptionNames.ImpostorLightMod), __result.GetInt(Int32OptionNames.DiscussionTime),
                __result.GetInt(Int32OptionNames.VotingTime), opts);
        }
        catch (Exception ex) { Warn("personal-options", ex, Environment.TickCount64); }
    }

    private static long warnAt, nextWaitingNotice;
    private static void Warn(string stage, Exception ex, long now)
    {
        if (now < warnAt) return;
        warnAt = now + 5000;
        events?.LogWarning("Private view unavailable (" + stage + ", " + ex.GetType().Name + ")");
    }

    private sealed partial class Slot
    {
        private readonly int index;
        private long revision, life, lastPage;
        private int motionFrame;
        private MatchView motionView;
        private Vector2 motionAnchor;
        private int waitingSequence, waitingCount;
        private long lastMotionTick;
        private int errors, step;
        private long noViewSince, nextWarning, heldSince, nextMotionNotice;
        private bool observedInVent;
        private long ventExitAt;
        private string stateKey;
        private RoomPhase lastPhase;
        private long lastRound;
        private uint previousMeeting;
        private long meetingSince, votingSince;
        public bool Matches(PlayerControl p) => bound.Control == p.NetId && bound.Player == p.PlayerId &&
            character == p.Pointer && bound.Client == p.OwnerId;
        public void OnError(Exception ex, long now)
        {
            ++errors;
            motionView = null;
            ForgetMotion();
            lastPage = now;
            Warn("step-" + step, ex, now);
        }
        private void ResetMatch()
        {
            stateKey = null;
            motionView = null;
            spellOwner = null;
            spellSwitches = 0;
            noViewSince = nextWarning = heldSince = nextMotionNotice = 0;
            observedInVent = false;
            ventExitAt = 0;
            lastPage = meetingSince = votingSince = lastRound = 0;
            previousMeeting = 0;
            lastPhase = RoomPhase.Closed;
        }

        private MotionSample ObserveMatch(Room room, Registration req, PlayerControl p, bool ready)
        {
            step = 1;
            // The first per-player settings can arrive after the intro.
            // Treat them as a prerequisite alongside physics and role data,
            // including on the shorter motion-only updates.
            var own = p.PlayerId < settings.Length ? settings[p.PlayerId] : null;
            bool awaitingOptions = own == null || own.Net != p.NetId || own.Player != p.Pointer;
            if (!ready || !ShipStatus.Instance || ShipStatus.Instance.NetId != room.Ship ||
                !p.NetTransform.body || !Host.PlayerStates.TryGetValue(p.PlayerId, out var st) || st.Role == null ||
                awaitingOptions)
            {
                ForgetMotion();
                motionView = null;
                map.PublishMatch(index, null);
                if (noViewSince == 0)
                {
                    noViewSince = room.Tick;
                    if (index == 0 && awaitingOptions) events?.LogInfo("Waiting for guest settings");
                }
                else if (room.Tick - noViewSince >= 1500 && room.Tick >= nextWarning)
                {
                    string missing = !ready ? "ready" : !ShipStatus.Instance || ShipStatus.Instance.NetId != room.Ship
                        ? "ship" : !p.NetTransform.body ? "physics" : awaitingOptions ? "no-options" : "personal-state";
                    // Waiting for EHR to finish its per-player sync is a
                    // normal state. Don't fabricate an exception or throttle
                    // a real exception that happens during startup.
                    if (room.Tick >= nextWaitingNotice)
                    {
                        long delay = room.Tick - noViewSince;
                        string message = $"Waiting for private view ({missing}, {delay} ms)";
                        if (delay >= 10000) events?.LogWarning(message);
                        else events?.LogInfo(message);
                        nextWaitingNotice = room.Tick + 5000;
                    }
                    nextWarning = room.Tick + 10000;
                }
                return default;
            }
            if (index == 0 && noViewSince > 0)
                events?.LogInfo($"Guest view ready after {room.Tick - noViewSince} ms");
            noViewSince = 0;
            Discover(room.Round);
            bool meeting = room.Phase == RoomPhase.Meeting;
            bool dead = p.Data.IsDead;
            if (room.Phase != lastPhase || room.Round != lastRound)
            {
                lastPhase = room.Phase;
                lastRound = room.Round;
                observedInVent = false;
                ventExitAt = 0;
                lastPage = 0;
                motionView = null;
                heldSince = lastMotionTick = 0;
                ForgetMotion();
            }
            var pos = p.NetTransform.body.position;
            string hold = meeting ? "meeting" : MovementHold(p, pos, dead);
            bool movable = hold == null;
            // A vent exit and permission to walk are two different observations.
            // Emit one local diagnostic, without changing physics or the guest view.
            if (meeting || dead || p.inVent) ventExitAt = 0;
            else if (observedInVent) ventExitAt = room.Tick;
            observedInVent = !meeting && !dead && p.inVent;
            if (ventExitAt != 0 && (movable || room.Tick - ventExitAt >= 3000))
            {
                events?.LogInfo($"Private vent exit slot {index + 1} after {room.Tick - ventExitAt} ms ({hold ?? "movable"})");
                ventExitAt = 0;
            }
            if (hold is not ("unsettled-queue" or "velocity" or "transform")) heldSince = 0;
            else if (heldSince == 0 || room.Tick - lastMotionTick is < 0 or > 180 ||
                Vector2.Distance(motionAnchor, pos) > .003f ||
                waitingSequence != p.NetTransform.lastSequenceId ||
                waitingCount != (p.NetTransform.incomingPosQueue?.Count ?? -1))
            {
                // An occupied queue is expected during a continuous walk.
                // Diagnose only a queue that isn't actually moving the body.
                waitingSequence = p.NetTransform.lastSequenceId;
                waitingCount = p.NetTransform.incomingPosQueue?.Count ?? -1;
                motionAnchor = pos;
                heldSince = room.Tick;
            }
            bool parked = false;
            WaitingTail waiting = null;
            if (hold == "unsettled-queue" && heldSince > 0 && room.Tick - heldSince >= 625)
            {
                waiting = TailAtRest(p, pos, room.Tick - heldSince, out parked);
                if (parked) movable = true;
            }
            if (heldSince > 0 && room.Tick - heldSince >= 750 && room.Tick >= nextMotionNotice)
            {
                // No coordinates or role data. Report a persistent local wait
                // without changing clearance or accepting the interrupted step.
                nextMotionNotice = room.Tick + 20000;
                string detail = hold;
                var queued = p.NetTransform.incomingPosQueue;
                if (queued != null && queued.Count is > 1 and <= 32)
                {
                    // Only distance buckets for this receiver, never a path,
                    // another actor's state or a reason to issue another move.
                    int count = queued.Count;
                    float gap = Vector2.Distance(pos, queued.Peek());
                    string head = gap < .01f ? "at-rest" : gap < .1f ? "near" : "distant";
                    string state = parked ? "parked" : waiting != null ? "trailing" :
                        p.NetTransform.body.velocity.sqrMagnitude > .0001f ? "velocity" : "unverified";
                    detail += $", {count} samples, head {head}, {state}";
                }
                events?.LogInfo($"Private motion wait for slot {index + 1} ({detail})");
            }
            lastMotionTick = room.Tick;
            if (movable && !dead) SurveyFloor(p, room.Round);
            if (movable) Sample(p, pos, room.Tick);
            else ForgetMotion();
            // Spread expensive personal page construction across frames in large rooms.
            // Motion and authority still refresh every tick. Never defer the first view.
            long period = meeting ? 180 : 110;
            long offset = index * period / 14;
            bool defer = room.Occupied >= 10
                ? (room.Tick + offset) / period == (lastPage + offset) / period
                : room.Tick - lastPage < period;
            if (lastPage != 0 && defer)
                return MeasureMotion(room, req, p, pos, dead, hold);
            lastPage = room.Tick;
            step = 2;
            var powers = Powers(p, st, own.Values, dead, meeting, movable);
            string key = string.Join("/", powers.Role, powers.Basis, powers.Ghost, powers.Faction,
                string.Join(",", powers.Modifiers), dead, room.Round, (int)room.Phase);
            if (key != stateKey)
            {
                stateKey = key;
                ++life;
            }
            Vector2 feet = p.GetTruePosition();
            var shift = pos - feet;
            int color = p.Data.DefaultOutfit.ColorId;
            step = 3;
            Debate debate = meeting ? ReadMeeting(p, own, powers, room.Tick) : null;
            if (!meeting) previousMeeting = 0;
            step = 4;
            bool asleep = !meeting && !dead && Array.IndexOf(powers.Modifiers, "Sleep") >= 0 &&
                E.Utils.IsActive(SystemTypes.Electrical);
            float radius = !meeting && !p.inVent && !asleep ? Sight(p, own, powers.Basis, st.IsBlackOut) : 0;
            var nearby = radius > 0 ? See(p, powers, feet, shift, radius) : Array.Empty<Encounter>();
            var bodies = radius > 0 && !dead ? Remains(p, feet, shift, radius) : Array.Empty<BodyMarker>();
            step = 5;
            string area = meeting ? "" : RoomName(feet);
            step = 6;
            bool emergency = false;
            var alarms = meeting || dead ? Array.Empty<Crisis>() : ReadAlarms(p, feet, shift, out emergency);
            bool sab = !meeting && powers.Sabotage && !emergency && SabotageReady();
            step = 7;
            var tasks = meeting || !powers.Tasks ? Array.Empty<Duty>() : Duties(p, feet, shift);
            step = 8;
            var button = !meeting && !emergency && powers.Report ? Button(p, feet, shift) : null;
            var passages = !meeting && (powers.Vent || p.inVent) ? Vents(p, feet, shift) : Array.Empty<Passage>();
            int inside = p.inVent ? Inside(p.PlayerId) : -1;
            step = 9;
            var signals = ReadRole(room, req, p, st, powers, nearby, debate);
            var personal = PersonalField(p, meeting, nearby, feet,
                Array.IndexOf(powers.Modifiers, "Blind") < 0 ? radius : 0);
            if (!meeting && !dead && !p.inVent) personal = WithPatches(personal, pos);
            var walk = movable && !asleep ? Surface(p, pos, room.Tick, dead, signals.Restricted, parked,
                personal.Cue?.StopAxes ?? 0, personal, area) : null;
            var cameras = meeting ? null : Cameras(p, feet, shift, asleep || st.IsBlackOut || radius <= 0 ||
                Array.IndexOf(powers.Modifiers, "Blind") >= 0, signals, walk);
            if (cameras?.Watching == true)
            {
                nearby = Array.Empty<Encounter>();
                bodies = Array.Empty<BodyMarker>();
                signals = signals with { Signs = Array.Empty<VisibleSign>(), Instrument = null };
            }
            var view = new MatchView(room.Tick, room.Round, room.Ship, (int)room.Phase, room.Host,
                req.Actor, ++revision, life, p.MyPhysics.NetId, dead, ready, p.inVent, inside, area, color, pos.x, pos.y,
                walk, powers, nearby, bodies, tasks, passages, alarms, button, debate, sab,
                debate == null ? -1 : Array.Find(debate.Players, x => x.Reporter)?.Id ?? -1, errors,
                ReadUse(p, powers, signals), cameras,
                !asleep && !signals.Hold && cameras?.Watching != true ? waiting : null, personal, SpawnPrompt(room, p));
            map.PublishMatch(index, view);
            motionView = view;
            step = 0;
            return MeasureMotion(room, req, p, pos, dead, hold);
        }

        // A physics sample is much cheaper than regenerating the entire
        // personal view at 50 Hz. Only sweep the actual feet as this guest's
        // playback buffer drains. Never move the body or modify the queue.
        private MotionSample MeasureMotion(Room room, Registration req, PlayerControl p, Vector2 pos,
            bool dead, string hold)
        {
            var page = motionView;
            if (room.Phase != RoomPhase.Playing || page == null || page.Dead != dead ||
                page.Actor != req.Actor || page.Ship != room.Ship || page.Round != room.Round ||
                page.Phase != (int)room.Phase || room.Tick - page.Tick is < 0 or > 150 ||
                page.InVent || page.Meeting != null || page.Uses?.Signals is not { } signals ||
                signals.Hold || !dead && Array.IndexOf(page.Powers.Modifiers, "Sleep") >= 0 &&
                    E.Utils.IsActive(SystemTypes.Electrical) ||
                hold is not (null or "unsettled-queue" or "velocity")) return default;

            var n = p.NetTransform;
            int queued = n.incomingPosQueue.Count;
            if (queued < 0 || queued > short.MaxValue) return default;
            int axes = 0, lengths = 0, separating = 0;
            float free = 0;
            bool sweep = queued is >= 0 and <= MotionSample.RefillWindow && ticks < 6;
            if (sweep)
            {
                if (dead) { axes = 15; lengths = WalkSurface.MaxTenths * 0x1111; free = MotionSample.MaxRadius; }
                else axes = ClearPath(p, out lengths, out separating, RestrictedArea(signals.Restricted),
                    true, out free, out _);
            }
            float speed = dead ? p.MyPhysics.GhostSpeed : p.MyPhysics.TrueSpeed;
            if (page.Field?.Cue?.StopAxes is > 0 and var stop)
            {
                int approach = 0;
                StopSignals(stop, ref axes, ref lengths, ref separating, ref approach);
                free = 0; // No diagonal or turn with an active stop direction.
            }
            return new MotionSample(page.Revision, page.Life, ++motionFrame, n.lastSequenceId,
                (short)queued, pos.x, pos.y, speed, Time.fixedDeltaTime, sweep ? axes : -1, lengths, separating, free);
        }

        // A short last packet can arrive after interpolation has gone idle.
        // Read the last accepted position. Never dequeue, snap, or write to
        // the host's transform. Only an unchanged, stopped buffer qualifies.
        private static WaitingTail TailAtRest(PlayerControl p, Vector2 pos, long heldMs, out bool parked)
        {
            parked = false;
            var n = p.NetTransform;
            var queue = n.incomingPosQueue;
            if (queue == null || queue.Count is < 2 or > MotionSample.RefillWindow ||
                !(n.body.velocity.sqrMagnitude <= .0001f) ||
                !(Vector2.Distance(pos, p.transform.position) < .01f) ||
                !(Vector2.Distance(pos, queue.Peek()) < .01f)) return null;
            var points = queue.ToArray();
            if (points == null || points.Length != queue.Count) return null;
            var last = pos;
            float furthest = 0;
            for (int i = 0; i < points.Length; ++i)
            {
                var next = points[i];
                if (!(Vector2.Distance(last, next) <= .105f)) return null;
                furthest = Math.Max(furthest, Vector2.Distance(pos, next));
                last = next;
            }
            parked = WaitingTail.AtRest(heldMs, points.Length, n.body.velocity.sqrMagnitude,
                Vector2.Distance(pos, p.transform.position), furthest);
            if (parked) return null;
            return new WaitingTail(n.lastSequenceId, (short)queue.Count, last.x, last.y);
        }

        private static string MovementHold(PlayerControl p, Vector2 pos, bool dead, bool lobby = false)
        {
            var n = p.NetTransform;
            if (!n.body.simulated || n.isPaused || !n.enabled) return "paused";
            if (p.MyPhysics.DoingCustomAnimation || p.inVent || p.walkingToVent || p.onLadder || p.inMovingPlat)
                return "animation";
            // CanMove also reads the local UI. Opening the host's task or
            // Haunt panel must not immobilize every remote player. Observe
            // has already verified this guest's identity and playing phase.
            // Retain the guest's own movement flag and every physics check.
            if (!p.moveable) return "movement-disabled";
            if (!p.CanMove)
            {
                var panel = Minigame.Instance;
                // The host's chat and Settings also gate CanMove, even for
                // a headless guest without those windows. Only disregard
                // that UI gate while the actual host window is open.
                var hud = HudManager.Instance;
                bool chat = hud && hud.Chat && hud.Chat.IsOpenOrOpening;
                var bg = E.ClientOptionItem.CustomBackground;
                bool settingsOpen = bg && bg.transform.parent && bg.transform.parent.gameObject.activeInHierarchy &&
                    bg.transform.parent.GetComponent<OptionsMenuBehaviour>() is { isActiveAndEnabled: true };
                var editor = lobby ? GameSettingMenu.Instance : null;
                bool editing = editor && editor.isActiveAndEnabled;
                if (p.AmOwner || (!chat && !settingsOpen && !editing && (!panel || !panel.isActiveAndEnabled)))
                    return "movement-disabled";
            }
            if (!dead && (!p.Collider || !p.Collider.enabled)) return "collider";
            if (n.incomingPosQueue == null || n.incomingPosQueue.Count > 1) return "unsettled-queue";
            if (!(n.body.velocity.sqrMagnitude <= 0.0001f)) return "velocity";
            return Vector2.Distance(pos, p.transform.position) < 0.01f ? null : "transform";
        }
        private void Sample(PlayerControl p, Vector2 here, long now)
        {
            int seq = p.NetTransform.lastSequenceId;
            if (ticks == 0 || seq != sequence || now - last > 120 || Vector2.Distance(anchor, here) > 0.002f)
            {
                since = now;
                anchor = here;
                sequence = seq;
                ticks = 0;
            }
            last = now;
            ++ticks;
        }
        private WalkSurface Surface(PlayerControl p, Vector2 pos, long now, bool dead, int forbidden, bool parked, int stopAxes,
            Playfield personal, string area)
        {
            int axes = 0, lengths = 0, separating = 0, approach = 0;
            var avoid = dead ? null : RestrictedArea(forbidden);
            if (ticks >= 6 && now - since >= 150)
            {
                if (dead) { axes = 15; lengths = WalkSurface.MaxTenths * 0x1111; }
                else axes = ClearPath(p, out lengths, out separating, avoid, false, out _, out approach);
            }
            if (stopAxes != 0) StopSignals(stopAxes, ref axes, ref lengths, ref separating, ref approach);
            float speed = dead ? p.MyPhysics.GhostSpeed : p.MyPhysics.TrueSpeed;
            return new WalkSurface(pos.x, pos.y, sequence, axes, speed, ticks, p.NetTransform.incomingPosQueue.Count,
                (int)Math.Min(now - since, int.MaxValue), dead ? "" : PassageChart(personal, area),
                Time.fixedDeltaTime, lengths, separating, avoid, approach, parked, field.Skeld ? null : grid,
                dead || ticks < 6 || now - since < 150 ? null : DoorPrompts(p, pos),
                dead || ticks < 6 || now - since < 150 ? null : TravelOptions(p, pos),
                dead || slopes.Length == 0 || Floor(lastRound).Length == 0 || personal.Mode == "Deathrace" ? null : slopes);
        }

        private static bool ImpBasis(string basis) => basis is "Impostor" or "Shapeshifter" or "Viper" or "Phantom";
        private static OwnPowers Powers(PlayerControl p, E.PlayerState st, PersonalOptions opts, bool dead,
            bool meeting, bool movable)
        {
            byte id = p.PlayerId;
            string ghost = dead ? Access.Ghost(id) : "";
            // GetGhostRoleBasis evaluates possible future assignments. The
            // recipient checks its delivered role independently before use.
            string basis = (dead ? p.Data.Role?.Role ?? RoleTypes.CrewmateGhost : Access.Basis(p)).ToString();
            string faction = Access.Faction(p).ToString();
            bool blocked = Access.Blocked(p);
            bool act = !meeting && !blocked && !dead;
            var mods = st.SubRoles.ConvertAll(role => role.ToString()).ToArray();
            if (dead && ghost == "" && Array.IndexOf(mods, "EvilSpirit") >= 0) ghost = "EvilSpirit";
            bool training = E.MeetingStates.FirstMeeting && Array.IndexOf(mods, "Trainee") >= 0;
            bool rookie = E.MeetingStates.FirstMeeting && Array.IndexOf(mods, "Rookie") >= 0;
            bool vent = act && !training && (basis == "Engineer" || Access.Vent(p));
            bool kill = act && !rookie && Access.Kill(p);
            bool tasks = !meeting && (!dead || opts.GhostTasks) && E.Utils.HasTasks(p.Data, false);
            bool sab = !meeting && !blocked && !training &&
                (!dead || !Opt.DeadImpCantSabotage.GetBool()) &&
                (st.Role.CanUseSabotage(p) || Array.IndexOf(mods, "Mischievous") >= 0);
            bool report = act && !p.inVent && !Opt.DisableMeeting.GetBool() && Access.Report(id) &&
                (!Opt.DisableReportWhenCC.GetBool() || !E.Camouflage.IsCamouflage);
            float uses = Access.Charges(p);
            Host.KillTimers.TryGetValue(id, out float remaining);
            bool ready = !blocked && !(training && basis is "Shapeshifter" or "Phantom") && !Access.AbilityWait(p);
            bool shifted = Host.CheckShapeshift.TryGetValue(id, out bool changed) && changed;
            var allies = new List<TeamMember>();
            foreach (var other in Host.AllPlayerControlsToList)
            {
                if (!other || !other.Data || other.Data.Disconnected || other.PlayerId == id ||
                    other.PlayerId >= 15 || dead) continue;
                bool visible = faction == "Impostor" && ImpBasis(basis) &&
                    ImpBasis(E.Utils.GetRoleMap(id, other.PlayerId).Item1.ToString());
                if (visible || faction == "Coven" && E.Utils.KnowsTargetRole(p, other) &&
                    Access.Faction(other).ToString() == "Coven")
                    allies.Add(new TeamMember(other.PlayerId, other.Data.DefaultOutfit.ColorId));
            }
            return new OwnPowers(st.MainRole.ToString(), mods, faction, basis, tasks, kill, sab, vent,
                report, act && opts.Pets && !training, ready, float.IsFinite(uses) ? uses : -1, Math.Max(remaining, 0f),
                Access.Range(p), shifted, Host.Invisible.Contains(id), !movable, ghost, allies.ToArray(), "", opts);
        }
    }
}
