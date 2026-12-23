using System.Runtime.Versioning;
using EHR.PrivateHost;

namespace EHR.LightweightTransport;

[SupportedOSPlatform("windows")]
internal sealed partial class PrivateMatchClient
{
    private sealed record Effect(Input Command, MatchView Before, uint Target, long Deadline);
    private readonly List<Effect> waiting = [];
    private readonly HashSet<(string Kind, int Target)> uncertain = [];
    private Guid effectOwner;
    private long effectRound, effectLife, abilityAt, chatAt, attackAt, nextInput, ventAt, petOff;
    private uint ballot, discussion;
    private string previousBasis = "", previousRole = "";
    private bool previouslyDead;
    private ushort overrule;
    private int chatCount;
    private string[] codes = [];
    private sealed record Aim(long Life, uint Control, float X, float Y, long Tick);
    private Aim? sight;

    private void Locked(ref bool busy) => busy = viewing != null || panel != null || closePanel != null || second != null ||
        waiting.Any(w => w.Command.Kind is "report" or "emergency" or "vent" or "exit_vent" or "vent_move");
    private void InterruptWork(long now)
    {
        ResetPanel("cancelled");
        if (viewing != null) viewing.Cancel = true;
    }

    private void WorkStatus(ref Work? current, ref object? details)
    {
        if (panel is { } work)
            current = new(work.Request.Kind, work.Request.Target, work.Stage, "interacting", work.Until);
        if (viewing is { } watch)
            current = new("watch_cams", -1, watch.Request.Number, "interacting", watch.Until);
        if (sample is not { } v || v.Uses == null) return;
        var u = v.Uses;
        details = new
        {
            Tasks = ProgressView(v), u.Judge, u.SelectMeeting, u.Pet, u.Sabotages,
            BusyScanner = reactorClue?.Side ?? -1,
            Signals = u.Signals,
            Codes = codes,
            AbilityAt = abilityAt, AttackAt = attackAt, ChatAt = chatAt, VentAt = ventAt,
            Awaiting = waiting.Select(e => e.Command.Kind).Distinct().ToArray(),
            Uncertain = uncertain.Select(e => new { e.Kind, e.Target }).ToArray()
        };
    }

    private void ResetEffects(string why, bool phase)
    {
        if (why is "end" or "new-identity" or "disconnected")
        {
            deferredClose = null;
            camerasAfter = 0;
        }
        if (viewing != null)
        {
            if (why is "end" or "new-identity" or "disconnected") FinishWatching("cancelled", why);
            else viewing.Cancel = true;
        }
        reactorClue = null;
        // A hand already on the glass needs no repeated input. Revoke
        // every pending command. Recheck only the outstanding receipt.
        if (!phase && why is ("host-unavailable" or "observation") &&
            panel is { Type: 16, Held: true } held)
            held.RecheckSince ??= Environment.TickCount64;
        else ResetPanel(why);
        // A sent task may be waiting for the host when an ending arrives.
        // Settle it under this identity. A meeting or pause can still resume
        // the same assignment and must preserve its single-send receipt.
        if (why is "end" or "new-identity" or "disconnected")
        {
            interruptedStation = null;
            RetireTaskReceipts(why);
            nextPanel = lastSubmit = 0;
        }
        second = null;
        if (phase) sight = null;
        if (phase) { closePanel = null; petOff = 0; codes = []; }
        foreach (var e in waiting.ToArray())
        {
            if (why is "phase" or "observation" or "sync" or "life" or "roster-mismatch")
            {
                // Only look for a receipt. No pending action can reissue a request.
                continue;
            }
            ResultFor(e.Command.Id, e.Command.Kind, "unknown", why);
            uncertain.Add((e.Command.Kind, e.Command.Target));
            waiting.Remove(e);
        }
    }

    private static long Later(long now, float seconds, float minimum = .5f) =>
        now + (long)(1000 * Math.Clamp(seconds, minimum, 600));

