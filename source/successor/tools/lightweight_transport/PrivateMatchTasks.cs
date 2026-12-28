using System.Runtime.Versioning;
using EHR.PrivateHost;
using Place = EHR.LightweightTransport.LocalSkeldRoute.Place;
using Progress = EHR.LightweightTransport.SkeldStations.Progress;

namespace EHR.LightweightTransport;

// A switch is a toggle, so two simultaneous inputs can undo one another.
// Pace only writes to this one shared device. The scheduler stores a time,
// never a player's identity, view, mask, intended switch or repair result.
internal sealed class LightSwitchPacing
{
    private long lastInput;

    internal bool TryTake(long observed, long now)
    {
        long last = Volatile.Read(ref lastInput);
        if (observed <= 0 || now - observed is < 0 or > 180 ||
            last != 0 && (now - last < 440 || observed - last < 240)) return false;
        return Interlocked.CompareExchange(ref lastInput, now, last) == last;
    }
}

[SupportedOSPlatform("windows")]
internal sealed partial class PrivateMatchClient
{
    private readonly Random hand = new();
    private readonly int taskPace = Random.Shared.Next(90, 136);
    private readonly SkeldStations.Board board = new();
    private readonly Dictionary<int, (Input Request, int Index, long Deadline)> completions = [];
    private Panel? panel, closePanel;
    private StationCleanup? interruptedStation;
    private ReactorClue? reactorClue;
    private long nextPanel, lastSubmit;
    private sealed class Panel(Input command, Station device, int type, int stage, int destination, long now)
    {
        internal Input Request => command;
        internal readonly Station Console = device;
        internal readonly int Type = type, Stage = stage, Destination = destination;
        internal readonly long Created = now;
        internal SkeldMinigame? Game;
        internal bool Reserved, Scanning, Held;
        internal long? RecheckSince;
        internal int Mask = -1;
        internal bool Keypad => Type == 20 && command.Kind == "repair" && command.Target is 14 or 58;
        internal long Activated, Submitted;
        internal long Until => Type == 16 && Held
            ? Created + HandBudget(Request.Grant.Snapshot.Alarms.FirstOrDefault(a => a.System == Request.Target)?.Remaining ?? 0)
            : Game?.Deadline ?? Created + 15000;
    }

    // A Polus stabilizer can need both hands for much longer than the
    // default Skeld alarm. Use the displayed clock once. A stuck or
    // increasing countdown must not extend this action indefinitely.
    internal static int HandBudget(float remaining) => float.IsFinite(remaining) && remaining > 0
        ? Math.Clamp((int)(Math.Min(remaining, 180) * 1000) + 2000, 32000, 180000)
        : 32000;

    private Progress OwnProgress(Duty d) => board.For(d);

    // A meeting can leave the guest on the scanner or cleaning a vent.
    // Carry no command or task progress through the meeting. Only the same
    // owner can stand down, once, on a new observation of their own lock.
    internal sealed record StationCleanup(Identity Actor, int Host, long Round, uint Ship,
        int Target, int Index, long Tick, bool Visual, int? CleaningVent = null)
    {
        internal static StationCleanup? Take(ref StationCleanup? pending, MatchView v, long now)
        {
            if (pending is not { } held) return null;
            if (held.Actor != v.Actor || !v.Actor.Valid(v.Host) || held.Host != v.Host ||
                held.Round != v.Round || held.Ship != v.Ship)
            {
                pending = null;
                return null;
            }
            if (v.Phase != (int)RoomPhase.Playing || v.Meeting != null || !v.Ready || v.InVent ||
                v.Uses == null || v.Tick <= held.Tick || now - v.Tick is < 0 or > 180) return null;
            pending = null;
            if (v.Tasks.Count(t => t.Id == held.Target) != 1) return null;
            var task = v.Tasks.First(t => t.Id == held.Target);
            if (task.Index != held.Index || task.Use != 1 || task.Done) return null;
            if (held.CleaningVent is not { } vent) return task.Type == 0 ? held : null;
            if (task.Type != 60 || vent is < 0 or > 254 || held.Visual) return null;
            int stop = SkeldStations.Select(task, new Progress(task.Index));
            return stop >= 0 && task.Stops[stop].Id == vent ? held : null;
        }
    }

