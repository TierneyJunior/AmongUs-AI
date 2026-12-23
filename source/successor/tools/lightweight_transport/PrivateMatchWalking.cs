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
            if (x is > -23 and < 19 && y is > -19 and < 7 && goal.Near(x, y) &&
                goal.Gap(x, y) <= goal.Radius - .005f) return (dir, n);
        }
        return null;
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
        pose.Motion.Matches(view);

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
        if (heading == 0) heading = s.Heading;
        var (ux, uy) = s.Heading.Unit();
        var (nx, ny) = heading.Unit();
        float dx = m.X - s.From.X, dy = m.Y - s.From.Y;
        travel = ux * dx + uy * dy;
        bool turning = heading != s.Heading;
        bool entering = Math.Abs(dx * uy - dy * ux) > .009f;
        if (entering)
        {
            if (turning || s.Entry == 0 || s.LastTravel > .08f || !(travel is >= -.01f and <= .10f)) return 0;
            var (ax, ay) = s.Entry.Unit();
            float before = -(ax * dx + ay * dy);
            if (!(before is > 0 and <= .62f)) return 0;
            travel -= before;
        }
        float remaining = s.Length - travel;
        // Require measured travel beyond the entire initial contact check,
        // a fresh clear disk and no residual contact before the first refill.
        // The normal sweep below still covers every unplayed position.
        if (s.LeavingContact && (!(travel >= .06f && m.FreeRadius is > 0 and <= MotionSample.MaxRadius) ||
            m.Separating != 0 || s.Hundredths != 20 || s.From.Restricted != null)) return 0;
        if (s.StreamSamples <= 0 || !s.Correct(m.Sequence) || m.Frame <= s.LastFrame ||
            m.Queue is < 0 or > MotionSample.RefillWindow || m.Speed != s.From.Speed || m.FixedSeconds != s.From.FixedSeconds ||
            !(travel > s.LastTravel + .006f && remaining >= -.005f && remaining <= .70f) ||
            (m.Separating & ((int)s.Heading | (int)heading)) != 0 || m.Axes < 0 ||
            turning && ux * nx + uy * ny != 0) return 0;
        float ahead = nx * (tx - s.EndX) + ny * (ty - s.EndY);
        if (!(ahead >= .05f && ahead < 44f)) return 0;
        var feet = new WalkSurface(m.X, m.Y, m.Sequence, m.Axes, m.Speed, 0, m.Queue, 0,
            FixedSeconds: m.FixedSeconds, Lengths: m.Lengths, Separating: m.Separating);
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
            if ((turning || entering) && (!Inside(m, x, y) || !Inside(m, s.EndX, s.EndY) ||
                entering && !Inside(m, s.From.X, s.From.Y))) continue;
            int count = PeerCodec.WalkSamples(n, m.Speed, m.FixedSeconds, WalkPart.Continue);
            if (x is > -23 and < 19 && y is > -19 and < 7 && count > 0 &&
                m.Queue + count <= 10 && (m.Queue + count) * m.FixedSeconds <= .42f) return n;
        }
        return 0;
    }

    private static bool Inside(MotionSample m, float x, float y)
    {
        float dx = m.X - x, dy = m.Y - y;
        return m.FreeRadius is > 0 and <= MotionSample.MaxRadius &&
            dx * dx + dy * dy <= m.FreeRadius * m.FreeRadius;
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
        float y = target.Y - (target.Below ? Math.Min(.24f, target.Radius * .6f) : 0);
        var heading = Toward(s, target.X, y);
        int n = Extension(s, m, target.X, y, out float travel, heading);
        if (n == 0) return null;

        int count = PeerCodec.WalkSamples(n, m.Speed, m.FixedSeconds, WalkPart.Continue);
        bool turning = heading != s.Heading;
        // Keep the sequence base fixed across a turn. Only the corner used
        // for measuring this arm changes. Its coordinates never confirm arrival.
        var next = turning
            ? new Stride(s.Action, s.From with { X = s.EndX, Y = s.EndY }, heading, n, now,
                s.Samples + count, travel - s.Length, m.Frame, s.Heading, s.PreviousHundredths + s.Hundredths)
            : s with { Hundredths = s.Hundredths + n, StreamSamples = s.Samples + count,
                LastTravel = travel, LastFrame = m.Frame, At = now };
        if (j.Recent.Any(p => Math.Abs(p.X - next.EndX) < .065f && Math.Abs(p.Y - next.EndY) < .065f))
            return null;
        var command = new Send(peer.Walk(unchecked((ushort)(m.Sequence + 1)), s.EndX, s.EndY,
            heading, n, m.Speed, m.FixedSeconds, WalkPart.Continue), DeliveryKind.Unreliable);
        // Try again from fresh evidence if either the room or physics advanced
        // while deciding. Never accumulate a backlog or retry an unobserved send.
        if (map.ReadPose(slot) != pose || map.ReadMatch(slot)?.Revision != v.Revision ||
            incoming.Reader.TryPeek(out _) || !CurrentMotion(pose, latest, v, pid, Environment.TickCount64))
            return null;

        // Charge turns and traversed distance to the original route budget.
        const int block = 10 * WalkSurface.MaxTenths;
        if (turning || (next.Hundredths - 1) / block > (s.Hundredths - 1) / block)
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
        else j.At = at;
        flight = next;
        return command;
    }
}
