using System.Runtime.Versioning;
using EHR.LightweightPeer;
using EHR.PrivateHost;
using Recipient = EHR.LightweightPeer.PeerCodec.PrivateRecipient;
using WalkPart = EHR.LightweightPeer.PeerCodec.WalkPart;
using Place = EHR.LightweightTransport.LocalSkeldRoute.Place;

namespace EHR.LightweightTransport;

[SupportedOSPlatform("windows")]
internal sealed partial class PrivateMatchClient
{
    private Journey? route;
    private Stride? flight;
    private long nextStride, observedLife, observedRound;
    private int confirmedMoves, failedMoves;
    private bool idle;
    private int departures;
    private readonly bool horizontalFirst = Random.Shared.Next(2) == 0;
    private sealed class Journey(Input request, Place goal, long now)
    {
        internal readonly Input Request = request;
        internal MatchView PreviousView = request.Grant.Snapshot;
        internal bool Reconsider;
        internal Place Goal = goal;
        internal readonly long Deadline = now + 100000;
        internal readonly HashSet<int> Obstacles = [];
        internal List<Place> Path = [];
        internal int At, Steps, Retries;
        internal bool Surveyed, Escape, TriedApproach;
        internal long Wait;
        internal WalkSurface? WaitingAt;
        internal readonly Queue<(float X, float Y)> Recent = new();
    }

    internal sealed record Stride(long Action, WalkSurface From, StepHeading Heading, int Hundredths, long At,
        int StreamSamples = 0, float LastTravel = 0, int LastFrame = 0,
        StepHeading Entry = 0, int PreviousHundredths = 0, int Arc = 0, int Bends = 0,
        StepHeading Across = 0, bool FromDiagonal = false, int Diagonals = 0, int RestSamples = 0)
    {
        private (float X, float Y) Dir => PeerCodec.WalkDirection(Heading, Across);
        internal float Length => Hundredths * .01f;
        internal bool Approach => StreamSamples == 0 && Hundredths is >= 2 and <= 9;
        internal bool LeavingContact => LastFrame == 0 && (From.Separating & (int)Heading) != 0;
        // Keep the existing receipt units. Never use the rounded label for navigation.
        internal int ReportTenths => (PreviousHundredths + Hundredths + 5) / 10;
        internal float EndX => From.X + Dir.X * Length;
        internal float EndY => From.Y + Dir.Y * Length;
        internal float Error(WalkSurface s) => Math.Max(Math.Abs(EndX - s.X), Math.Abs(EndY - s.Y));
        internal int Samples => StreamSamples > 0 ? StreamSamples :
            PeerCodec.WalkSamples(Hundredths, From.Speed, From.FixedSeconds,
                From.Parked ? WalkPart.Restart : WalkPart.Step);
        internal bool Correct(int sequence) => Samples > 0 && sequence == unchecked((ushort)(From.Sequence + Samples + RestSamples));
    }

    private static bool Stopped(WalkSurface s) => s.Stable >= 6 && s.DurationMs >= 150 &&
        (s.Parked ? s.Queue is >= 2 and <= MotionSample.RefillWindow : s.Queue is 0 or 1) &&
        s.Sequence is >= 0 and <= ushort.MaxValue && s.FixedSeconds is >= .005f and <= .06f &&
        s.Speed is > 0 and <= 20 && s.X is > -23 and < 19 && s.Y is > -19 and < 7;

    private void EndJourney(string outcome, string detail)
    {
        if (route == null) return;
        ResultFor(route.Request.Id, route.Request.Kind, outcome, detail);
        route = null;
    }

    private void Replan(MatchView v, string reason, long now, bool sameWall = false)
    {
        if (route == null) return;
        if (route.Retries >= 2) { EndJourney("blocked", reason); return; }
        ++route.Retries;
        route.Path.Clear();
        route.At = 0;
        route.Wait = 0;
        route.WaitingAt = null;
        route.Escape = reason == "footprint";
        // Even after a repeated wall reading, outwait the 150 ms view
        // lifetime. The next direction must come from a new observation.
        nextStride = Math.Max(nextStride, now + (sameWall && route.Escape ? 165 : 270));
        ResultFor(route.Request.Id, "replan", "refresh", reason);
    }