    private void BindTasks(MatchView view, long now)
    {
        if (!board.Bind(view.Actor.Owner, view.Round, peer.Assignment, now)) return;
        ticket = null;
        if (pending?.Kind is "to_task" or "task")
        {
            ResultFor(pending.Id, pending.Kind, "expired", "new-assignment");
            pending = null;
        }
        if (route?.Request.Kind == "to_task") EndJourney("cancelled", "new-assignment");
        if (panel?.Request.Kind == "task") ResetPanel("new-assignment");
        interruptedStation = null;
        RetireTaskReceipts("new-assignment");
    }

    private void RetireTaskReceipts(string reason)
    {
        foreach (var item in completions.Values)
            ResultFor(item.Request.Id, "task", "unknown", reason);
        completions.Clear();
    }
    private Station? CurrentStop(Duty task)
    {
        int index = SkeldStations.Select(task, OwnProgress(task));
        return index >= 0 ? task.Stops[index] : null;
    }

    private object[] ProgressView(MatchView v) => v.Tasks.Where(Assigned).Select(d =>
    {
        var local = OwnProgress(d);
        return (object)new
        {
            d.Id, local.Stage, Count = SkeldStations.Stages(d), local.ReadyAt, local.Submitted,
            Stop = SkeldStations.Select(d, local)
        };
    }).ToArray();

    private Duty? OwnTask(Input cmd, MatchView v)
    {
        if (v.Powers?.Tasks != true || v.InVent || v.Meeting != null) return null;
        var visible = cmd.Grant.Snapshot.Tasks.FirstOrDefault(x => x.Id == cmd.Target && !x.Done);
        var t = v.Tasks.FirstOrDefault(x => x.Id == cmd.Target && !x.Done);
        if (visible == null || !board.Assigned(visible, cmd.Grant.Snapshot.Tick) ||
            t == null || t.Map != visible.Map || t.Index != visible.Index || t.Type != visible.Type || !board.Assigned(t, v.Tick) ||
            t.Submerged != visible.Submerged || t.Submerged && t.Type == 129 && (visible.Use != 0 || t.Use != 0) ||
            t.Steps != visible.Steps || !t.Sequence.SequenceEqual(visible.Sequence)) return null;
        var stage = OwnProgress(t);
        return stage.Stage != cmd.Number || stage.Submitted ? null : t;
    }

    internal static Place TaskDestination(Station stop, bool dead)
    {
        var device = Place.At(stop);
        // Prefer the surveyed side. Walking guests still need a route and
        // all guests must pass the live use check at their actual feet.
        if (stop.Landing is { } point && DeckGrid.InWorld(point.X, point.Y) &&
            device.Near(point.X, point.Y))
            return new(point.X, point.Y, dead ? .115f : .23f);
        return device;
    }

    partial void TaskGoal(Input command, MatchView view, ref Place? place)
    {
        if (OwnTask(command, view) is { } task && CurrentStop(task) is { } stop)
            place = TaskDestination(stop, view.Dead);
    }
    partial void CheckTaskDistance(Input command, MatchView view, ref bool ok) =>
        ok = OwnTask(command, view) is { } task && CurrentStop(task)?.Reachable == true;

    private static bool SameStation(Station? a, Station b) => a != null && a.Id == b.Id && a.Room == b.Room &&
        Math.Abs(a.X - b.X) < .04f && Math.Abs(a.Y - b.Y) < .04f;
    private static bool Same(Station? a, Station b) => a?.Reachable == true && SameStation(a, b);

