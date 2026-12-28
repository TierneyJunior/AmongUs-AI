using System.Runtime.Versioning;
using EHR.LightweightPeer;
using EHR.PrivateHost;
using Place = EHR.LightweightTransport.LocalSkeldRoute.Place;
using WalkPart = EHR.LightweightPeer.PeerCodec.WalkPart;

namespace EHR.LightweightTransport;

[SupportedOSPlatform("windows")]
internal sealed partial class PrivateMatchClient
{
    // Some usable stations lie just beyond a floor cell beside a wall.
    // Prefer one short forward step over a series of lateral retries, only
    // if the entire step fits the current cast and ends inside task range.
    internal static (StepHeading Heading, int Hundredths)? ConsoleApproach(WalkSurface feet, Place goal)
    {
        if (!Stopped(feet) || feet.Approach == 0 || !(goal.Radius is >= .1f and <= 5) ||
            goal.Near(feet.X, feet.Y) || goal.Gap(feet.X, feet.Y) > goal.Radius + .09f ||
            PeerCodec.WalkSamples(10, feet.Speed, feet.FixedSeconds) <= 0) return null;
        foreach (var dir in Enum.GetValues<StepHeading>())
        {
            int n = feet.FinalHundredths((int)dir);
            if (n == 0) continue;
            var (ux, uy) = dir.Unit();
            float x = feet.X + ux * .01f * n, y = feet.Y + uy * .01f * n;
            if (DeckGrid.InWorld(x, y) && goal.Near(x, y) &&
                goal.Gap(x, y) <= goal.Radius - .005f) return (dir, n);
        }
        return null;
    }

    internal static int PanelSpan(WalkSurface w, Station stop)
    {
        if (stop is not { Lip: { } point, Landing: null, Reachable: false } ||
            !Stopped(w) || w.Restricted != null || w.Separating != 0 ||
            !DeckGrid.InWorld(point.X, point.Y) || !(stop.Range is >= .1f and <= 5f) ||
            !Place.At(stop).Near(point.X, point.Y) || Place.At(stop).Near(w.X, w.Y) ||
            point.Y <= w.Y || point != ConsoleLanding.LowerEdge(stop.X, stop.Y, stop.Range)) return 0;
        float dx = point.X - w.X, dy = point.Y - w.Y;
        float square = dx * dx + dy * dy;
        int span = square <= .0001f * 100 ? 10 : 20;
        if (!(square >= .000025f && square <= .0001f * span * span)) return 0;
        return PeerCodec.WalkSamples(span, w.Speed, w.FixedSeconds,
            w.Parked ? WalkPart.Restart : WalkPart.Step) > 0 ? span : 0;
    }

    // The first packet starts a walk from rest. Prefer seven or eight evenly
    // spaced positions to a large burst. For tiny corrections and slow effects
    // the existing isolated, settled step is still available.
    internal static int BeginDistance(int limit, float speed, float seconds)
    {
        if (limit > WalkSurface.MaxTenths ||
            PeerCodec.WalkSamples(10, speed, seconds, WalkPart.Continue) == 0) return 0;
        for (int n = limit; n >= 2; --n)
            if (PeerCodec.WalkSamples(n * 10, speed, seconds, WalkPart.Begin) != 0) return n;
        return 0;
    }

    // At a meeting table, the padded body can already touch the scenery.
    // The helper tests the outward direction in 0.005 increments and caps
    // the first motion at 0.20. Keep that cap even when using a rolling start.
    internal static int Opening(WalkSurface w, StepHeading heading, int tenths)
    {
        int clear = w.Clear((int)heading);
        if (!Stopped(w) || tenths > clear) return 0;
        if ((w.Separating & (int)heading) != 0 &&
            (w.Restricted != null || tenths != 2 || clear != 2)) return 0;
        return BeginDistance(tenths, w.Speed, w.FixedSeconds);
    }