    partial void OnFrame(MatchView v, long now)
    {
        if (observedLife != v.Life || observedRound != v.Round) departures = 0;
        if (observedRound != v.Round)
        {
            observedRound = v.Round;
            confirmedMoves = failedMoves = 0;
        }
        observedLife = v.Life;
        if (v.InVent || v.Meeting != null || v.Phase != (int)RoomPhase.Playing)
            EndJourney("cancelled", "transition");
        // The authorization snapshot remains immutable. Compare consecutive
        // observations separately so an unchanged alert cannot stop every leg.
        if (route is { } j)
        {
            j.Reconsider |= NeedsDecision(v, j.PreviousView, j.Request.Kind);
            j.PreviousView = v;
        }
        var w = v.Walk;
        if (flight is { } s)
        {
            if (w != null && Stopped(w) && now - s.At >= 250 && s.Correct(w.Sequence) &&
                s.Error(w) <= (s.Approach ? .005f : .01f))
            {
                flight = null;
                ++confirmedMoves;
                if (departures < 2) ++departures;
                ResultFor(s.Action, "move", "confirmed", s.From.Parked ? "resumed-walk" :
                    s.RestSamples > 0 ? "settled-tail" : s.Approach ? "console-approach" :
                    s.LeavingContact ?
                    "cleared-contact" : s.Diagonals > 0 ? $"diagonal-{s.ReportTenths}" :
                    s.Bends > 0 ? $"curve-{s.ReportTenths}" :
                    s.PreviousHundredths > 0 ? $"path-{s.ReportTenths}" :
                    s.Hundredths > 10 * WalkSurface.MaxTenths ? $"run-{s.ReportTenths}" : $"leg-{s.ReportTenths}");
            }
            else if (w != null && Stopped(w) && w.Sequence != s.From.Sequence && now - s.At >= 660 ||
                now - s.At > 2600)
            {
                flight = null;
                ++failedMoves;
                string why = w == null ? "immobile" : !s.Correct(w.Sequence) ? "sequence" :
                    (Stopped(w) ? "drift-" : "unsettled-") + Math.Round(s.Error(w) * 1000) +
                    "-q" + w.Queue + "-axes" + w.Axes;
                ResultFor(s.Action, "move", "unknown", why);
                if (w != null && Stopped(w) && s.Correct(w.Sequence))
                    route?.Obstacles.Add(FloorGrid.Cell(s.EndX, s.EndY));
                // Discard the old path. A settled stop on two later observations
                // can start an alternative, never retroactively confirm this move.
                if (w == null || !s.Correct(w.Sequence)) EndJourney("cancelled", why);
                else Replan(v, Stopped(w) ? "drift" : "unsettled", now);
                nextStride = now + 500;
            }
        }
        if (flight == null && route is { Reconsider: true } waiting)
        {
            // Hand back to the planner once the current buffer is played out.
            // If it chooses to stay on course, continue until a new event.
            waiting.Reconsider = false;
            nextStride = Math.Max(nextStride, now + 125);
        }
        ObserveEffects(v, now);
    }

    partial void CancelActivities(string why, bool phase)
    {
        EndJourney("cancelled", why);
        if (flight != null) ResultFor(flight.Action, "move", "unknown", why);
        flight = null;
        nextStride = Environment.TickCount64 + 270;
        ResetEffects(why, phase);
    }

    private sealed record Work(string Kind, int Target, int Number, string State, long Until);
    partial void Activity(ref object? activity)
    {
        Work? current = route == null ? null : new Work(route.Request.Kind, route.Request.Target,
            route.Request.Number, flight == null ? "route" : "moving", route.Deadline);
        object? details = null;
        WorkStatus(ref current, ref details);
        activity = new { Current = current, Details = details, Moving = flight != null, Confirmed = confirmedMoves,
            Missed = failedMoves, Pending = pending != null };
    }

    internal static Place? FollowGoal(int target, MatchView original, MatchView now)
    {
        // A visible player may move between two samples. Never extrapolate
        // past lost sight or transfer the route to a reused player number.
        if (target < 0) return null;
        var q = now.Nearby.FirstOrDefault(x => x.Id == target && x.Visible && x.Control != 0);
        if (q == null || !original.Nearby.Any(x => x.Visible && x.Id == target && x.Control == q.Control))
            return null;
        return new(q.X, q.Y, .65f);
    }