    // 1/2 alone says nothing about which side is staffed. Infer it only
    // from somebody in sight beside a scanner. A masked visitor is still
    // visible. The returned value is a panel number, never a player ID.
    internal static int OccupiedScanner(MatchView v)
    {
        if (v.Dead || v.InVent || v.Meeting != null || v.Uses?.ReactorHand >= 0) return -1;
        var alarm = v.Alarms.FirstOrDefault(a => a.System is 3 or 21);
        if (alarm is not { State: 1, Stops.Length: 2 }) return -1;
        int seen = -1;
        foreach (var s in alarm.Stops)
        {
            if (s.Id is not (0 or 1) || s.Range is <= 0 or > 5) return -1;
            if (!v.Nearby.Any(p => p.Visible && (!s.FromBelow || p.Y <= s.Y) &&
                (p.X - s.X) * (p.X - s.X) + (p.Y - s.Y) * (p.Y - s.Y) <= s.Range * s.Range)) continue;
            if (seen != -1) return -1;
            seen = s.Id;
        }
        return seen;
    }

    // Walking across the room takes several seconds. Remember the first
    // likely hand long enough to cross, so bystanders at the destination
    // don't send us straight back. Never retain the visitor or share a clue.
    internal sealed record ReactorClue(Identity Actor, int Host, long Round, long Life,
        uint Ship, long Tick, int Side)
    {
        internal bool InUse(Crisis alarm, Station station) =>
            alarm is { System: 3 or 21, State: 1, Stops.Length: 2 } && station.Id == Side;

        internal static ReactorClue? Observe(ReactorClue? previous, MatchView v, long now)
        {
            if (!v.Ready || v.Dead || v.InVent || v.Meeting != null ||
                v.Phase != (int)RoomPhase.Playing || v.Uses is not { ReactorHand: < 0 } ||
                now - v.Tick is < 0 or > 180 ||
                v.Alarms.FirstOrDefault(a => a.System is 3 or 21) is not { State: 1, Stops.Length: 2 } alarm ||
                !alarm.Stops.Any(s => s.Id == 0) || !alarm.Stops.Any(s => s.Id == 1)) return null;
            if (previous is { } p && p.Actor == v.Actor && p.Host == v.Host &&
                p.Round == v.Round && p.Life == v.Life && p.Ship == v.Ship &&
                v.Tick - p.Tick is >= 0 and < 10000) return p;
            int side = OccupiedScanner(v);
            return side < 0 ? null : new(v.Actor, v.Host, v.Round, v.Life, v.Ship, v.Tick, side);
        }
    }

    internal static bool SameReactorHold(MatchView before, MatchView v, Station console, long since, long now) =>
        now - since is >= 0 and <= 1250 && v.Tick >= since && now - v.Tick is >= 0 and <= 180 &&
        v.Ready && !v.Dead && !v.InVent && v.Meeting == null && v.Phase == (int)RoomPhase.Playing &&
        before.Actor == v.Actor && before.Round == v.Round && before.Ship == v.Ship &&
        before.Life == v.Life && before.Powers?.Basis == v.Powers?.Basis &&
        before.Powers?.Role == v.Powers?.Role && v.Revision > before.Revision &&
        v.Uses?.ReactorHand == console.Id && v.Walk is { } w && Stopped(w) &&
        v.Alarms.Any(a => a.System is 3 or 21 && a.Stops.Any(s => Same(s, console)));

    // Completing the *last* panel can cause a local, proximity-based attack.
    // Hold the panel if the nearest actor is no longer the one we observed.
    internal static bool TaskNeighbour(MatchView v, MatchView old)
    {
        if (v.Dead || v.Powers?.Role != "Crewpostor") return true;
        static Encounter? Nearest(MatchView at)
        {
            var first = at.Nearby.MinBy(p => p.Distance);
            if (first is not { Visible: true, Ally: false, Targetable: true } || first.Id < 0 ||
                first.Control == 0 || first.Distance > 1.6f ||
                at.Nearby.Any(p => p != first && p.Distance <= first.Distance + .18f)) return null;
            return HoldAttack(at, first.Id) ? null : first;
        }
        var previous = Nearest(old);
        return previous != null && Nearest(v) is { } current &&
            current.Control == previous.Control && current.Color == previous.Color && current.Id == previous.Id;
    }