    // A visible bystander alone is not a reason to brake every few tenths.
    // Hand control back for actionable targets and newly visible emergencies.
    internal static bool NeedsDecision(MatchView v, MatchView before, string kind)
    {
        if (v.Dead) return false;
        if (kind != "to_body" && v.Powers?.Report == true &&
            v.Bodies.Any(b => before.Powers?.Report != true ||
                !before.Bodies.Any(old => old.Id == b.Id && (!b.Reachable || old.Reachable))))
            return true;
        if (v.Alarms.Any(a => !before.Alarms.Any(old => old.System == a.System))) return true;
        static bool InReach(MatchView view, Encounter q) =>
            view.Powers is { } p && (p.Kill || view.Uses?.Signals?.PetAttack == true) &&
            p.Cooldown <= .4f && q.Visible && q.Targetable && !q.Ally && q.Distance <= p.Range + .25f;
        return v.Nearby.Any(q => InReach(v, q) && !before.Nearby.Any(old =>
            old.Control == q.Control && old.Id == q.Id && InReach(before, old)));
    }

    internal static bool CurrentMotion(Pose pose, Room room, MatchView view, int pid, long now) =>
        room.Valid(now, pid) && room.Phase == RoomPhase.Playing && room.Round == view.Round &&
        room.Host == view.Host && room.Ship == view.Ship && view.Phase == (int)room.Phase &&
        view.Ready && !view.InVent && view.Meeting == null && view.Uses?.Signals?.Hold != true &&
        now - view.Tick is >= 0 and <= 150 && pose.Request.Actor == view.Actor &&
        pose.Request.Match == 1 && pose.Request.Valid(room, now) && pose.Tick >= pose.Request.Tick &&
        pose.Tick >= view.Tick && pose.Tick <= pose.Request.ObserveUntil && now - pose.Tick is >= 0 and <= 72 &&
        pose.Motion.Matches(view) && PlayingBack(pose.Motion, now - pose.Tick);

    // A short continuation cannot start a stopped receiver. If the last
    // queued sample is already playing (or could be by the time we send),
    // let that leg finish. Restart with a full opening after a real stop.
    internal static bool PlayingBack(MotionSample m, long elapsed) =>
        elapsed is >= 0 and <= 72 && m.Queue is >= 2 and <= MotionSample.RefillWindow &&
        m.FixedSeconds is >= .005f and <= .06f && elapsed < (m.Queue - 1) * m.FixedSeconds * 1000;

    private static WalkSurface MovingFeet(MotionSample m) =>
        new(m.X, m.Y, m.Sequence, m.Axes, m.Speed, 0, m.Queue, 0,
            FixedSeconds: m.FixedSeconds, Lengths: m.Lengths, Separating: m.Separating);

    private static bool Progress(Stride s, MotionSample m, float travel) =>
        s.StreamSamples > 0 && s.Correct(m.Sequence) && m.Frame > s.LastFrame &&
        PlayingBack(m, 0) && m.Speed == s.From.Speed &&
        m.FixedSeconds == s.From.FixedSeconds && travel > s.LastTravel + .006f &&
        s.Length - travel is >= -.005f and <= .70f && m.Axes >= 0;

    private static int ContinuationSamples(MotionSample m, int n)
    {
        int count = PeerCodec.WalkSamples(n, m.Speed, m.FixedSeconds, WalkPart.Continue);
        return count > 0 && m.Queue + count <= 10 && (m.Queue + count) * m.FixedSeconds <= .42f ? count : 0;
    }