    private Place? Goal(Input cmd, MatchView v)
    {
        switch (cmd.Kind)
        {
            case "roam": return LocalSkeldRoute.Area(cmd.Target);
            case "to_cams":
                if (cmd.Target == -1 && cmd.Number == 0 && CameraGoal(cmd.Grant.Snapshot, v) is { } monitor)
                    return Place.At(monitor);
                break;
            case "follow": return FollowGoal(cmd.Target, cmd.Grant.Snapshot, v);
            case "to_button":
                if (v.Powers!.Report && v.Button != null) return Place.At(v.Button);
                break;
            case "to_body":
                if (v.Powers!.Report && ResolveBody(cmd, v) is { } body)
                    return new(body.X, body.Y, .8f);
                break;
            case "to_vent":
                if (v.Powers!.Vent && v.Vents.FirstOrDefault(t => t.Id == cmd.Target) is { } vent)
                    return new(vent.X, vent.Y, vent.Range);
                break;
            case "to_alarm":
                var alarm = v.Alarms.FirstOrDefault(a => a.System == cmd.Target);
                if (alarm != null && cmd.Number >= 0 && cmd.Number < alarm.Stops.Length &&
                    cmd.Grant.Snapshot.Alarms.FirstOrDefault(a => a.System == cmd.Target) is { } old &&
                    cmd.Number < old.Stops.Length && SameStation(old.Stops[cmd.Number], alarm.Stops[cmd.Number]) &&
                    // Check on every refill as well as at the panel. Finish the
                    // short measured buffer, then let this guest plan the other side.
                    reactorClue?.InUse(alarm, alarm.Stops[cmd.Number]) != true)
                    return Place.At(alarm.Stops[cmd.Number]);
                break;
            case "to_task":
                Place? task = null;
                TaskGoal(cmd, v, ref task);
                return task;
        }
        return null;
    }

    private static BodyMarker? ResolveBody(Input command, MatchView v)
    {
        var initial = command.Grant.Snapshot.Bodies;
        if (command.Target < 0 || command.Target >= initial.Length) return null;
        int id = initial[command.Target].Id;
        return v.Bodies.FirstOrDefault(x => x.Id == id);
    }

    partial void Accept(Input cmd, MatchView v, long now, ref bool handled, ref Send? send)
    {
        if (cmd.Kind == "cancel")
        {
            handled = true;
            EndJourney("cancelled", "operator");
            InterruptWork(now);
            ResultFor(cmd.Id, cmd.Kind, "confirmed");
            return;
        }
        if (viewing != null || v.Cameras?.Watching == true) return;
        if (cmd.Kind == "watch_cams")
        {
            send = StartWatching(cmd, v, now);
            handled = send != null;
            return;
        }
        if (cmd.Kind is "roam" or "follow" or "to_task" or "to_button" or "to_body" or "to_vent" or "to_alarm" or "to_cams")
        {
            if (v.InVent || v.Meeting != null || v.Phase != (int)RoomPhase.Playing || cmd.Text.Length > 0 ||
                IsBusy() || Goal(cmd, v) is not { } dest || dest.X is <= -23 or >= 19 || dest.Y is <= -19 or >= 7)
                return;
            EndJourney("cancelled", "changed");
            route = new Journey(cmd, dest, now);
            handled = true;
            ResultFor(cmd.Id, cmd.Kind, "planned");
            return;
        }
        ActionInput(cmd, v, now, ref handled, ref send);
    }

    private bool IsBusy()
    {
        bool busy = false;
        Locked(ref busy);
        return busy;
    }

    // A receiver can be at rest even while it retains copies of the
    // endpoint. After a full stationary sweep, start the next walk with
    // at most a tenth of the measured path. Don't append a full burst.
    internal static bool RestartFits(WalkSurface w, int hundredths)
    {
        if (!w.Parked || !Stopped(w)) return false;
        int n = PeerCodec.WalkSamples(hundredths, w.Speed, w.FixedSeconds, WalkPart.Restart);
        return n > 0 && w.Queue + n <= 10 && (w.Queue + n) * w.FixedSeconds <= .42f;
    }

    private bool CanRestart(WalkSurface w, int hundredths, MatchView v)
    {
        if (!RestartFits(w, hundredths) || v.Waiting != null) return false;
        var pose = map.ReadPose(slot);
        var m = pose.Motion;
        long now = Environment.TickCount64;
        return latest.Valid(now, pid) && latest.Phase == RoomPhase.Playing &&
            latest.Round == v.Round && latest.Ship == v.Ship && latest.Host == v.Host &&
            pose.Request.Actor == v.Actor && pose.Request.Match == 1 && pose.Request.Valid(latest, now) &&
            pose.Tick >= pose.Request.Tick && pose.Tick >= v.Tick && pose.Tick <= pose.Request.ObserveUntil &&
            now - pose.Tick is >= 0 and <= 72 && now - v.Tick is >= 0 and <= 150 &&
            m.Revision == v.Revision && m.Life == v.Life && m.Frame > 0 && m.Sequence == w.Sequence &&
            m.Queue == w.Queue && m.Speed == w.Speed && m.FixedSeconds == w.FixedSeconds &&
            Math.Abs(m.X - w.X) <= .002f && Math.Abs(m.Y - w.Y) <= .002f;
    }