    private bool BeginPanel(Input cmd, MatchView v, long now)
    {
        if (panel != null || closePanel != null || interruptedStation != null || now < nextPanel || v.InVent || v.Meeting != null ||
            v.Walk == null || !Stopped(v.Walk) || flight != null || v.Uses == null ||
            cmd.Text.Length != 0 || v.Phase != (int)RoomPhase.Playing) return false;
        if (cmd.Kind == "task")
        {
            var task = OwnTask(cmd, v);
            if (task == null || now < OwnProgress(task).ReadyAt || now - lastSubmit < 1200 ||
                CurrentStop(task) is not { Reachable: true } device || task.Use == 2 ||
                !cmd.Grant.Snapshot.Tasks.Any(t => t.Id == task.Id && t.Stops.Any(x => Same(x, device)))) return false;
            int destination = task.Type == 14 && task.Sequence.Length == 1 ? task.Sequence[0] : device.Id;
            panel = new(cmd, device, task.Type, cmd.Number, destination, now);
        }
        else
        {
            if (v.Dead || cmd.Target is not (3 or 7 or 8 or 14 or 21 or 58 or Crisis.Oxygen) || cmd.Number < 0) return false;
            var alarm = v.Alarms.FirstOrDefault(a => a.System == cmd.Target);
            var old = cmd.Grant.Snapshot.Alarms.FirstOrDefault(a => a.System == cmd.Target);
            if (alarm?.Stops.ElementAtOrDefault(cmd.Number) is not { Reachable: true } station ||
                !Same(old?.Stops.ElementAtOrDefault(cmd.Number), station) ||
                cmd.Target is 3 or 8 or 21 && station.Id is not (0 or 1) ||
                cmd.Target == Crisis.Oxygen && (old?.State != Crisis.NeedsMask || alarm.State != Crisis.NeedsMask ||
                    !alarm.ValidMask(v.Field) || !old.ValidMask(cmd.Grant.Snapshot.Field)) ||
                old?.Keypad != alarm.Keypad || cmd.Target == 58 && !alarm.Keypad ||
                alarm.Keypad && (cmd.Target is not (14 or 58) || station.Id is not (0 or 1) ||
                    alarm.SolvedHere == station.Id || alarm.OwnPanel >= 0) ||
                reactorClue?.InUse(alarm, station) == true ||
                cmd.Target == 7 && alarm.State < 1 ||
                v.Powers!.Role == "Fool" && cmd.Target is 7 or 14) return false;
            panel = new(cmd, station, alarm.Keypad ? 20 : cmd.Target switch { 3 or 21 => 16, 7 => 17, 8 => 20, _ => 19 }, 0, station.Id, now);
        }
        EndJourney("cancelled", "interaction");
        ResultFor(cmd.Id, cmd.Kind, "opened");
        return true;
    }

    private void ResetPanel(string reason)
    {
        if (panel == null) return;
        var work = panel;
        panel = null;
        if (work.Reserved && work.Type is 0 or 60)
        {
            var before = work.Request.Grant.Snapshot;
            var duty = before.Tasks.FirstOrDefault(t => t.Id == work.Request.Target && t.Type == work.Type);
            if (duty != null)
                interruptedStation = new(before.Actor, before.Host, before.Round, before.Ship, duty.Id, duty.Index,
                    work.Created, work.Scanning, work.Type == 60 ? work.Console.Id : null);
        }
        else if (work.Reserved || work.Held) closePanel = work;
        ResultFor(work.Request.Id, work.Request.Kind, "cancelled", reason);
        nextPanel = Environment.TickCount64 + 900;
    }

    private byte[] ReleaseScan(UseState u, int player, bool visual)
    {
        var release = peer.SystemUse(10, u.ScanRelease | player);
        return visual ? [.. peer.Scanner(false, unchecked((byte)(u.ScanCounter + 1))), .. release] : release;
    }