    private static bool MenuChanged(RoleSignals? before, RoleSignals? after)
    {
        if (before == null || after == null) return false;
        static bool Mode(string s) => s is "tunnel-mark" or "revive-mode" or "report-mode" or
            "craft-menu" or "monitoring" or "room-read" or "identities" or "seed" or
            "sight-aligned" or "curse-resolved" or "dad-milk" or "dad-vision" or "spores" or
            "simon-do" or "simon-dont" or "support-spell" or "frost-spell" ||
            s.StartsWith("offer-", StringComparison.Ordinal) || s.StartsWith("seed-", StringComparison.Ordinal) ||
            s.StartsWith("seeds-", StringComparison.Ordinal) ||
            s.StartsWith("fireworks-", StringComparison.Ordinal) ||
            s.StartsWith("buff-", StringComparison.Ordinal) || s.StartsWith("recipe-", StringComparison.Ordinal) ||
            s.StartsWith("patrol-", StringComparison.Ordinal) ||
            s.StartsWith("crafted-", StringComparison.Ordinal);
        return before.Cues.Any(c => Mode(c) && !after.Cues.Contains(c) && c is "tunnel-mark" or "seed") ||
            after.Cues.Any(c => Mode(c) && !before.Cues.Contains(c));
    }

    internal static bool AnotherReporter(MatchView before, MatchView v) =>
        before.Actor == v.Actor && before.Round == v.Round && before.Ship == v.Ship &&
        before.Meeting == null && v.Phase == (int)RoomPhase.Meeting &&
        v.Meeting is { Phase: 1 or 2 or 3, Number: > 0 } hud &&
        v.Reported >= 0 && v.Reported != v.Actor.Player &&
        hud.Players.Count(p => p.Reporter) == 1 &&
        hud.Players.Any(p => p.Id == v.Reported && p.Reporter && !p.Disconnected);