    // The entire unplayed portion, including positions already in the receiver,
    // must lie inside a NEW sweep from this player's actual feet. A matching
    // sequence alone never authorizes an extension or confirms arrival.
    // Keep at most one turn ahead of the measured feet. While approaching a
    // turn, progress is negative distance remaining to the corner. At the
    // corner it becomes distance along the new direction. Never turn twice
    // before the body actually traverses the first intersection.
    internal static int Extension(Stride s, MotionSample m, float tx, float ty, out float travel,
        StepHeading heading = 0)
    {
        if (s.Across != 0) { travel = 0; return 0; }
        if (heading == 0) heading = s.Heading;
        var (ux, uy) = s.Heading.Unit();
        var (nx, ny) = heading.Unit();
        float dx = m.X - s.From.X, dy = m.Y - s.From.Y;
        travel = ux * dx + uy * dy;
        bool turning = heading != s.Heading;
        bool entering = Math.Abs(dx * uy - dy * ux) > .009f;
        float arc = s.Arc * .01f;
        if (arc > 0 && travel < arc - .009f && (turning || !Inside(m, s.From.X, s.From.Y) ||
            !Inside(m, s.EndX, s.EndY))) return 0;
        if (entering && s.FromDiagonal)
        {
            if (turning || s.Entry == 0 || s.LastTravel > .009f || s.Arc != 0) return 0;
            var (ax, ay) = s.Entry.Unit();
            float along = ax * dx + ay * dy;
            if (along >= 0 || Math.Abs(along - travel) > .013f) return 0;
            travel = (along + travel) * PeerCodec.DiagonalUnit;
        }
        else if (entering)
        {
            if (turning || s.Entry == 0 || s.LastTravel > Math.Max(.08f, arc) ||
                !(travel >= -.01f && travel <= Math.Max(.10f, arc + .01f))) return 0;
            var (ax, ay) = s.Entry.Unit();
            float before = -(ax * dx + ay * dy);
            if (!(before > 0 && before <= .62f + arc)) return 0;
            if (arc > 0)
            {
                // The measured feet must still be on the entry line or on
                // the actual sampled arc. A diagonal shortcut is not evidence.
                float u = Math.Max(0, arc - before), v = arc - travel;
                if (Math.Abs(MathF.Sqrt(u * u + v * v) - arc) > .014f ||
                    !Inside(m, s.From.X - ax * arc, s.From.Y - ay * arc)) return 0;
            }
            travel -= before;
        }
        float remaining = s.Length - travel;
        // Require measured travel beyond the entire initial contact check,
        // a fresh clear disk and no residual contact before the first refill.
        // The normal sweep below still covers every unplayed position.
        if (s.LeavingContact && (!(travel >= .06f && m.FreeRadius is > 0 and <= MotionSample.MaxRadius) ||
            m.Separating != 0 || s.Hundredths != 20 || s.From.Restricted != null)) return 0;
        if (!Progress(s, m, travel) || (m.Separating & ((int)s.Heading | (int)heading)) != 0 ||
            turning && ux * nx + uy * ny != 0) return 0;
        float ahead = nx * (tx - s.EndX) + ny * (ty - s.EndY);
        if (!(ahead >= .05f && ahead < 44f)) return 0;
        var feet = MovingFeet(m);
        int budget = feet.Clear((int)heading);
        if (!turning && !entering) budget -= (int)Math.Ceiling(Math.Max(0, remaining) * 10);
        // Convert the same conservative, whole-tenth sweep budget to hundredths.
        // At 30 Hz, 30/4, 23/3 and 15/2 keep nearly identical sample spacing.
        int limit = 10 * Math.Min(budget, (int)Math.Round(ahead * 10));
        foreach (int n in PeerCodec.RefillHundredths)
        {
            if (n > limit) continue;
            float x = s.EndX + nx * .01f * n, y = s.EndY + ny * .01f * n;
            // The corner and both arms must fit the current, padded, unobstructed
            // disk. Checking only the exit would cut corners beside a table.
            if ((turning || entering || arc > 0 && travel < arc - .009f) && (!Inside(m, x, y) || !Inside(m, s.EndX, s.EndY) ||
                entering && !Inside(m, s.From.X, s.From.Y))) continue;
            if (DeckGrid.InWorld(x, y) && ContinuationSamples(m, n) > 0) return n;
        }
        return 0;
    }