    private byte[]? ReleasePanel(Panel work, MatchView v)
    {
        if (work.Request.Grant.Actor != v.Actor || work.Request.Grant.Round != v.Round || v.Meeting != null ||
            v.Phase != (int)RoomPhase.Playing || v.Uses is not { } u) return null;
        var own = v.Tasks.FirstOrDefault(t => t.Id == work.Request.Target && t.Type == work.Type);
        if (work.Type == 0 && work.Reserved && own?.Use == 1)
            return ReleaseScan(u, v.Actor.Player, work.Scanning);
        if (work.Type == 60 && work.Reserved && own?.Use == 1)
            return peer.VentAction(work.Console.Id, u.VentSid, 1);
        if (work.Keypad && work.Reserved && v.Ship == work.Request.Grant.Snapshot.Ship &&
            v.Alarms.Any(x => x.System == work.Request.Target && x.Keypad && x.OwnPanel == work.Console.Id))
            return peer.SystemUse(work.Request.Target, 32 | work.Console.Id);
        if (work.Type == 16 && work.Held && v.Alarms.Any(x => x.System == work.Request.Target) &&
            u.ReactorHand == work.Console.Id) return peer.SystemUse(work.Request.Target, 32 | work.Console.Id);
        return null;
    }

    private void ObserveTasks(MatchView v, long now)
    {
        foreach (var (id, item) in completions.ToArray())
        {
            var current = v.Tasks.FirstOrDefault(d => d.Id == id && d.Index == item.Index && Assigned(d));
            if (current?.Done == true)
            {
                board.Confirm(current);
                ResultFor(item.Request.Id, "task", "confirmed", current.Submerged ? "submerged" : "own-completion");
                completions.Remove(id);
            }
            else if (now > item.Deadline)
            {
                ResultFor(item.Request.Id, "task", "unknown", "no-completion");
                completions.Remove(id);
                // The local Submitted bit remains. Never send this completion again.
            }
        }
    }

    private Send? StepPanel(MatchView v, long now)
    {
        if (StationCleanup.Take(ref interruptedStation, v, now) is { } held)
        {
            nextPanel = now + 900;
            if (held.CleaningVent is { } vent)
            {
                ResultFor(0, "vent-cleaning", "sent", "release-interrupted");
                return new(peer.VentAction(vent, v.Uses!.VentSid, 1));
            }
            ResultFor(0, "scanner", "sent", "release-interrupted");
            return new(ReleaseScan(v.Uses!, v.Actor.Player, held.Visual));
        }
        if (closePanel is { } cleanup)
        {
            closePanel = null;
            if (ReleasePanel(cleanup, v) is { } release) return new(release);
        }
        if (panel is not { } work) return null;
        Input cmd = work.Request;
        if (work.RecheckSince is { } since)
        {
            if (v.Tick < since && now - since <= 1250) return null;
            if (!SameReactorHold(cmd.Grant.Snapshot, v, work.Console, since, now))
            { ResetPanel("hold-lost"); return null; }
            work.RecheckSince = null;
            ResultFor(cmd.Id, "repair", "observed", "own-hand-still-held");
        }
        if (cmd.Grant.Life != v.Life || cmd.Grant.Actor != v.Actor || now > work.Until ||
            v.InVent || v.Phase != (int)RoomPhase.Playing || v.Uses == null)
        { ResetPanel("interrupted"); return null; }
        if (cmd.Kind == "repair") return StepRepair(work, v, now);
        var task = OwnTask(cmd, v);
        if (task == null || !Same(CurrentStop(task), work.Console) || v.Walk == null || !Stopped(v.Walk))
        { ResetPanel("lost-console"); return null; }
        if (work.Type is 0 or 60)
        {
            if (!work.Reserved)
            {
                if (work.Type == 60 && work.Console.Id is < 0 or > 254 || task.Use != 0)
                { ResetPanel("occupied"); return null; }
                work.Reserved = true;
                return new(work.Type == 0 ? peer.SystemUse(10, v.Uses.ScanRequest | v.Actor.Player) :
                    peer.VentAction(work.Console.Id, v.Uses.VentSid, 0));
            }
            if (task.Use != 1)
            {
                if (now - work.Created > 3500 || work.Game != null) ResetPanel("reservation-unconfirmed");
                return null;
            }
            if (work.Type == 0 && !work.Scanning && !v.Dead && v.Uses.Visuals != 0)
            {
                work.Scanning = true;
                return new(peer.Scanner(true, unchecked((byte)(v.Uses.ScanCounter + 1))));
            }
        }
        work.Game ??= new SkeldMinigame(work.Type, work.Stage, work.Destination, now, hand, taskPace,
            pieces: task.Submerged ? task.Steps : 0);
        var state = work.Game.Tick(now);
        if (state == SkeldMinigame.Stage.Invalid) { ResetPanel("panel-timeout"); return null; }
        if (state != SkeldMinigame.Stage.Solved || work.Game.Inputs <= 0 || now - v.Tick > 200 ||
            map.ReadMatch(slot)?.Revision != v.Revision || !Assigned(task)) return null;
        var progress = OwnProgress(task);
        int total = SkeldStations.Stages(task);
        if (total == 0 || progress.Stage != cmd.Number || progress.Submitted) { ResetPanel("stage"); return null; }
        if (progress.Stage + 1 == total && !TaskNeighbour(v, cmd.Grant.Snapshot))
        { ResetPanel("nearest-changed"); return null; }
        panel = null;
        progress.LastChange = now;
        ++progress.Stage;
        if (progress.Stage < total)
        {
            // The lunch timer, like the sample timer, runs on the owning client.
            // EHR side games use the Classic game manager.
            progress.ReadyAt = now + (work.Type switch
            {
                8 or 42 or 56 => 60000, 28 => 90000,
                130 when task.Submerged => hand.Next(100, 150) * 1000,
                _ => 500
            });
            ResultFor(cmd.Id, "task", "local-stage", progress.Stage.ToString());
            return null;
        }
        if (progress.Stage != total || task.Done) return null;
        var end = ReleasePanel(work, v);
        var finished = peer.Finished(task.Id);
        board.Submit(task);
        completions.Add(task.Id, (cmd, task.Index, now + 6000));
        lastSubmit = now;
        nextPanel = now + 1000;
        ResultFor(cmd.Id, "task", "sent");
        return new(end == null ? finished : [.. end, .. finished]);
    }