    private void ObserveEffects(MatchView v, long now)
    {
        reactorClue = ReactorClue.Observe(reactorClue, v, now);
        ObserveTasks(v, now);
        bool reset = effectRound != v.Round || effectOwner != v.Actor.Owner;
        if (reset || effectLife != v.Life)
        {
            sight = null;
            uncertain.Clear();
            if (reset)
            {
                waiting.Clear();
                attackAt = abilityAt = chatAt = ventAt = now;
                nextInput = now + 350;
                overrule = 0;
                judged = false;
                commandsIn = selected = 0;
            }
            if (!reset && (previouslyDead != v.Dead || previousBasis != v.Powers?.Basis ||
                previousRole != v.Powers?.Role))
            {
                // sample already points at v. Compare against the last applied
                // powers so an old ability cannot authorize a converted actor.
                abilityAt = now + 800;
                attackAt = Math.Max(now + 800, Later(now, v.Powers?.Cooldown ?? 0));
                instrument = 0;
            }
            previousBasis = v.Powers?.Basis ?? "";
            previousRole = v.Powers?.Role ?? "";
            previouslyDead = v.Dead;
            effectRound = v.Round;
            effectOwner = v.Actor.Owner;
            effectLife = v.Life;
        }
        if (reset || v.Meeting is { } activeMeeting && discussion != activeMeeting.Number)
        {
            discussion = v.Meeting?.Number ?? 0;
            ballot = 0;
            chatCount = 0;
        }
        if (v.Powers is not { } p || v.Uses is not { } uses) return;
        foreach (var e in waiting.ToArray())
        {
            var cmd = e.Command;
            var old = e.Before;
            var oldUses = old.Uses!;
            string? proof = null;
            bool abilityChange = p.Role == old.Powers!.Role && (old.Powers.AbilityReady && !p.AbilityReady ||
                p.Charges >= 0 && old.Powers.Charges >= 0 && p.Charges + .001f < old.Powers.Charges);
            bool menu = p.Role == old.Powers!.Role && v.Life == old.Life &&
                MenuChanged(oldUses.Signals, uses.Signals);
            bool WorkshopChanged(string tag) =>
                p.Role == "Chemist" && old.Powers.Role == p.Role && v.Life == old.Life &&
                oldUses.Signals is { } prior && uses.Signals is { } current &&
                current.Cues.Any(c => c.StartsWith(tag, StringComparison.Ordinal) && !prior.Cues.Contains(c));
            if (p.Role == "Generator" && old.Powers.Role == p.Role && old.Life == v.Life &&
                cmd.Kind is "kill" or "vent" or "shift" or "sabotage" &&
                uses.Signals is { } budget && oldUses.Signals is { } original &&
                budget.Cues.Any(c => c.StartsWith("price-", StringComparison.Ordinal) && !original.Cues.Contains(c)) &&
                waiting.Count(x => x.Command.Kind is "kill" or "vent" or "shift" or "sabotage") == 1)
            {
                ResultFor(cmd.Id, cmd.Kind, "blocked", "insufficient-charge");
                waiting.Remove(e);
                continue;
            }
            bool muted = p.Role == "Silencer" && p.Role == old.Powers.Role && cmd.Target >= 0 &&
                uses.Signals?.Signs.Any(s => s.Player == cmd.Target && s.Badge == "marked") == true &&
                oldUses.Signals?.Signs.Any(s => s.Player == cmd.Target && s.Badge == "marked") == false;
            switch (cmd.Kind)
            {
                case "report": case "emergency":
                    if (v.Meeting != null && v.Reported == identity.Player &&
                        v.Meeting.Emergency == (cmd.Kind == "emergency")) proof = "reporter";
                    else if (AnotherReporter(old, v))
                    {
                        // Two witnesses can report on the same tick. Only the
                        // public reporter gets credit. Do not repeat our send.
                        ResultFor(cmd.Id, cmd.Kind, "cancelled", "other-reporter");
                        if (cmd.Grant.Life == v.Life) uncertain.Add((cmd.Kind, cmd.Target));
                        waiting.Remove(e);
                        continue;
                    }
                    else if (cmd.Kind == "report" && v.Meeting == null && old.Life == v.Life &&
                        p.Role == "Coroner" && uses.Signals?.Cues.Contains("trail-start") == true &&
                        oldUses.Signals?.Cues.Contains("trail-start") != true)
                        proof = "trail-recorded";
                    break;
                case "chat":
                    if (uses.Speech > oldUses.Speech && v.Meeting?.Number == old.Meeting?.Number &&
                        uses.SpeechMark.Length > 0 && uses.SpeechMark == UseState.Mark(cmd.Text))
                        proof = "public-chat";
                    break;
                case "role_quiz":
                    if (v.Meeting?.Number == old.Meeting?.Number && codes.Contains("quiz-correct"))
                        proof = "personal-answer";
                    break;
                case "role_sum":
                    if (v.Meeting?.Number == old.Meeting?.Number && v.Life == old.Life &&
                        old.Powers.Charges >= 0 && p.Charges >= old.Powers.Charges + .999f)
                        proof = "own-resource";
                    break;
                case "vitals": case "track":
                    if (uses.Signals?.Instrument?.Serial == serial) proof = "personal-screen";
                    break;
                case "vote":
                    if (v.Meeting is { OwnVote: true } debate && debate.Number == old.Meeting?.Number)
                        proof = "own-ballot";
                    break;
                case "double":
                case "kill":
                    if (uses.Murder > oldUses.Murder && uses.LastTarget == e.Target) proof = "death-observed";
                    else if (abilityChange) proof = "own-resource";
                    else if (p.Cooldown >= .8 && old.Powers.Cooldown <= 0) proof = "attack-timer";
                    else if (uses.Signals != null && oldUses.Signals != null && cmd.Target >= 0 &&
                        uses.Signals.Signs.FirstOrDefault(x => x.Player == cmd.Target) is { } mark &&
                        mark != oldUses.Signals.Signs.FirstOrDefault(x => x.Player == cmd.Target)) proof = "visible-sign";
                    break;
                case "sabotage":
                    if (v.Alarms.Any(a => a.System == cmd.Target) && !old.Alarms.Any(a => a.System == cmd.Target))
                        proof = "alarm-active";
                    else if (menu && p.Role == "Bargainer" && oldUses.Signals?.Cues.Contains("in-shop") == true)
                        proof = "own-display";
                    else if (menu && p.Role is "Mycologist" or "Simon") proof = "own-display";
                    else if (WorkshopChanged("process-")) proof = "own-display";
                    else if (abilityChange) proof = "own-resource";
                    break;
                case "vent": case "vent_move":
                    if (v.InVent && v.Inside == cmd.Target)
                    {
                        proof = "inside";
                        if (cmd.Kind == "vent") ventAt = now;
                    }
                    else if (abilityChange) proof = "own-resource";
                    break;
                case "exit_vent":
                    if (!v.InVent && v.Inside < 0) { proof = "outside"; ventAt = Later(now, p.Options.Engineer); }
                    break;
                case "shift": case "revert":
                    if (p.Shifted != old.Powers.Shifted) proof = "appearance";
                    else if (muted) proof = "visible-sign";
                    else if (menu) proof = "own-display";
                    else if (abilityChange) proof = "own-resource";
                    break;
                case "vanish": case "appear":
                    if (p.Invisible != old.Powers.Invisible) proof = "visibility";
                    else if (muted) proof = "visible-sign";
                    else if (menu) proof = "own-display";
                    else if (abilityChange) proof = "own-resource";
                    break;
                case "pet":
                    if (e.Target != 0 && uses.Murder > oldUses.Murder && uses.LastTarget == e.Target)
                        proof = "death-observed";
                    else if (WorkshopChanged("produced-")) proof = "workshop-output";
                    else if (menu) proof = "own-display";
                    else if (abilityChange) proof = "own-resource";
                    break;
                case "protect": case "judge": case "meeting_select":
                case "ability_vote":
                    if (abilityChange) proof = "own-resource";
                    break;
                default:
                    if (cmd.Kind.StartsWith("role_", StringComparison.Ordinal) && abilityChange) proof = "own-resource";
                    break;
            }
            if (proof != null)
            {
                string kind = proof == "death-observed" ? "kill" : cmd.Kind is "kill" or "double" ?
                    proof == "attack-timer" ? "attack" : "target-ability" :
                    proof == "trail-recorded" ? "investigation" :
                    cmd.Kind == "sabotage" && proof != "alarm-active" ? "role-ability" :
                    proof == "workshop-output" ? "production" : cmd.Kind;
                if (kind == "kill" && p.Options.Kill > 0)
                    attackAt = Math.Max(attackAt, Later(now, p.Options.Kill));
                ResultFor(cmd.Id, kind, "confirmed", proof);
                waiting.Remove(e);
            }
            else if (now > e.Deadline || old.Meeting != null && v.Meeting?.Number != old.Meeting.Number)
            {
                ResultFor(cmd.Id, cmd.Kind, "unknown", "unconfirmed");
                // Never retry an unclear result in this life. A new meeting,
                // conversion or death starts fresh permissions.
                if (cmd.Grant.Life == v.Life) uncertain.Add((cmd.Kind, cmd.Target));
                waiting.Remove(e);
            }
        }
    }