    partial void Advance(MatchView v, long now, ref Send? send)
    {
        idle = flight == null;
        if (idle) AdvanceActions(v, now, ref send);
        var j = route;
        if (send != null || j == null || IsBusy()) return;
        if (v.Uses?.Signals?.Hold == true || v.Powers?.Modifiers.Contains("Sleep") == true &&
            v.Alarms.Any(a => a.System == 7)) return;
        if (v.Life != observedLife || v.InVent || v.Meeting != null || v.Phase != (int)RoomPhase.Playing ||
            j.Request.Grant.Actor != v.Actor || j.Request.Grant.Life != v.Life || j.Request.Grant.Round != v.Round)
        { EndJourney("cancelled", "changed"); return; }
        if (now >= j.Deadline || j.Steps >= 180) { EndJourney("blocked", "limit"); return; }
        if (flight is { } moving)
        {
            send = FinishWaiting(moving, v, now) ?? ContinueWalk(j, moving, v, now);
            return;
        }
        if (now < nextStride || v.Walk is not { } w || !Stopped(w) || now - v.Tick > 150) return;
        if (departures == 0 && !v.Dead && w.DurationMs < 320) return;
        var goal = Goal(j.Request, v);
        if (goal == null)
        { EndJourney("cancelled", "objective"); return; }
        if (goal.Value.Gap(j.Goal.X, j.Goal.Y) > .25f)
        {
            // Keep tracking only the same visible, identified player. Losing
            // line of sight revokes the goal above. Do not refresh the time,
            // distance or obstruction budgets when following a moving player.
            if (j.Request.Kind != "follow")
            { EndJourney("cancelled", "objective"); return; }
            j.Goal = goal.Value;
            j.Path.Clear();
            j.Wait = 0;
            j.WaitingAt = null;
            j.At = 0;
        }
        if (j.Goal.Near(w.X, w.Y))
        {
            bool reachable = j.Request.Kind switch
            {
                "to_vent" => v.Vents.Any(x => x.Id == j.Request.Target && x.Reachable),
                "to_body" => ResolveBody(j.Request, v)?.Reachable == true,
                "to_button" => v.Button?.Reachable == true,
                "to_cams" => v.Cameras?.Desk?.Reachable == true,
                "to_alarm" => v.Alarms.FirstOrDefault(a => a.System == j.Request.Target)?
                    .Stops.ElementAtOrDefault(j.Request.Number)?.Reachable == true,
                "to_task" => NearTask(j.Request, v),
                _ => true
            };
            if (reachable) { EndJourney("confirmed", "arrival"); return; }
        }
        // A single measured correction may put a console in reach. Never
        // infer success from an estimated destination or repeat the nudge.
        if (j.TriedApproach) { EndJourney("blocked", "console-out-of-reach"); return; }
        if (j.Request.Kind is "to_task" or "to_cams" && !v.Dead && ConsoleApproach(w, j.Goal) is { } last)
        {
            if (w.Parked && !CanRestart(w, last.Hundredths, v)) return;
            if (map.ReadMatch(slot)?.Revision != v.Revision || incoming.Reader.TryPeek(out _)) return;
            send = new Send(peer.Walk(unchecked((ushort)(w.Sequence + 1)), w.X, w.Y, last.Heading,
                last.Hundredths, w.Speed, w.FixedSeconds, w.Parked ? WalkPart.Restart : WalkPart.Step),
                DeliveryKind.Unreliable);
            flight = new(j.Request.Id, w, last.Heading, last.Hundredths, now);
            j.TriedApproach = true;
            ++j.Steps;
            ResultFor(j.Request.Id, "move", "sent", "console-approach");
            return;
        }
        if (j.Path.Count == 0 || !j.Surveyed && w.Floor.Length != 0)
        {
            var visible = j.Request.Kind is "roam" or "to_task" or "to_cams" ? v.Nearby : null;
            j.Path = LocalSkeldRoute.Path(w.X, w.Y, j.Goal, w.Floor, v.Dead, j.Obstacles, w.Restricted,
                visible, visible == null ? null : horizontalFirst,
                spreadOut: j.Request.Kind == "roam" && j.Retries == 0 && !j.Escape);
            j.At = 0;
            j.Surveyed = w.Floor.Length != 0;
        }
        while (j.At < j.Path.Count - 1 && j.Path[j.At].Near(w.X, w.Y)) ++j.At;
        var target = j.Path[j.At];
        float tx = target.X, ty = target.Y - (target.Below ? Math.Min(.24f, target.Radius * .6f) : 0);
        var choice = ChooseStride(j, w, tx, ty, v.Dead ? 2 : departures);
        bool side = choice == null && j.Escape;
        if (side) choice = Alternatives(j, w);
        if (choice == null)
        {
            if (j.Wait == 0) { j.Wait = now; j.WaitingAt = w; return; }
            bool sameWall = j.Surveyed && !v.Dead && j.Request.Kind != "follow" &&
                SameWall(j.WaitingAt, w);
            if (now - j.Wait < (sameWall ? 160 : 340)) return;
            foreach (StepHeading h in Enum.GetValues<StepHeading>())
            {
                if (Limit(w, h) > 0) continue;
                var (ux, uy) = h.Unit();
                j.Obstacles.Add(FloorGrid.Cell(w.X + ux * FloorGrid.Unit, w.Y + uy * FloorGrid.Unit));
            }
            if (j.Retries == 2)
            {
                EndJourney("blocked", "footprint-" + w.Axes + (j.Surveyed ? "-grid" : "-graph"));
                return;
            }
            Replan(v, "footprint", now, sameWall);
            return;
        }
        j.Wait = 0;
        j.WaitingAt = null;
        var (heading, tenths) = choice.Value;
        if (tenths == 1 && !side && !v.Dead && j.Surveyed && j.At + 1 < j.Path.Count &&
            CornerExit(w, target, j.Path[j.At + 1]) is { } exit)
        {
            var (ux, uy) = exit.Unit();
            if (!j.Recent.Any(p => Math.Abs(p.X - (w.X + ux * .2f)) < .065f &&
                                   Math.Abs(p.Y - (w.Y + uy * .2f)) < .065f))
                (heading, tenths) = (exit, 2);
        }
        int opening = side || w.Parked ? 0 : Opening(w, heading, tenths);
        var part = w.Parked ? WalkPart.Restart : opening > 0 ? WalkPart.Begin : WalkPart.Step;
        int hundredths = 10 * (opening > 0 ? opening : tenths);
        if (w.Parked)
        {
            if (hundredths < 10 || !CanRestart(w, 10, v)) return;
            hundredths = 10;
        }
        // Recheck the exact observation at handoff. A map update can only
        // delay a stride, never grant one based on older clearance.
        if (map.ReadMatch(slot)?.Revision != v.Revision || incoming.Reader.TryPeek(out _)) return;
        send = new Send(peer.Walk(unchecked((ushort)(w.Sequence + 1)), w.X, w.Y, heading, hundredths,
            w.Speed, w.FixedSeconds, part), DeliveryKind.Unreliable);
        flight = new(j.Request.Id, w, heading, hundredths, now,
            opening > 0 ? PeerCodec.WalkSamples(hundredths, w.Speed, w.FixedSeconds, part) : 0);
        j.Escape = false;
        if (side) j.Path.Clear();
        j.Recent.Enqueue((w.X, w.Y));
        if (j.Recent.Count > 10) j.Recent.Dequeue();
        ++j.Steps;
        ResultFor(j.Request.Id, "move", "sent", side ? "sidestep" : "");
    }