    // Both paired systems require opening the local panel before entering
    // a rotating code. A stale success, another guest, or standing near the
    // other keypad must never qualify as our own active interaction.
    internal static bool OwnKeypad(Crisis current, Station local) =>
        current is { Keypad: true, System: 14 or 58, Display: >= 0 and <= 99999 } &&
        local.Id is 0 or 1 && current.OwnPanel == local.Id && current.SolvedHere != local.Id &&
        current.Stops.Any(s => Same(s, local));

    private Send? StepKeypad(Panel work, MatchView v, Crisis alarm, long now)
    {
        var cmd = work.Request;
        int id = work.Console.Id;
        if (v.Ship != cmd.Grant.Snapshot.Ship || id is not (0 or 1) || !alarm.Keypad ||
            alarm.System != cmd.Target)
        { ResetPanel("changed-panel"); return null; }
        if (alarm.SolvedHere == id)
        {
            panel = null;
            if (work.Reserved) closePanel = work;
            ResultFor(cmd.Id, "repair", work.Held ? "confirmed" : "cancelled",
                work.Held ? "keypad-accepted" : "already-clear");
            nextPanel = now + 600;
            return null;
        }
        if (now - v.Tick is < 0 or > 180 || map.ReadMatch(slot)?.Revision != v.Revision) return null;
        if (!work.Reserved)
        {
            if (alarm.OwnPanel >= 0) { ResetPanel("panel-in-use"); return null; }
            work.Reserved = true;
            work.Activated = now;
            ResultFor(cmd.Id, "repair", "sent", "open-keypad");
            return new(peer.SystemUse(cmd.Target, 64 | id));
        }
        if (work.Held)
        {
            if (now - work.Submitted > 1700) ResetPanel("code-expired");
            return null;
        }
        if (!OwnKeypad(alarm, work.Console))
        {
            if (now - work.Activated > 1700) ResetPanel("no-keypad");
            return null;
        }
        if (work.Game == null || alarm.Display != work.Mask)
        {
            work.Mask = alarm.Display;
            work.Game = new SkeldMinigame(20, 0, id, now, hand, display: work.Mask);
        }
        if (work.Game.Tick(now) != SkeldMinigame.Stage.Solved) return null;
        work.Held = true;
        work.Submitted = now;
        ResultFor(cmd.Id, "repair", "sent", "keypad");
        return new(peer.SystemUse(cmd.Target, 16 | id));
    }