    private void AdvanceActions(MatchView v, long now, ref Send? send)
    {
        if (deferredClose != null && (send = UnregisterCamera(v, now)) != null) return;
        if (viewing != null)
        {
            send = StepCameras(v, now);
            return;
        }
        if (v.Uses == null || v.Powers == null || now < nextInput) return;
        if (second != null)
        {
            SecondClick(v, now, ref send);
            if (send != null || second != null) return;
        }
        if (petOff != 0 && now >= petOff && v.Meeting == null && !v.Dead)
        {
            petOff = 0;
            send = new(peer.CancelPet());
            return;
        }
        send = StepPanel(v, now);
        if (send != null) nextInput = now + 110;
    }

    private static bool Speech(string s) => s.Length is >= 2 and <= 100 && char.IsAsciiLetterOrDigit(s[0]) &&
        s.All(c => char.IsAsciiLetterOrDigit(c) || " !?.,'-()".Contains(c));

    private static bool SameAudience(Debate before, Debate now)
    {
        if (before.Number != now.Number || before.Players.Length != now.Players.Length) return false;
        foreach (var row in before.Players)
        {
            var current = now.Players.FirstOrDefault(x => x.Id == row.Id);
            if (current == null || row.Binding == 0 || row.Binding != current.Binding ||
                row.Color != current.Color || row.Disconnected != current.Disconnected || row.Dead != current.Dead)
                return false;
        }
        return true;
    }