    private static int Limit(WalkSurface w, StepHeading h)
    {
        int n = w.Clear((int)h);
        while (n > 0 && PeerCodec.WalkSamples(n * 10, w.Speed, w.FixedSeconds) == 0) --n;
        return n;
    }

    // After a failed leg choose one freshly cleared lateral step. A* will
    // start over at its observed endpoint, never at the proposed position.
    private static (StepHeading, int)? Alternatives(Journey route, WalkSurface w)
    {
        (StepHeading, int)? best = null;
        float score = float.PositiveInfinity;
        foreach (StepHeading h in Enum.GetValues<StepHeading>())
        {
            int n = Math.Min(3, Limit(w, h));
            if (n < 1) continue;
            var (ux, uy) = h.Unit();
            float x = w.X + ux * .1f * n, y = w.Y + uy * .1f * n;
            if (x is <= -23 or >= 19 || y is <= -19 or >= 7 ||
                route.Obstacles.Contains(FloorGrid.Cell(x, y)) ||
                route.Recent.Any(p => Math.Abs(p.X - x) < .14f && Math.Abs(p.Y - y) < .14f)) continue;
            float cost = route.Goal.Gap(x, y);
            if (cost >= score) continue;
            score = cost;
            best = (h, n);
        }
        return best;
    }

