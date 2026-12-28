using System;
using System.Globalization;
using System.Runtime.Versioning;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using InnerNet;
using UnityEngine;

namespace EHR.PrivateHost;

[BepInPlugin("local.ehr.ai.privatehost", "EHR AI Cockpit", "1.1.0")]
[BepInDependency("com.gurge44.endlesshostroles", "8.1.2")]
[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin : BasePlugin
{
    private static SessionMap map;
    private static readonly Version TargetVersion = new Version(8, 1, 2);
    private Harmony patches;
    private static long round;
    private static uint ship;
    private static Room lastLocal;
    private static int gapWarnings;
    private static long session = 1;
    private static bool introSeen, active;
    private static readonly Slot[] slots = new Slot[SessionMap.Slots];
    private static readonly Registration[] requests = new Registration[SessionMap.Slots];

    public override void Load()
    {
#if EHR_DROPIN
        if (!OperatingSystem.IsWindows() || !global::EHR.Main.Version.Equals(TargetVersion)) return;
        var run = Guid.NewGuid();
        localRun = run;
#else
        // The isolated launcher must provide an explicit fresh session ID.
        if (!Guid.TryParseExact(Environment.GetEnvironmentVariable("EHRAI_PRIVATE_RUN"), "D", out var run)
            || run == Guid.Empty || !OperatingSystem.IsWindows()) return;
#endif
        for (int i = 0; i < slots.Length; ++i) slots[i] = new Slot(i);
        map = new SessionMap(run, Environment.ProcessId, true);
        patches = new Harmony("local.ehr.ai.privatehost");
        try
        {
            InstallPersonalObservers();
            InstallSubmerged();
            BedPositionUpdates.Install(patches);
            patches.Patch(AccessTools.Method(typeof(SpawnInMinigame), nameof(SpawnInMinigame.Begin)),
                postfix: new HarmonyMethod(typeof(PrivateHostPlugin), nameof(AirshipMenu)));
            InstallDoorOverlay();
#if EHR_DROPIN
            // A local host can press Leave Game without OnDisconnected.
            // Announce the end before the guest transports are torn down.
            patches.Patch(AccessTools.Method(typeof(AmongUsClient), "ExitGame"),
                prefix: new HarmonyMethod(typeof(PrivateHostPlugin), nameof(LeavingLocal)));
#endif
            patches.Patch(AccessTools.Method(typeof(AmongUsClient), "OnDisconnected"),
                prefix: new HarmonyMethod(typeof(PrivateHostPlugin), nameof(Disconnected)));
            patches.Patch(AccessTools.Method(typeof(PlayerControl), "FixedUpdate"),
                postfix: new HarmonyMethod(typeof(PrivateHostPlugin), nameof(Observe)));
#if !EHR_DROPIN
            if (Environment.GetEnvironmentVariable("EHRAI_LOCAL_CONTROLS") == "1")
#endif
            {
                InstallQuietVote();
                panel = new ControlDesk(run);
                AddComponent<PrivateControls>();
                Log.LogInfo("Private AI crew controls enabled");
            }
        }
        catch { Unload(); throw; }
        Log.LogInfo("Local observation helper enabled");
    }

    public override bool Unload()
    {
        LeaveRoom();
        panel?.Dispose();
        panel = null;
        RestoreLobbySeats();
        var old = map;
        map = null;
        try { patches?.UnpatchSelf(); }
        finally
        {
            patches = null;
            old?.Dispose();
            ship = 0;
            round = 0;
            introSeen = active = false;
        }
        return true;
    }

#if EHR_DROPIN
    private static bool leavingLocal;

    private static void LeavingLocal(AmongUsClient __instance)
    {
        try
        {
            if (!__instance || !__instance.AmHost || __instance.NetworkMode != NetworkModes.LocalGame ||
                map == null || lastLocal.Version != Room.WireVersion ||
                lastLocal.Session != session || lastLocal.Host != __instance.ClientId) return;
            Disconnected();
            leavingLocal = lastLocal.Version == 0;
            if (leavingLocal) events?.LogInfo("Local host closed the room");
        }
        catch (Exception ex) { Warn("leaving", ex, Environment.TickCount64); }
    }
#endif

    private static void Disconnected()
    {
        RestoreLobbySeats();
        if (map == null || lastLocal.Version == 0) return;
        try
        {
            Clear();
            map.Publish(lastLocal with { Tick = Environment.TickCount64, Occupied = 0, Phase = RoomPhase.Closed });
            ++session;
            lastLocal = default;
        }
        catch (Exception ex) { Warn("closed", ex, Environment.TickCount64); }
    }

    // Diagnostic only. Keep the cause of a lost countdown identity distinct
    // from a slow frame. No player data or new permission enters the map.
    private static long nextIntroNotice;
    private static int introNotices;
    private static void IntroReset(string reason)
    {
        if (!watchRoom || lastLocal.Phase is not (RoomPhase.Countdown or RoomPhase.Intro) ||
            introNotices >= 12) return;
        long now = Environment.TickCount64;
        if (now < nextIntroNotice) return;
        nextIntroNotice = now + 1000;
        ++introNotices;
        try { events?.LogInfo($"Local intro reset phase={lastLocal.Phase} cause={reason} gapMs={now - lastLocal.Tick}"); }
        catch { } // Diagnostics must never prevent revocation.
    }

    private static void Clear(string reason = "closed")
    {
        IntroReset(reason);
        LeaveRoom();
        map.Publish(default(Room));
        for (int i = 0; i < slots.Length; ++i)
        {
            slots[i].Reset();
            map.Publish(i, default);
            map.PublishMatch(i, null);
        }
        ship = 0;
        introSeen = active = false;
    }

    // Scoped to the explicit private Local host. Losing window focus
    // must not suspend Unity's update loop while guests are connected.
    // Restore the process setting on leaving the room. Never change an
    // OS power policy, an acknowledgement timeout or a permission age.
    private static bool watchRoom, changedBackground, lastFocus, statsFault;
    private static long lastPulse, maxHostGap;
    private static int pulseCount;
    private const int MaxPulses = 640;

    private static void LeaveRoom()
    {
        DisarmQuietVote();
        PlaceModeLabel(false);
        if (!watchRoom) return;
        watchRoom = false;
        BedPositionUpdates.Reset();
        hostFrames.Reset();
        if (changedBackground)
        {
            try { Application.runInBackground = false; }
            catch (Exception ex) { Warn("background-restore", ex, Environment.TickCount64); }
        }
        changedBackground = false;
        lastPulse = maxHostGap = 0;
    }

    private static void HostPulse(AmongUsClient client, Room room)
    {
        // Anonymous diagnostics only. Never send a connection statistic,
        // a clock sample or a focus flag to a guest or a language model.
        try
        {
            if (!watchRoom)
            {
                if (!Application.runInBackground)
                {
                    Application.runInBackground = true;
                    changedBackground = true;
                }
                watchRoom = true;
            }
            var focus = Application.isFocused;
            long gap = lastLocal.Version != 0 && lastLocal.Session == room.Session
                ? room.Tick - lastLocal.Tick : 0;
            maxHostGap = Math.Max(maxHostGap, gap);
            if (pulseCount >= MaxPulses || lastPulse != 0 && focus == lastFocus &&
                room.Phase == lastLocal.Phase && room.Occupied == lastLocal.Occupied &&
                gap < 200 && room.Tick - lastPulse < 10000) return;
            lastPulse = room.Tick;
            lastFocus = focus;
            ++pulseCount;
            var stats = client.connection?.Statistics;
            events?.LogInfo($"Local pulse t={room.Tick} focus={focus} background={Application.runInBackground} " +
                $"changed={changedBackground} seats={room.Occupied} phase={room.Phase} maxGapMs={maxHostGap} " +
                $"inBytes={stats?.TotalBytesReceived} outBytes={stats?.TotalBytesSent} retries={stats?.MessagesResent} " +
                hostFrames.Flush());
            maxHostGap = 0;
        }
        catch (Exception ex)
        {
            if (!statsFault) Warn("host-pulse", ex, room.Tick);
            statsFault = true;
        }
    }

    private static void Observe(PlayerControl __instance)
    {
        if (map == null || !__instance || !__instance.AmOwner) return;
        try
        {
            var c = AmongUsClient.Instance;
#if EHR_DROPIN
            // Preserve the closed heartbeat through the last FixedUpdate
            // of the outgoing ship. Only a new Local lobby can re-arm it.
            if (leavingLocal)
            {
                if (!c || !c.AmHost || c.NetworkMode != NetworkModes.LocalGame ||
                    c.GameState != InnerNetClient.GameStates.Joined || ShipStatus.Instance ||
                    !GameStartManager.InstanceExists || __instance.OwnerId != c.ClientId) return;
                leavingLocal = false;
            }
#endif
            if (!c || !c.AmHost || c.NetworkMode != NetworkModes.LocalGame ||
                __instance.OwnerId != c.ClientId || c.allClients == null)
            { Clear("local-host"); return; }
            if (!GameManager.Instance || GameManager.Instance.LogicOptions == null)
            { Clear("options-unavailable"); return; }
            // The map comes from the live ship, including a late random-map selection.
            // EHR's Hide And Seek is also a Normal lobby, unlike vanilla H&S.
            if (GameManager.Instance.LogicOptions.currentGameOptions?.GameMode != AmongUs.GameOptions.GameModes.Normal ||
                !global::EHR.Main.Version.Equals(TargetVersion) ||
                (int)global::EHR.Options.CurrentGameMode is < 1 or > 18)
            { Clear("profile"); return; }
            int seats = GameManager.Instance.LogicOptions.MaxPlayers;
            int count = c.allClients.Count;
            if (seats is < 1 or > 15 || count < 1 || count > seats) { Clear("seat-count"); return; }
            RoomPhase phase;
            if (c.GameState == InnerNetClient.GameStates.Joined &&
                (!GameStartManager.InstanceExists || ShipStatus.Instance))
            {
                Span<int> present = stackalloc int[count];
                for (int i = 0; i < count; ++i) present[i] = c.allClients[i].Id;
                if (!lastLocal.DepartingLobby(Environment.TickCount64, Environment.ProcessId,
                    session, c.ClientId, seats, RoomMembers.From(present)))
                { Clear("start-manager"); return; }
                // Never refresh lastLocal here. Repeated missing frames
                // cannot extend this window or authorize activity.
                map.Publish(default(Room));
                for (int i = 0; i < slots.Length; ++i)
                {
                    slots[i].ForgetMotion();
                    map.Publish(i, default);
                    map.PublishMatch(i, null);
                }
                return;
            }
            int selectedMap = GameManager.Instance.LogicOptions.MapId;
            if (c.GameState == InnerNetClient.GameStates.Joined)
            {
                selectedMap = Room.LobbyMap(selectedMap, global::EHR.Patches.GameOptionsMapPickerPatch.SetDleks);
                LobbyProfile(selectedMap, global::EHR.Options.CurrentGameMode);
                var state = GameStartManager.Instance.startState;
                phase = state is GameStartManager.StartingStates.Countdown or GameStartManager.StartingStates.Starting
                    ? RoomPhase.Countdown : RoomPhase.Lobby;
                if (ship != 0) { ship = 0; introSeen = active = false; }
            }
            else if (c.GameState == InnerNetClient.GameStates.Started)
            {
                uint current = ShipStatus.Instance ? ShipStatus.Instance.NetId : 0;
                if (current != 0 && ship != current)
                {
                    ship = current;
                    ++round;
                    introSeen = active = false;
                }
                if (!active && current != 0)
                {
                    if (!global::EHR.Main.IntroDestroyed) introSeen = true;
                    else if (introSeen && global::EHR.GameStates.IsInTask && __instance.CanMove && __instance.moveable)
                        active = true;
                }
                // IsInTask goes true as soon as the voting HUD disappears.
                // Ejection can still be on screen and the departing player
                // can remain in Cafeteria until EHR restores the roster.
                var exile = ExileController.Instance;
                bool between = exile && exile.isActiveAndEnabled || global::EHR.AntiBlackout.SkipTasks;
                phase = current == 0 || !active ? RoomPhase.Intro :
                    MeetingHud.Instance || between || !global::EHR.GameStates.IsInTask
                        ? RoomPhase.Meeting : RoomPhase.Playing;
            }
            else { Clear("game-state"); return; }

            long now = Environment.TickCount64;
            Span<int> ids = stackalloc int[count];
            for (int i = 0; i < count; ++i) ids[i] = c.allClients[i].Id;
            var members = RoomMembers.From(ids);
            if (members.Count != count || ids.IndexOf(c.ClientId) < 0)
            {
                // Loading or rebuilding a roster may temporarily invalidate
                // it. Do not clear the slot bindings needed after this frame.
                map.Publish(default(Room));
                return;
            }
            var room = new Room(now, Environment.ProcessId, Room.WireVersion, c.ClientId, seats, count, phase,
                ship, round, members, session, selectedMap, (int)global::EHR.Options.CurrentGameMode);
            room = room with { Extensions = MapClients.Bind(map, room) };
            for (int i = 0; i < slots.Length; ++i) requests[i] = map.Requested(i);
            room = HandleSeatChoice(room);
            if (room.Version == 0) { Clear("seat-change"); return; }
            HostPulse(c, room);
            TrackQuietVote(room);
            for (int i = 0; i < slots.Length; ++i)
            {
                var request = requests[i];
                bool valid = request.Valid(room, now);
                for (int j = 0; valid && j < slots.Length; ++j)
                    if (i != j && requests[j].Valid(room, now) &&
                        (request.Actor.Client == requests[j].Actor.Client ||
                         request.Actor.Owner == requests[j].Actor.Owner ||
                         request.Actor.Control == requests[j].Actor.Control)) valid = false;
                if (valid && request.Match == 2)
                {
                    map.Publish(i, slots[i].Departure(c, room, request));
                    map.PublishMatch(i, null);
                    continue;
                }
                if (request.Match is < 0 or > 1) valid = false;
                if (phase == RoomPhase.Playing &&
                    (request.ObserveUntil < now || request.ObserveUntil > now + 1000)) valid = false;
                if (!valid)
                {
                    if (phase == RoomPhase.Lobby) slots[i].Reset();
                    else slots[i].ForgetMotion();
                    map.Publish(i, default);
                    map.PublishMatch(i, null);
                    continue;
                }
                try
                {
                    var pose = slots[i].Observe(c, room, request);
                    map.Publish(i, pose);
                    if (pose.Request.Actor != request.Actor || request.Match != 1 ||
                        phase is not (RoomPhase.Playing or RoomPhase.Meeting)) map.PublishMatch(i, null);
                }
                catch (Exception ex)
                {
                    slots[i].OnError(ex, now);
                    map.Publish(i, default);
                    map.PublishMatch(i, null);
                }
            }
            map.Publish(room);
            // Diagnostic only. An interrupted VM or game loop can make
            // guests time out together. Never extend a grant over a gap.
            if (lastLocal.Version != 0 && lastLocal.Round == room.Round &&
                lastLocal.Phase is RoomPhase.Playing or RoomPhase.Meeting &&
                now - lastLocal.Tick >= 1000 && gapWarnings < 8)
            {
                ++gapWarnings;
                events?.LogWarning($"Local host update gap {now - lastLocal.Tick} ms");
            }
            lastLocal = room;
        }
        catch (Exception ex)
        {
            Warn("room", ex, Environment.TickCount64);
            // A failed Unity read must never leave a usable old sample.
            try { Clear("exception"); } catch { map = null; }
        }
    }

    private sealed partial class Slot
    {
        private readonly string label;
        private Identity bound;
        private Identity lastBound;
        private IntPtr character;
        private Vector2 anchor;
        private int sequence, ticks;
        private long since, last;
        private int layer = -1, physical;
        private Il2CppStructArray<RaycastHit2D> hits;
        public Slot(int slot)
        {
            index = slot;
            label = "EHRAI" + (slot + 1).ToString("D2", CultureInfo.InvariantCulture);
        }
        private Pose cached;
        public void ForgetMotion() { ticks = 0; since = last = 0; cached = default; }
        public void Reset() { ForgetMotion(); ResetLobby(); ResetMatch(); bound = default; character = IntPtr.Zero; layer = -1; }

        public Pose Departure(AmongUsClient client, Room room, Registration req)
        {
            if (lastBound != req.Actor) return default;
            for (int i = 0; i < client.allClients.Count; ++i)
                if (client.allClients[i].Id == req.Actor.Client) return default;
            Reset();
            return new Pose(req, room.Tick, -1, 0, 0, 0, 0, 0, 0);
        }

        public Pose Observe(AmongUsClient client, Room room, Registration req)
        {
            var id = req.Actor;
            PlayerControl p = null;
            bool ready = false;
            for (int i = 0; i < client.allClients.Count; ++i)
            {
                var entry = client.allClients[i];
                if (entry.Id != id.Client) continue;
                if (p) { IntroReset("duplicate"); Reset(); return default; }
                p = entry.Character;
                ready = entry.IsReady;
            }
            if (!p || !p.Data || p.AmOwner || p.OwnerId != id.Client ||
                p.Data.ClientId != id.Client || p.PlayerId != id.Player || p.NetId != id.Control ||
                p.Data.NetId != id.Info || !p.NetTransform || p.NetTransform.AmOwner ||
                p.NetTransform.OwnerId != id.Client || p.NetTransform.NetId != id.Transform ||
                !p.NetTransform.myPlayer || p.NetTransform.myPlayer.Pointer != p.Pointer)
            { if (bound == id) IntroReset("identity"); Reset(); return default; }
            if (p.Data.Disconnected)
            {
                // EHR 8.0.3 OnGameStartedPatch temporarily sets this for every player
                // during role selection. Withhold all observations and permissions.
                // Only the same lobby-bound object can resume once the flag clears.
                if (room.Phase == RoomPhase.Intro && bound == id && character == p.Pointer)
                    ForgetMotion();
                else { if (bound == id) IntroReset("disconnected"); Reset(); }
                return default;
            }
            if (room.Phase is RoomPhase.Lobby or RoomPhase.Countdown)
            {
                if (id != bound || character != p.Pointer) Reset();
                if (p.Data.PlayerName != label) return default;
                lastBound = bound = id;
                character = p.Pointer;
                // A name ack admits only the remaining client initialization messages.
                // Wait for the host's actual completeness check before counting this seat.
                if (req.Match == 1 && (p.Data.IsIncomplete || p.Data.DefaultOutfit == null ||
                                      p.Data.DefaultOutfit.IsIncomplete))
                    return new Pose(req, room.Tick, -2, 0, 0, 0, 0, 0, 0);
                if (req.Match == 1 && room.Phase == RoomPhase.Lobby && room.Ship == 0)
                    return ObserveLobby(room, req, p);
                return new Pose(req, room.Tick, 0, 0, 0, 0, 0, 0, 0);
            }
            var n = p.NetTransform;
            if (bound == id && p.Pointer == character && req.Match == 1 && p.MyPhysics &&
                p.MyPhysics.OwnerId == id.Client && p.MyPhysics.NetId != 0)
            {
                if (room.Mode == (int)global::EHR.CustomGameMode.BedWars) BedPositionUpdates.Observe(room);
                // Prepare static routing during the introduction. Publishing
                // movement still requires the actual playing phase and own view.
                if (room.Phase == RoomPhase.Intro && room.Ship != 0 && room.Round > 0 &&
                    ready && n.body && !p.Data.IsDead && ShipStatus.Instance &&
                    ShipStatus.Instance.NetId == room.Ship)
                    SurveyFloor(p, room.Round, intro: true);
                int prompt = ready && !p.Data.IsDead ? Submarine.Boarding(room) : 0;
                if (prompt != 0)
                {
                    map.PublishMatch(index, null);
                    return new Pose(req, room.Tick, 0, 0, 0, 0, 0, 0, 0, Boarding: prompt);
                }
                var motion = room.Phase is RoomPhase.Playing or RoomPhase.Meeting
                    ? ObserveMatch(room, req, p, ready) : default;
                return new Pose(req, room.Tick, 0, 0, 0, 0, 0, 0, 0, Motion: motion);
            }
            if (bound == id && p.Pointer == character && room.Phase == RoomPhase.Intro && room.Ship != 0)
                return new Pose(req, room.Tick, 0, 0, 0, 0, 0, 0, 0);
            if (bound != id || p.Pointer != character || room.Phase != RoomPhase.Playing || !ready ||
                p.Data.IsDead || !n.body || !n.body.simulated || n.isPaused || !n.enabled ||
                !p.MyPhysics || p.MyPhysics.DoingCustomAnimation || p.inVent || p.onLadder ||
                !p.CanMove || !p.moveable || !p.Visible || !p.Collider || !p.Collider.enabled ||
                n.incomingPosQueue == null || n.incomingPosQueue.Count > 1 ||
                !(n.body.velocity.sqrMagnitude <= 0.0001f))
            { ForgetMotion(); return default; }
            Vector2 here = n.body.position;
            if (!(Vector2.Distance(here, p.transform.position) < 0.01f))
            { ForgetMotion(); return default; }
            if (ticks == 0 || sequence != n.lastSequenceId || room.Tick - last > 90 ||
                !(Vector2.Distance(anchor, here) <= 0.002f))
            {
                since = room.Tick;
                anchor = here;
                cached = default;
                sequence = n.lastSequenceId;
                ticks = 0;
            }
            last = room.Tick;
            if (++ticks < 10 || last - since < 250) return default;
            if (cached.Request.Actor == id && cached.Request.Round == room.Round &&
                cached.Request.Ship == room.Ship && cached.Tick <= last && last - cached.Tick < 50 &&
                cached.Speed == p.MyPhysics.TrueSpeed) return cached;
            int mask = Sweep(p);
            var board = ReadTasks(p);
            var marker = mask == 0 || board.Count == 0 ? default : ReadMarker(p, here, board);
            return cached = new Pose(req, last, sequence, here.x, here.y, p.MyPhysics.TrueSpeed,
                mask, ticks, (int)Math.Min(last - since, int.MaxValue), Tasks: board, Marker: marker);
        }

        private static readonly byte[] Types =
            { 5,12,6,11,0,8,2,4,9,10,7,13,3,18,15,7,21,7,1,7,7,14,14,14,14,14,14,14,14,60 };

        private static OwnTasks ReadTasks(PlayerControl p)
        {
            var info = p.Data.Tasks;
            var tasks = p.myTasks;
            if (info == null || tasks == null || info.Count is < 1 or > 30 || tasks.Count > 32)
                return default;
            Span<ulong> fields = stackalloc ulong[4];
            fields.Clear();
            uint seen = 0;
            foreach (var raw in tasks)
            {
                var item = raw ? raw.TryCast<NormalPlayerTask>() : null;
                if (!item) continue;
                if (!item.Owner || item.Owner.Pointer != p.Pointer || item.Id >= (uint)info.Count ||
                    item.Index is < 0 or >= 30 || Types[item.Index] != (byte)item.TaskType) return default;
                int i = (int)item.Id;
                var state = info[i];
                if ((seen & (1u << i)) != 0 || state == null || state.Id != item.Id ||
                    state.Complete != item.IsComplete) return default;
                seen |= 1u << i;
                bool first = item.TaskStep == 0 && item.TaskType switch
                {
                    TaskTypes.FuelEngines => item.StartAt == SystemTypes.Storage,
                    TaskTypes.DivertPower => item.StartAt == SystemTypes.Electrical,
                    TaskTypes.EmptyGarbage => item.StartAt == SystemTypes.Cafeteria,
                    TaskTypes.EmptyChute => item.StartAt == SystemTypes.LifeSupp,
                    TaskTypes.AlignEngineOutput => item.StartAt == SystemTypes.UpperEngine,
                    _ => false
                };
                byte entry = (byte)(item.Index | (first ? 64 : 0) | (state.Complete ? 128 : 0));
                fields[i / 8] |= (ulong)entry << (8 * (i % 8));
            }
            return seen == (1u << info.Count) - 1
                ? new OwnTasks(info.Count, fields[0], fields[1], fields[2], fields[3]) : default;
        }

        // Only a current personal marker. Never invoke CanUse or a Minigame on the host.
        private TaskMarker ReadMarker(PlayerControl p, Vector2 here, OwnTasks board)
        {
            var shipStatus = ShipStatus.Instance;
            if (!shipStatus || Constants.ShadowMask == 0 || hits == null) return default;
            var rooms = shipStatus.FastRooms;
            if (rooms == null) return default;
            Vector2 from = p.GetTruePosition();
            NormalPlayerTask chosen = null;
            Vector2 to = default;
            foreach (var task in p.myTasks)
            {
                var item = task ? task.TryCast<NormalPlayerTask>() : null;
                if (!item || item.Id >= board.Count || item.TaskStep != 0 || item.IsComplete ||
                    !item.Owner || item.Owner.Pointer != p.Pointer || !item.HasLocation || item.LocationDirty ||
                    (board.Entry((int)item.Id) & 63) != item.Index || !rooms.TryGetValue(item.StartAt, out var room) ||
                    !room || room.RoomId != item.StartAt) continue;
                var area = room.roomArea;
                if (!area || !area.enabled || !area.gameObject.activeInHierarchy || !area.OverlapPoint(from)) continue;
                var locations = item.Locations;
                if (locations == null || locations.Count != 1 || !(Vector2.Distance(from, locations[0]) <= 8f))
                    continue;
                if (chosen && Vector2.Distance(from, to) <= Vector2.Distance(from, locations[0])) continue;
                chosen = item;
                to = locations[0];
            }
            if (!chosen) return default;
            var all = shipStatus.AllConsoles;
            if (all == null || all.Length > 128) return default;
            global::Console target = null;
            for (int j = 0; j < all.Length; ++j)
            {
                var console = all[j];
                if (!console || !console.isActiveAndEnabled || !console.gameObject.activeInHierarchy ||
                    console.Room != chosen.StartAt || !(Vector2.Distance(to, console.transform.position) <= .001f) ||
                    !chosen.ValidConsole(console)) continue;
                var found = console.FindTask(p);
                if (!found || found.Pointer != chosen.Pointer || !found.Owner || found.Owner.Pointer != p.Pointer)
                    continue;
                if (target) return default;
                target = console;
            }
            if (!target || target.checkWalls || target.AllowImpostor) return default;
            var filter = new ContactFilter2D();
            filter.SetLayerMask(Constants.ShadowMask);
            filter.useTriggers = false;
            if (Physics2D.Linecast(from, to, filter, hits) != 0) return default;
            filter.SetLayerMask(Constants.ShipAndObjectsMask);
            int count = Physics2D.Linecast(from, to, filter, hits);
            if (count < 0 || count >= hits.Length) return default;
            float radius = target.UsableDistance;
            for (int i = 0; i < count; ++i)
            {
                var body = hits[i].collider;
                if (!body) return default;
                if (body.Pointer == p.Collider.Pointer) continue;
                if (count != 1 || !(hits[i].fraction > 0 && hits[i].fraction <= 1) ||
                    body.OverlapPoint(from) || !(Vector2.Distance(hits[i].point, to) <= radius)) return default;
            }
            Vector2 projected = here + (to - from);
            var marker = new TaskMarker((int)chosen.Id + 1, projected.x, projected.y, radius,
                target.onlyFromBelow ? 1 : 0);
            return marker.Matches((int)chosen.Id, here.x, here.y) ? marker : default;
        }

        private int Sweep(PlayerControl p)
        {
            var body = p.Collider;
            var shape = body.TryCast<CircleCollider2D>();
            if (!shape || Constants.ShipAndObjectsMask == 0 || Constants.ShipAndAllObjectsMask == 0) return 0;
            if (layer != body.gameObject.layer)
            {
                layer = body.gameObject.layer;
                physical = 0;
                for (int i = 0; i < 32; ++i)
                    if (!Physics2D.GetIgnoreLayerCollision(layer, i)) physical |= 1 << i;
            }
            var scale = shape.transform.lossyScale;
            float radius = shape.radius * Math.Max(Math.Abs(scale.x), Math.Abs(scale.y));
            Vector2 origin = shape.transform.TransformPoint(shape.offset);
            if (!(radius > 0 && radius < 1 && Vector2.Distance(origin, p.NetTransform.body.position) < 1))
                return 0;
            hits ??= new Il2CppStructArray<RaycastHit2D>(16);
            var filter = new ContactFilter2D();
            filter.SetLayerMask(physical | Constants.ShipAndObjectsMask | Constants.ShipAndAllObjectsMask);
            filter.useTriggers = false;
            int mask = 0;
            for (int bit = 1; bit <= 8; bit *= 2)
            {
                var direction = bit == 1 ? Vector2.left : bit == 2 ? Vector2.right :
                    bit == 4 ? Vector2.down : Vector2.up;
                int count = Physics2D.CircleCast(origin, radius + 0.04f, direction, filter, hits, 0.32f);
                if (count < 0 || count >= hits.Length) continue;
                bool clear = true;
                for (int i = 0; i < count; ++i)
                {
                    var other = hits[i].collider;
                    if (!other || other.Pointer != body.Pointer) { clear = false; break; }
                }
                if (clear) mask |= bit;
            }
            return mask;
        }
    }
}