    private static bool Inside(MotionSample m, float x, float y)
    {
        float dx = m.X - x, dy = m.Y - y;
        return m.FreeRadius is > 0 and <= MotionSample.MaxRadius &&
            dx * dx + dy * dy <= m.FreeRadius * m.FreeRadius;
    }

    // Approach an actual change of direction tangentially. Keep the full
    // quarter-circle inside the triangle of its start, virtual corner and
    // exit. All three are checked against the SAME fresh padded disk. The
    // usual refill still checks the sequence, clock and previous progress.
    internal static int Bend(Stride s, MotionSample m, float x, float y,
        out StepHeading exit, out float travel)
    {
        var (ux, uy) = s.Heading.Unit();
        float dx = x - s.EndX, dy = y - s.EndY;
        float ahead = ux * dx + uy * dy;
        exit = 0;
        travel = 0;
        if (!(ahead is >= .025f and <= .29f) || Math.Abs(ux * dy - uy * dx) < .26f ||
            s.LeavingContact || m.Separating != 0) return 0;
        var turn = ux != 0 ? (dy > 0 ? StepHeading.Up : StepHeading.Down)
            : (dx > 0 ? StepHeading.Right : StepHeading.Left);
        int available = Extension(s, m, x, y, out travel, turn);
        if (available == 0 || travel < s.Arc * .01f - .009f) return 0;
        var (nx, ny) = turn.Unit();
        var feet = MovingFeet(m);
        float sweep = feet.Clear((int)s.Heading) * .1f;
        foreach (int n in PeerCodec.RefillHundredths)
        {
            int count = PeerCodec.WalkSamples(n, m.Speed, m.FixedSeconds, WalkPart.Continue);
            float r = PeerCodec.BendRadius(n) * .01f;
            if (n > available || count == 0 || r == 0 || Math.Abs(r - ahead) > .101f ||
                s.Length - travel + r > sweep || m.Queue + count > 10 ||
                (m.Queue + count) * m.FixedSeconds > .42f) continue;
            float cx = s.EndX + ux * r, cy = s.EndY + uy * r;
            float ex = cx + nx * r, ey = cy + ny * r;
            if (DeckGrid.InWorld(ex, ey) && Inside(m, s.EndX, s.EndY) &&
                Inside(m, cx, cy) && Inside(m, ex, ey))
            {
                exit = turn;
                return n;
            }
        }
        return 0;
    }

    internal static StepHeading Toward(Stride s, float x, float y)
    {
        var (ux, uy) = s.Heading.Unit();
        float dx = x - s.EndX, dy = y - s.EndY;
        if (ux * dx + uy * dy >= .05f) return s.Heading;
        if (ux != 0 && Math.Abs(dy) >= .05f) return dy > 0 ? StepHeading.Up : StepHeading.Down;
        if (uy != 0 && Math.Abs(dx) >= .05f) return dx > 0 ? StepHeading.Right : StepHeading.Left;
        return s.Heading;
    }

    internal static Stride Turned(Stride s, MotionSample m, StepHeading heading, int n,
        float travel, long now, int count, bool round)
    {
        int radius = round ? PeerCodec.BendRadius(n) : 0;
        var (ax, ay) = s.Heading.Unit();
        float r = radius * .01f;
        var from = s.From with { X = s.EndX + ax * r, Y = s.EndY + ay * r };
        // The visible endpoint is r beyond the virtual corner. Charge the
        // full refill once; neither projection can confirm an arrival.
        return new(s.Action, from, heading, round ? radius : n, now, s.Samples + count,
            travel - s.Length - r, m.Frame, s.Heading,
            s.PreviousHundredths + s.Hundredths + (round ? n - radius : 0),
            radius, s.Bends + (round ? 1 : 0), Diagonals: s.Diagonals);
    }