    private static Encounter? Resolve(Input cmd, MatchView v)
    {
        if (cmd.Target < 0 || cmd.Target == v.Actor.Player) return null;
        var a = cmd.Grant.Snapshot.Nearby.FirstOrDefault(q => q.Id == cmd.Target && q.Visible);
        var b = v.Nearby.FirstOrDefault(q => q.Id == cmd.Target && q.Visible);
        return a != null && b != null && a.Control != 0 && a.Control == b.Control && a.Color == b.Color &&
            a.Targetable && b.Targetable && a.Ally == b.Ally ? b : null;
    }

    // A change in an addressed name colour can arrive between the proposal
    // and execution, including between two presses of a role's kill button.
    internal static bool HoldAttack(MatchView view, int subject)
    {
        var badge = view.Uses?.Signals?.Signs.FirstOrDefault(x => x.Player == subject)?.Badge;
        return badge is "friendly" or "cohort" || view.Powers?.Role == "Traitor" && badge == "rival";
    }

    // A support press and a hostile press are two different intentions
    // despite sharing the same game button. Recheck both views, including
    // the ability currently bound to it, before a friendly interaction.
    private static bool CanAssist(OwnPowers p, RoleSignals signals) =>
        p.Faction == "Coven" && !signals.PetAttack && !p.Modifiers.Contains("Bloodlust") &&
        p.Role switch
        {
            "Empress" => signals.Cues.Contains("support-spell"),
            "MoonDancer" or "PotionMaster" => true,
            "Shadow" or "Timelord" => !signals.Necronomicon,
            _ => false
        };

    // Snipe is one two-part use. Check the same identified player against
    // the fresh view, plus our actual starting point and the visible reticle.
    private bool SniperUse(Input cmd, MatchView v, Encounter? other, long now)
    {
        if (other == null || other.Ally || v.Nearby.Length != 1 || v.InVent || v.Dead || flight != null)
            return false;
        if (cmd.Number == 1)
            return sight == null && other.Distance > 1.9f && cmd.Kind != "revert";
        if (cmd.Number != 2 || sight == null || sight.Life != v.Life || sight.Control != other.Control ||
            now - sight.Tick is < 1400 or > 30000 || cmd.Kind == "shift" ||
            v.Uses?.Signals?.Cues.Contains("sight-aligned") != true) return false;
        float dx = v.X - sight.X, dy = v.Y - sight.Y;
        float magnitude = MathF.Sqrt(dx * dx + dy * dy);
        if (magnitude < .35f) return false;
        dx /= magnitude;
        dy /= magnitude;
        float x = other.X - v.X + dx, y = other.Y - v.Y + dy;
        float range = MathF.Sqrt(x * x + y * y);
        return range >= 1 && dx * x + dy * y >= .995f * range && Math.Abs(x * dy - y * dx) < .49f;
    }