    private Send? StepRepair(Panel work, MatchView v, long now)
    {
        Input cmd = work.Request;
        var alarm = v.Alarms.FirstOrDefault(a => a.System == cmd.Target);
        if (cmd.Target == Crisis.Oxygen)
        {
            // Only the marker on this suit confirms pickup. The alarm can
            // keep sounding for others after the personal arrow disappears.
            if (alarm is { State: Crisis.WearingMask } && work.Held)
            {
                panel = null;
                ResultFor(cmd.Id, "repair", "confirmed", "wearing-mask");
                return null;
            }
            if (v.Dead || alarm is not { State: Crisis.NeedsMask } || !alarm.ValidMask(v.Field) ||
                !Same(alarm.Stops.ElementAtOrDefault(cmd.Number), work.Console) ||
                v.Walk == null || !Stopped(v.Walk))
            { ResetPanel("mask-unavailable"); return null; }
            if (work.Held || now - work.Created < 610) return null;
            if (work.Mask < 0) { work.Mask = 1; work.Activated = now; return null; } // Slide open.
            if (now - work.Activated < 730 || now - v.Tick is < 0 or > 180 ||
                map.ReadMatch(slot)?.Revision != v.Revision) return null;
            work.Held = true;
            ResultFor(cmd.Id, "repair", "sent", "take-mask");
            return new(peer.SystemUse(Crisis.Oxygen, 64));
        }
        bool gone = alarm == null || !work.Keypad && work.Type == 20 && !alarm.Stops.Any(s => s.Id == work.Console.Id);
        if (gone)
        {
            panel = null;
            ResultFor(cmd.Id, "repair", work.Held ? "confirmed" : "cancelled",
                !work.Held ? "already-clear" : alarm == null ? "alarm-cleared" : "console-cleared");
            return null;
        }
        if (v.Dead || !alarm!.Stops.Any(s => Same(s, work.Console)) || v.Walk == null || !Stopped(v.Walk))
        { ResetPanel("lost-console"); return null; }
        if (work.Keypad) return StepKeypad(work, v, alarm, now);
        if (alarm.Keypad) { ResetPanel("changed-panel"); return null; }
        if (work.Type == 17)
        {
            int mask = alarm.State;
            if (mask is < 1 or > 31 || now - work.Created < 450 || work.Mask == mask) return null;
            int toggle = 0;
            while (toggle < 5 && (mask & (1 << toggle)) == 0) ++toggle;
            // Never queue a losing input. Re-read this guest's own panel on
            // the next tick. Only the sender can observe a successful repair.
            if (toggle >= 5 || map.ReadMatch(slot)?.Revision != v.Revision ||
                !switchPacing.TryTake(v.Tick, now)) return null;
            work.Held = true;
            work.Mask = mask;
            ResultFor(cmd.Id, "repair", "sent", "switch");
            return new(peer.SystemUse(7, toggle));
        }
        if (work.Held) return null;
        if (work.Type == 16 && reactorClue?.Side == work.Console.Id)
        { ResetPanel("scanner-in-use"); return null; }
        work.Game ??= new SkeldMinigame(work.Type, 0, work.Console.Id, now, hand);
        if (work.Game.Tick(now) != SkeldMinigame.Stage.Solved) return null;
        if (work.Type == 16 && (now - v.Tick is < 0 or > 180 ||
            map.ReadMatch(slot)?.Revision != v.Revision)) return null;
        work.Held = true;
        ResultFor(cmd.Id, "repair", "sent", work.Type == 16 ? "hand" : "panel");
        return new(peer.SystemUse(cmd.Target, work.Type == 19 ? 0 : 64 | work.Console.Id));
    }
}