    // Refill only a stationary tail the host already accepted from this
    // guest. The previous flight must still be outstanding. A new turn,
    // move, interaction or successful arrival still needs a fresh surface.
    internal static int RestFill(Stride s, MotionSample m, WaitingTail tail, long now)
    {
        if (s.RestSamples != 0 || now - s.At is < 700 or > 1900 ||
            m.Queue is < 2 or > MotionSample.RefillWindow || tail.Count != m.Queue ||
            tail.Sequence != m.Sequence || !s.Correct(m.Sequence) ||
            m.FixedSeconds != s.From.FixedSeconds || !(m.FixedSeconds is >= .005f and <= .0525f) ||
            m.Speed != s.From.Speed || !(m.Speed is > 0 and <= 20) ||
            !(DeckGrid.InWorld(tail.X, tail.Y)) ||
            !(Math.Abs(tail.X - s.EndX) <= .002f && Math.Abs(tail.Y - s.EndY) <= .002f) ||
            !(Math.Abs(m.X - tail.X) <= .105f * (tail.Count - 1) + .01f &&
              Math.Abs(m.Y - tail.Y) <= .105f * (tail.Count - 1) + .01f)) return 0;
        return 8 - m.Queue;
    }

    private Send? FinishWaiting(Stride s, MatchView v, long now)
    {
        if (v.Waiting is not { } tail || v.Walk != null || v.Cameras?.Watching == true ||
            s.RestSamples != 0 || now - s.At < 700) return null;
        var pose = map.ReadPose(slot);
        if (!CurrentMotion(pose, latest, v, pid, now) ||
            !(Math.Abs(pose.Motion.X - v.X) < .003f && Math.Abs(pose.Motion.Y - v.Y) < .003f)) return null;
        int count = RestFill(s, pose.Motion, tail, now);
        if (count == 0) return null;
        var command = new Send(peer.FinishWalk(unchecked((ushort)(tail.Sequence + 1)), tail.X, tail.Y, count),
            DeliveryKind.Unreliable);
        if (map.ReadPose(slot) != pose || map.ReadMatch(slot)?.Revision != v.Revision ||
            incoming.Reader.TryPeek(out _) || !CurrentMotion(pose, latest, v, pid, Environment.TickCount64))
            return null;
        flight = s with { RestSamples = count };
        return command;
    }