    private void ActionInput(Input cmd, MatchView v, long now, ref bool handled, ref Send? send)
    {
        if (now < nextInput || second != null || v.Uses is not { } u || v.Powers is not { } p ||
            uncertain.Contains((cmd.Kind, cmd.Target)) || waiting.Any(x => x.Command.Kind == cmd.Kind) ||
            waiting.Count >= 6 || map.ReadMatch(slot)?.Revision != v.Revision ||
            cmd.Kind is not ("chat" or "role_guess" or "role_check" or "role_choose" or "role_alias" or
                "role_note" or "role_jail" or "role_phrase") &&
                cmd.Text.Length != 0) return;
        if (cmd.Kind is "role_note" or "role_jail" or "role_phrase" &&
            (!RoleWords(cmd.Text) || codes.Contains("silence"))) return;
        if (cmd.Kind is "task" or "repair")
        {
            handled = BeginPanel(cmd, v, now);
            return;
        }
        uint control = 0;
        byte[]? message = null;
        if (v.Meeting is { } meeting)
        {
            if (cmd.Grant.Meeting != peer.Meeting || cmd.Grant.Snapshot.Meeting is not { } issued ||
                issued.BallotPhase != meeting.BallotPhase || !SameAudience(issued, meeting) ||
                !v.Dead && !meeting.OpenChat && !meeting.CanVote ||
                v.Dead && cmd.Kind is not ("revenge" or "messenger" or "medium_answer")) return;
            bool candidate = meeting.Players.Any(x => x.Id == cmd.Target && !x.Dead && !x.Disconnected) &&
                cmd.Grant.Snapshot.Meeting!.Players.Any(x => x.Id == cmd.Target && !x.Dead && !x.Disconnected);
            switch (cmd.Kind)
            {
                case "chat" when meeting.OpenChat && chatAt <= now && !codes.Contains("silence") &&
                    (meeting.MessageLimit == 0 || chatCount < meeting.MessageLimit) && Speech(cmd.Text):
                    message = peer.Chat(cmd.Text);
                    chatAt = now + 3300;
                    ++chatCount;
                    break;
                case "vote" when meeting.OpenBallot && ballot != meeting.Number &&
                    (candidate || cmd.Target == 253 && meeting.CanSkip):
                    message = peer.Vote(cmd.Target);
                    ballot = meeting.Number;
                    break;
                case "judge" when meeting.CanVote && candidate &&
                    (u.Judge || !judged && u.Signals is { Overrule: true }) && p.AbilityReady &&
                    cmd.Target != identity.Player && abilityAt <= now:
                    message = peer.Overrule(cmd.Target, (ushort)((u.Signals?.JudgeBase ?? 1) + overrule++));
                    if (!u.Judge) judged = true;
                    abilityAt = now + 2600;
                    break;
                case "meeting_select" when meeting.CanVote && candidate && u.SelectMeeting &&
                    p.AbilityReady && cmd.Target != identity.Player && abilityAt <= now:
                    message = peer.MeetingSelection(cmd.Target);
                    abilityAt = now + 2600;
                    break;
                default: RoleMeeting(cmd, v, now, ref message); break;
            }
        }
        else if (v.Phase == (int)RoomPhase.Playing && peer.Meeting == 0)
        {
            if (!v.Dead && p.Modifiers.Contains("Sleep") && v.Alarms.Any(a => a.System == 7)) return;
            bool free = !v.InVent && !p.Immobile && flight == null;
            bool ability = free && p.AbilityReady && abilityAt <= now && !v.Dead;
            var target = Resolve(cmd, v);
            if (p.Role == "Silencer" && cmd.Kind is "shift" or "vanish" &&
                (target == null || target.Ally || HoldAttack(v, cmd.Target) ||
                 HoldAttack(cmd.Grant.Snapshot, cmd.Target) ||
                 cmd.Kind == "vanish" && (target.Distance > p.Range + 1 ||
                    v.Nearby.Any(x => x.Id != cmd.Target && x.Distance <= target.Distance + .12f)))) return;
            bool sniping = p.Role == "Sniper" && cmd.Kind is "pet" or "vanish" or "shift" or "revert";
            if (target is { Ally: false } && (sniping || cmd.Kind is "kill" or "double" ||
                    cmd.Kind == "pet" && u.Signals?.PetAttack == true) &&
                (HoldAttack(v, cmd.Target) || HoldAttack(cmd.Grant.Snapshot, cmd.Target))) return;
            if (sniping && !SniperUse(cmd, v, target, now)) return;
            switch (cmd.Kind)
            {
                case "vitals" when ability && p.Basis == "Scientist" && p.Options.VitalBattery > 0:
                case "track" when ability && p.Basis == "Tracker" && target != null && target.Distance <= 1.5f:
                    if (u.Signals is not { Blocked: false }) return;
                    instrument = cmd.Kind == "vitals" ? 1 : 2 + cmd.Target;
                    ++serial;
                    handled = true;
                    abilityAt = cmd.Kind == "vitals" ? Later(now, p.Options.VitalDelay + 1.3f) :
                        Later(now, p.Options.TrackDelay + p.Options.TrackDuration + p.Options.TrackCooldown);
                    waiting.Add(new(cmd, v, 0, Later(now, 3 + p.Options.TrackDelay)));
                    ResultFor(cmd.Id, cmd.Kind, "requested");
                    return;
                case "report" when !v.Dead && p.Report && !v.InVent && ResolveBody(cmd, v) is { Reachable: true } body:
                    message = peer.Report(body.Id);
                    break;
                case "emergency" when free && p.Report && v.Button?.Reachable == true &&
                    cmd.Grant.Snapshot.Button?.Reachable == true && v.Alarms.Length == 0:
                    message = peer.Report(255);
                    break;
                case "kill": case "double":
                    if (!free || v.Dead || !p.Kill || p.Cooldown > 0 || now < attackAt || target == null ||
                        u.Signals is not { Blocked: false } signals || u.ArmedTarget >= 0 ||
                        cmd.Number != (target.Ally ? 1 : 0) ||
                        target.Ally && (cmd.Kind != "kill" || !CanAssist(p, signals) ||
                            cmd.Grant.Snapshot.Powers is not { } grant || p.Role != grant.Role ||
                            cmd.Grant.Snapshot.Uses?.Signals is not { } prior || !CanAssist(grant, prior)) ||
                        !(target.Distance <= p.Range && p.Range > 0) ||
                        p.Modifiers.Contains("Dizzy") && v.Nearby.Count(x => x.Distance <= p.Range) != 1 ||
                        waiting.Any(x => x.Command.Kind is "kill" or "double") ||
                        uncertain.Any(k => k.Target == cmd.Target && k.Kind is "kill" or "double") ||
                        cmd.Kind == "double" && !CanDouble(p, signals)) return;
                    control = target.Control;
                    message = peer.CheckTarget(control, false);
                    attackAt = now + 1400;
                    if (cmd.Kind == "double") second = new(cmd, control, now + 160, now + 730);
                    break;
                case "guide" when free && v.Dead && peer.PersonalGhost == "SpiritGuide" &&
                    p.Basis == "SpiritGuide" && target != null &&
                    target.Distance <= 1.8f && p.AbilityReady && abilityAt <= now &&
                    u.Signals?.Images.Contains(cmd.Number) == true &&
                    cmd.Grant.Snapshot.Uses?.Signals?.Images.Contains(cmd.Number) == true &&
                    !v.Alarms.Any(a => a.System == 14):
                    message = peer.Guide(target.Control, cmd.Number);
                    if (message != null) abilityAt = Later(now, p.Options.SpiritCooldown, 5);
                    break;
                case "protect" when free && v.Dead && peer.PersonalGhost == "GuardianAngel" &&
                    p.Basis == "GuardianAngel" && p.AbilityReady &&
                    target != null && target.Distance <= 1.8 && abilityAt <= now:
                    control = target.Control;
                    message = peer.CheckTarget(control, true);
                    abilityAt = Later(now, p.Options.Protect, 2);
                    break;
                case "sabotage" when !v.InVent && p.Sabotage && v.CanSabotage && cmd.Target is 3 or 7 or 8 or 14 &&
                    (u.Sabotages & (1 << cmd.Target)) != 0 && v.Alarms.Length == 0:
                    message = peer.SystemUse(17, cmd.Target);
                    break;
                case "vent" when free && p.Vent && !v.Dead && (p.Basis != "Engineer" || now >= ventAt) &&
                    v.Vents.Any(t => t.Id == cmd.Target && t.Allowed && t.Reachable):
                    message = peer.VentAction(cmd.Target, u.VentSid, 2);
                    break;
                case "vent_move" when !v.Dead && v.InVent && v.Inside >= 0 && !p.Modifiers.Contains("Blocked") &&
                    v.Vents.Any(t => t.Id == v.Inside && t.Links.Contains(cmd.Target)) &&
                    v.Vents.Any(t => t.Id == cmd.Target && t.Allowed):
                    message = peer.VentAction(cmd.Target, u.VentSid, 4);
                    break;
                case "exit_vent" when !v.Dead && v.InVent && v.Inside == cmd.Target && v.Inside >= 0 &&
                    v.Vents.Any(t => t.Id == cmd.Target && t.Allowed):
                    message = peer.VentAction(cmd.Target, u.VentSid, 3);
                    break;
                case "pet" when ability && p.Pet && u.Pet &&
                    u.Signals is { PetSkill: true, Blocked: false } petSignals:
                    if (petSignals.PetAttack || cmd.Target >= 0 && !sniping)
                    {
                        if (target == null || target.Distance > Math.Min(p.Range, 1.8f) ||
                            petSignals.PetAttack && (target.Ally || !p.Kill || p.Cooldown > 0 || now < attackAt) ||
                            v.Nearby.Any(x => x.Id != cmd.Target && x.Distance <= target.Distance + .12f)) return;
                        control = target.Control;
                    }
                    message = peer.Pet(v.X, v.Y, u.PetX, u.PetY);
                    petOff = now + 850;
                    abilityAt = now + 1800;
                    break;
                case "shift" when ability && p.Basis == "Shapeshifter" && !p.Shifted && target != null:
                    message = peer.CheckDisguise(target.Control);
                    abilityAt = Later(now, p.Options.Shift, 1);
                    break;
                case "revert" when free && !v.Dead && p.Basis == "Shapeshifter" && p.Shifted:
                    message = peer.CheckDisguise(identity.Control);
                    abilityAt = Later(now, p.Options.Shift, 1);
                    break;
                case "vanish" when ability && p.Basis == "Phantom" && !p.Invisible:
                    message = peer.CheckCloak(p.Options.PhantomDuration, false);
                    abilityAt = Later(now, p.Options.Phantom);
                    break;
                case "appear" when !v.Dead && p.Basis == "Phantom" && p.Invisible:
                    message = peer.CheckCloak(0, true);
                    abilityAt = Later(now, p.Options.Phantom);
                    break;
            }
            if (sniping && message != null)
            {
                sight = cmd.Number == 1 ? new(v.Life, target!.Control, v.X, v.Y, now) : null;
                // The first aim has no EHR reuse delay. An unconfirmed aim
                // stays fenced by waiting/uncertain, just like a single use.
                if (sight != null) abilityAt = now + 1500;
            }
        }
        if (message == null) return;
        handled = true;
        EndJourney("cancelled", "acting");
        ResetPanel("acting");
        nextInput = now + 160;
        long timeout = cmd.Kind is "report" or "emergency" ? 16000 : cmd.Kind == "vote" ? 7000 :
            p.Role == "Sniper" && cmd.Kind is "vanish" or "pet" ? 9500 : 4300;
        waiting.Add(new(cmd, v, control, now + timeout));
        ResultFor(cmd.Id, cmd.Kind, "sent");
        send = new(message);
    }

    partial void RoleMeeting(Input cmd, MatchView v, long now, ref byte[]? message);
}