    // Identical settled clearance twice on a surveyed floor lets the route
    // planner look for another path sooner. It never grants a movement.
    internal static bool SameWall(WalkSurface? first, WalkSurface w) =>
        first != null && first.Floor.Length != 0 && w.Floor.Length != 0 &&
        Stopped(first) && Stopped(w) && first.Separating == 0 && w.Separating == 0 &&
        first.Restricted == null && w.Restricted == null && w.Sequence == first.Sequence &&
        w.X == first.X && w.Y == first.Y && w.Axes == first.Axes && w.Lengths == first.Lengths &&
        w.Speed == first.Speed && w.FixedSeconds == first.FixedSeconds &&
        w.DurationMs - first.DurationMs >= 150 && w.Stable > first.Stable;

    // A one-tenth correction can force a stop just shy of a corner. If
    // two tenths along the exit aisle would land inside that same corner,
    // take a rolling start there instead. No waypoint is removed or marked
    // reached here. Final destinations, contacts and consoles stay exact.
    internal static StepHeading? CornerExit(WalkSurface w, Place corner, Place next)
    {
        if (w.Separating != 0 || w.Restricted != null || corner.Below || corner.Radius != .14f ||
            corner.Near(w.X, w.Y)) return null;
        float dx = next.X - corner.X, dy = next.Y - corner.Y;
        StepHeading exit;
        if (Math.Abs(dx) < .005f && Math.Abs(dy) >= .2f)
            exit = dy > 0 ? StepHeading.Up : StepHeading.Down;
        else if (Math.Abs(dy) < .005f && Math.Abs(dx) >= .2f)
            exit = dx > 0 ? StepHeading.Right : StepHeading.Left;
        else return null;
        var (ux, uy) = exit.Unit();
        float x = w.X + ux * .2f, y = w.Y + uy * .2f;
        if (x is <= -23 or >= 19 || y is <= -19 or >= 7 ||
            !corner.Near(x, y) || next.Gap(x, y) >= next.Gap(w.X, w.Y) ||
            Opening(w, exit, 2) != 2) return null;
        return exit;
    }

    // Do not fill the receiver's position queue just as the game releases
    // players around the meeting table. Require two actual settled endpoints
    // before using a full leg. A missed step cannot advance this counter.
    internal static int DepartureLimit(int settled, int allowed) =>
        Math.Min(allowed, settled <= 0 ? 3 : settled == 1 ? 6 : WalkSurface.MaxTenths);

    private static (StepHeading, int)? ChooseStride(Journey route, WalkSurface w, float tx, float ty,
        int settled)
    {
        float distance = MathF.Sqrt((tx - w.X) * (tx - w.X) + (ty - w.Y) * (ty - w.Y));
        (StepHeading, int)? best = null;
        foreach (StepHeading h in Enum.GetValues<StepHeading>())
        {
            int limit = DepartureLimit(settled, Limit(w, h));
            if (limit < 1) continue;
            var (ux, uy) = h.Unit();
            float towards = ux * (tx - w.X) + uy * (ty - w.Y);
            if (towards < .05) continue;
            int n = Math.Clamp((int)Math.Round(towards * 10), 1, limit);
            float x = w.X + ux * .1f * n, y = w.Y + uy * .1f * n;
            if (x is <= -23 or >= 19 || y is <= -19 or >= 7 ||
                route.Recent.Any(old => Math.Abs(old.X - x) < .065f && Math.Abs(old.Y - y) < .065f)) continue;
            float gap = MathF.Sqrt((x - tx) * (x - tx) + (y - ty) * (y - ty));
            if (gap >= distance) continue;
            distance = gap;
            best = (h, n);
        }
        return best;
    }

    private bool NearTask(Input command, MatchView view)
    {
        bool ok = false;
        CheckTaskDistance(command, view, ref ok);
        return ok;
    }

    partial void TaskGoal(Input command, MatchView view, ref Place? place);
    partial void CheckTaskDistance(Input command, MatchView view, ref bool ok);
}