    private Send? ContinueWalk(Journey j, Stride s, MatchView v, long now)
    {
        if (s.StreamSamples == 0 || j.Request.Id != s.Action || j.At >= j.Path.Count ||
            now - s.At is < 28 or > 520 || j.Escape || j.Reconsider) return null;
        var pose = map.ReadPose(slot);
        if (!CurrentMotion(pose, latest, v, pid, now)) return null;
        var m = pose.Motion;
        if (!s.Correct(m.Sequence) ||
            Goal(j.Request, v) is not { } goal || goal.Near(s.EndX, s.EndY)) return null;
        bool tracking = goal.Gap(j.Goal.X, j.Goal.Y) > .25f;
        if (tracking && j.Request.Kind != "follow") return null;
        int at = j.At;
        while (at < j.Path.Count - 1 && j.Path[at].Near(s.EndX, s.EndY)) ++at;
        // Refresh a moving destination only from this guest's current sight.
        // Neither sight nor a waypoint replaces the fresh footprint sweep.
        var target = tracking ? goal : j.Path[at];
        if (s.Across != 0)
        {
            if (tracking || ContinueDiagonal(s, m, target, now) is not { } onward) return null;
            return SendRefill(onward.Next, onward.Length, at, false);
        }
        if (!tracking && j.Retries == 0 && at + 1 < j.Path.Count && target.OpenTurn > 0 &&
            BeginDiagonal(s, m, target, j.Path[at + 1], now) is { } diagonal)
            return SendRefill(diagonal.Next, diagonal.Length, at + 1, false);

        float y = target.Y - (target.Below ? Math.Min(.24f, target.Radius * .6f) : 0);
        var (ax, ay) = s.Heading.Unit();
        float forward = ax * (target.X - s.EndX) + ay * (y - s.EndY);
        float offset = Math.Abs(ay * (target.X - s.EndX) - ax * (y - s.EndY));
        var look = target;
        bool peek = !tracking && at + 1 < j.Path.Count && offset < .075f &&
            forward is >= .025f and <= .65f;
        if (peek) look = j.Path[at + 1];
        float ly = look.Y - (look.Below ? Math.Min(.24f, look.Radius * .6f) : 0);
        var heading = Toward(s, target.X, y);
        float travel = 0;
        int n = 0;
        bool liningUp = Math.Abs(ax * (look.X - target.X) + ay * (ly - y)) < .075f &&
            Math.Abs(ay * (look.X - s.EndX) - ax * (ly - s.EndY)) >= .26f;
        if (liningUp && forward is >= .025f and <= .29f)
        {
            n = Bend(s, m, look.X, ly, out var exit, out travel);
            if (n > 0 && peek)
            {
                // Only pass an intermediate waypoint if the sampled turn
                // itself visits it. Never skip a task, body or interaction.
                int steps = PeerCodec.WalkSamples(n, m.Speed, m.FixedSeconds, WalkPart.Continue);
                var (dx, dy) = PeerCodec.BendPoint(s.Heading, exit, n, (steps + 1) / 2, steps);
                if (target.Near(s.EndX + dx, s.EndY + dy)) ++at;
                else n = 0;
            }
            if (n > 0) heading = exit;
        }
        bool round = n != 0;
        // Leave a little space to steer on the following fresh observation.
        // Never shorten the approach beside a wall or at residual contact.
        if (n == 0 && liningUp && forward is > .29f and < .49f &&
            m.FreeRadius >= .67f && m.Separating == 0 && heading == s.Heading)
            n = Extension(s, m, target.X - ax * .17f, y - ay * .17f, out travel, heading);
        if (n == 0) n = Extension(s, m, target.X, y, out travel, heading);
        if (n == 0) return null;

        int count = PeerCodec.WalkSamples(n, m.Speed, m.FixedSeconds, WalkPart.Continue);
        bool turning = heading != s.Heading;
        // Keep the sequence base fixed across a turn. Only the corner used
        // for measuring this arm changes. Its coordinates never confirm arrival.
        var next = turning
            ? Turned(s, m, heading, n, travel, now, count, round)
            : s with { Hundredths = s.Hundredths + n, StreamSamples = s.Samples + count,
                LastTravel = travel, LastFrame = m.Frame, At = now };
        return SendRefill(next, n, at, round);

        Send? SendRefill(Stride proposed, int length, int cursor, bool bend)
        {
            if (j.Recent.Any(p => Math.Abs(p.X - proposed.EndX) < .065f && Math.Abs(p.Y - proposed.EndY) < .065f))
                return null;
            var command = new Send(peer.Walk(unchecked((ushort)(m.Sequence + 1)), s.EndX, s.EndY,
                proposed.Heading, length, m.Speed, m.FixedSeconds, WalkPart.Continue, bend ? s.Heading : 0, proposed.Across),
                DeliveryKind.Unreliable);
            // Try again from fresh evidence if either the room or physics advanced
            // while deciding. Never accumulate a backlog or retry an unobserved send.
            if (map.ReadPose(slot) != pose || map.ReadMatch(slot)?.Revision != v.Revision ||
                incoming.Reader.TryPeek(out _) || !CurrentMotion(pose, latest, v, pid, Environment.TickCount64))
                return null;

            // Charge turns and traversed distance to the original route budget.
            const int block = 10 * WalkSurface.MaxTenths;
            if (proposed.Heading != s.Heading || proposed.Across != s.Across ||
                (proposed.Hundredths - 1) / block > (s.Hundredths - 1) / block)
            {
                ++j.Steps;
                j.Recent.Enqueue((s.EndX, s.EndY));
                if (j.Recent.Count > 10) j.Recent.Dequeue();
            }
            if (tracking)
            {
                j.Goal = goal;
                j.Path = [goal];
                j.At = 0;
            }
            else j.At = cursor;
            flight = proposed;
            return command;
        }
    }
}
