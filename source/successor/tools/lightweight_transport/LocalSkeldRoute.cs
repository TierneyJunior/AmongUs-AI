using EHR.LightweightPeer;

namespace EHR.LightweightTransport;

// Single-guest, read-only room proposal. The public layout cannot establish
// current obstacle clearance, access, a console location or task eligibility.
internal static partial class LocalSkeldRoute
{
    // Immutable, actor-local history since the first blocked stop on this leg.
    // Checking a queued send a second time must not advance the trail.
    internal sealed record Trail(float X, float Y, Trail? Previous)
    {
        public override string ToString() => "Own detour history";
    }

    internal sealed record Course(Preview Plan, int Waypoint, int Tenths = 1)
    {
        internal Trail? Avoid { get; init; }
        internal int Detours { get; init; }
        internal bool Sidestep { get; init; }
        internal bool Rejoined { get; init; }
        internal SkeldConsoleTarget? ConsoleGoal { get; init; }
        internal int RoomSteps { get; init; }
        internal bool FinalStep { get; init; }
        // After three doorway strides, only V12 may finish the last unit
        // to the final public waypoint. No search or detour after binding.
        internal bool CanAdvanceInRoom(SkeldStepSample pose) =>
            pose.ConsoleTrial && pose.Stopped && pose.InStartRoom(Plan.Task)
            && ConsoleGoal == null && pose.ConsoleTarget == null && !Reached(pose)
            && (RoomSteps < 3 || pose.TaskTrial && pose.LongRoute && RoomSteps < 8
                && Waypoint == Plan.Waypoints.Length - 1 && GapToPoint(pose) <= 1.0);
        // This count belongs to the last sent command. Re-reading a stop
        // cannot increment it. Skipped points at spawn never had a command.
        internal int PriorArrivals { get; init; }
        internal int ArrivalsAt(SkeldStepSample pose) =>
            PriorArrivals + (ConsoleGoal == null && pose.Stopped && Reached(pose) ? 1 : 0);

        internal bool Reached(SkeldStepSample pose) => GapToPoint(pose) <= WaypointTolerance;

        private double GapToPoint(SkeldStepSample pose)
        {
            var point = Points[Index[Plan.Waypoints[Waypoint]]];
            return Length(point.X - pose.X, point.Y - pose.Y);
        }
        // Measure the last commanded leg before advancing it. A gateway is
        // only a map reference. Room overlap is independently required.
        internal LocalApproach Measure(SkeldStepSample pose)
        {
            var point = Points[Index[Plan.Waypoints[Waypoint]]];
            double dx = point.X - pose.X, dy = point.Y - pose.Y;
            double gap = Length(dx, dy), left = gap, best = gap;
            int trail = 0, axes = 0, blocked = 0;
            for (var at = Avoid; at != null; at = at.Previous)
            {
                best = Math.Min(best, Length(point.X - at.X, point.Y - at.Y));
                ++trail;
            }
            for (int i = Waypoint + 1; i < Plan.Waypoints.Length; ++i)
            {
                var next = Points[Index[Plan.Waypoints[i]]];
                left += Length(next.X - point.X, next.Y - point.Y);
                point = next;
            }
            void Count(double delta, StepHeading negative, StepHeading positive)
            {
                if (Math.Abs(delta) < 0.10 || gap <= WaypointTolerance) return;
                ++axes;
                if ((pose.ClearMask & (byte)(delta < 0 ? negative : positive)) == 0) ++blocked;
            }
            Count(dx, StepHeading.Left, StepHeading.Right);
            Count(dy, StepHeading.Down, StepHeading.Up);
            static int Milli(double value) => (int)Math.Round(value * 1000);
            return new(Milli(gap), Milli(left), axes, blocked, trail, Milli(best));
        }

        public override string ToString() => "Own Skeld course";
    }
    private const double WaypointTolerance = 0.20;
    internal sealed record Preview(uint Task, string[] Waypoints, double Distance)
    {
        public override string ToString() => "Own Skeld room preview";
    }

    // Only tasks whose unfinished stages belong to the same room.
    private static string? Gateway(OfflineSkeldTaskType? type, bool firstRoom) => type switch
    {
        OfflineSkeldTaskType.FuelEngines when firstRoom => "storage_center",
        OfflineSkeldTaskType.DivertPower when firstRoom => "electrical_upper_floor",
        OfflineSkeldTaskType.EmptyChute when firstRoom => "o2_door",
        OfflineSkeldTaskType.EmptyGarbage when firstRoom => "cafeteria_northeast_floor",
        OfflineSkeldTaskType.AlignEngineOutput when firstRoom => "upper_engine_door",
        OfflineSkeldTaskType.SwipeCard => "admin_door",
        OfflineSkeldTaskType.SubmitScan or OfflineSkeldTaskType.InspectSample => "medbay_door",
        OfflineSkeldTaskType.StartReactor or OfflineSkeldTaskType.UnlockManifolds => "reactor_door",
        OfflineSkeldTaskType.CalibrateDistributor => "electrical_upper_floor",
        OfflineSkeldTaskType.ClearAsteroids => "weapons_south_door",
        OfflineSkeldTaskType.ChartCourse or OfflineSkeldTaskType.StabilizeSteering => "navigation_door",
        OfflineSkeldTaskType.CleanO2Filter => "o2_door",
        OfflineSkeldTaskType.PrimeShields => "shields_door",
        _ => null
    };

    internal static Preview? Choose(SkeldStepSample pose, long now,
        IReadOnlyList<OfflineOwnTaskAssignmentEntry> tasks, IReadOnlyList<OfflineOwnTaskEntry> progress)
    {
        return pose.Stopped && pose.Valid(now) ? Plan(pose, tasks, progress, out _) : null;
    }

    // Use a stationary spawn observation from the route-specific host fixture.
    // Consider only a cardinal step that reduces distance to the next waypoint.
    internal static StepHeading? FirstStep(SkeldStepSample pose, long now,
        IReadOnlyList<OfflineOwnTaskAssignmentEntry> tasks, IReadOnlyList<OfflineOwnTaskEntry> progress) =>
        FirstStep(pose, now, tasks, progress, out _);

    internal static StepHeading? FirstStep(SkeldStepSample pose, long now,
        IReadOnlyList<OfflineOwnTaskAssignmentEntry> tasks, IReadOnlyList<OfflineOwnTaskEntry> progress,
        out RouteStepCheck check)
    {
        check = RouteStepCheck.InvalidSample;
        if (pose.Stopped || !pose.Valid(now) || pose.ClearMask is 0 or > 15) return null;
        if (Plan(pose, tasks, progress, out check) is not { } route) return null;
        return Steer(pose, new Course(route, 0), out _, out check);
    }

    // Continue the original plan without projecting the actor back onto the
    // nearest spawn waypoint. A newly assigned list invalidates this course.
    internal static StepHeading? NextStep(SkeldStepSample pose, long now,
        IReadOnlyList<OfflineOwnTaskAssignmentEntry> tasks, IReadOnlyList<OfflineOwnTaskEntry> progress,
        Course? previous, out Course? next, out RouteStepCheck check, bool avoidObstacles = false)
    {
        next = null;
        check = RouteStepCheck.InvalidSample;
        if (!pose.Valid(now) || (avoidObstacles && !pose.MultiWaypoint)
            || pose.SettledSteps is not int steps || steps >= pose.StepLimit
            || (previous == null) != (pose.SettledSteps == 0) || pose.ClearMask is 0 or > 15
            || !pose.InitialTasks!.Matches(tasks) || tasks.Count != progress.Count
            || progress.Where((t, i) => t.TaskId != i || t.Complete).Any()) return null;
        if (previous != null && pose.ConsoleTrial &&
            (previous.ConsoleGoal != null || previous.RoomSteps > 0 || pose.InStartRoom(previous.Plan.Task)))
            return ApproachConsole(pose, previous, out next, out check);
        if (previous == null)
        {
            if (Plan(pose, tasks, progress, out check, avoidObstacles) is not { } plan) return null;
            previous = new(plan, 0);
        }
        else if (previous.Reached(pose))
        {
            previous = previous with { PriorArrivals = previous.ArrivalsAt(pose),
                Waypoint = previous.Waypoint + 1, Avoid = null };
        }
        else if (avoidObstacles && previous.Avoid != null && CanRejoin(pose, previous, out var heading))
        {
            // Already on the outgoing leg after a detour. The missed corner
            // earns no arrival. Keep the trail and the original destination.
            next = previous with { Waypoint = previous.Waypoint + 1, Tenths = 3, Sidestep = false,
                Rejoined = true, Avoid = new(pose.X, pose.Y, previous.Avoid) };
            check = RouteStepCheck.Eligible;
            return heading;
        }
        return Steer(pose, previous, out next, out check, avoidObstacles);
    }

    private static StepHeading? ApproachConsole(SkeldStepSample pose, Course previous, out Course? next,
        out RouteStepCheck check)
    {
        next = null;
        check = RouteStepCheck.InvalidSample;
        if (previous.CanAdvanceInRoom(pose))
        {
            var point = Points[Index[previous.Plan.Waypoints[previous.Waypoint]]];
            check = RouteStepCheck.NoClearStep;
            if (ClearStride(pose, previous, point.X - pose.X, point.Y - pose.Y)
                is not (var direct, var distance, false)) return null;
            next = previous with { RoomSteps = previous.RoomSteps + 1, Tenths = distance,
                Sidestep = false, Rejoined = false };
            check = RouteStepCheck.Eligible;
            return direct;
        }
        if (pose.ConsoleTarget is not { } target || target.Task != previous.Plan.Task
            || previous.ConsoleGoal is { } bound && !bound.Matches(target) || target.InRange(pose)) return null;
        // The map leg ends once a target is visible. Never count another map
        // waypoint or take an escape step while approaching an interaction.
        var approach = previous with { ConsoleGoal = previous.ConsoleGoal ?? target,
            PriorArrivals = previous.ArrivalsAt(pose), Sidestep = false, Rejoined = false, Avoid = null };
        double dy = target.Y - pose.Y;
        if (target.BelowOnly) dy -= Math.Min(0.2, target.Radius * 0.6);
        check = RouteStepCheck.NoClearStep;
        if (previous.FinalStep) return null;
        if (pose.FinalStepMask != 0)
        {
            foreach (var axis in new[] { StepHeading.Left, StepHeading.Right, StepHeading.Down, StepHeading.Up })
            {
                if ((pose.FinalStepMask & (byte)axis) == 0) continue;
                var (x, y) = axis.Unit();
                var end = pose with { X = pose.X + x * 0.1f, Y = pose.Y + y * 0.1f };
                if (end.X is <= -22.98f or >= 18.98f || end.Y is <= -18.98f or >= 6.98f
                    || !target.InRange(end) || target.Gap(end) + 0.045 > target.Radius
                    || target.BelowOnly && end.Y + 0.045f >= target.Y) continue;
                next = approach with { Tenths = 1, FinalStep = true };
                check = RouteStepCheck.Eligible;
                return axis;
            }
        }
        if (ClearStride(pose, approach, target.X - pose.X, dy) is not (var heading, var tenths, false)) return null;
        next = approach with { Tenths = tenths };
        check = RouteStepCheck.Eligible;
        return heading;
    }

    private static bool CanRejoin(SkeldStepSample pose, Course course, out StepHeading heading)
    {
        heading = default;
        if (course.Waypoint + 1 >= course.Plan.Waypoints.Length) return false;
        var corner = Points[Index[course.Plan.Waypoints[course.Waypoint]]];
        var target = Points[Index[course.Plan.Waypoints[course.Waypoint + 1]]];
        double dx = target.X - corner.X, dy = target.Y - corner.Y;
        double span = Length(dx, dy);
        if (span < 0.75) return false;
        double u = pose.X - corner.X, v = pose.Y - corner.Y;
        double along = (u * dx + v * dy) / span;
        double across = Math.Abs(u * dy - v * dx) / span;
        bool onLeg = along > WaypointTolerance && along <= 0.65 && across <= WaypointTolerance;
        // V11 can reach the turn beside a blocked map point. Allow one
        // parallel stride along an axis-aligned exit only if no direct
        // step toward the point remains. Keep the trail and arrival count.
        bool besideTurn = !onLeg && pose.LongRoute && (dx == 0 || dy == 0)
            && Math.Abs(along) <= 0.09 && across > WaypointTolerance && across <= 0.35
            && ClearStride(pose, course, -u, -v) is not (_, _, false);
        if ((!onLeg && !besideTurn) || span - along < 0.50) return false;
        if (ClearStride(pose, course, target.X - pose.X, target.Y - pose.Y) is not
            (var forward, 3, false)) return false;
        var (x, y) = forward.Unit();
        if (x * dx + y * dy <= 0) return false;
        heading = forward;
        return true;
    }

    private static StepHeading? Steer(SkeldStepSample pose, Course course, out Course? next,
        out RouteStepCheck check, bool avoidObstacles = false)
    {
        next = null;
        check = RouteStepCheck.NoClearStep;
        for (int i = course.Waypoint; i < course.Plan.Waypoints.Length; ++i)
        {
            string name = course.Plan.Waypoints[i];
            var point = Points[Index[name]];
            double dx = point.X - pose.X, dy = point.Y - pose.Y;
            if (Length(dx, dy) <= WaypointTolerance) continue;
            if (avoidObstacles && pose.Stopped || pose.GroupSize > 0 && pose.Strides)
            {
                var choice = ClearStride(pose, course, dx, dy);
                if (choice == null) return null;
                var (heading, tenths, sidestep) = choice.Value;
                next = course with
                {
                    Waypoint = i, Tenths = tenths, Sidestep = sidestep, Rejoined = false,
                    Detours = course.Detours + (sidestep ? 1 : 0),
                    Avoid = sidestep || course.Avoid != null ? new(pose.X, pose.Y, course.Avoid) : null
                };
                check = RouteStepCheck.Eligible;
                return heading;
            }
            var horizontal = dx < 0 ? StepHeading.Left : StepHeading.Right;
            var vertical = dy < 0 ? StepHeading.Down : StepHeading.Up;
            bool x = Math.Abs(dx) >= 0.10 && (pose.ClearMask & (byte)horizontal) != 0;
            bool y = Math.Abs(dy) >= 0.10 && (pose.ClearMask & (byte)vertical) != 0;
            if (x || y)
            {
                check = RouteStepCheck.Eligible;
                double gap = x && (!y || Math.Abs(dx) >= Math.Abs(dy)) ? Math.Abs(dx) : Math.Abs(dy);
                int tenths = pose.Strides ? Math.Min(3, (int)Math.Floor(gap * 10)) : 1;
                next = course with { Waypoint = i, Tenths = tenths };
            }
            // One group command only. Leave a blocked spawn along the clear
            // axis with the smallest added distance to the assigned route.
            if (!x && !y && pose.GroupSize is >= 1 and <= 14 && !pose.Stopped
                && pose.InitialTasks != null && pose.SettledSteps == null
                && ClearStride(pose, course, dx, dy, singleStep: true) is { } escape)
            {
                check = RouteStepCheck.GroupDetour;
                return escape.Item1;
            }
            if (x && (!y || Math.Abs(dx) >= Math.Abs(dy))) return horizontal;
            return y ? vertical : null;
        }
        return null;
    }

    // Keep the normal largest-axis choice when clear. If both approaches
    // fail, try the least costly cleared escape and replan at its stop.
    // The first escape can back out of a corner. Never cross a stop made
    // since that blockage, even on a shorter return stride.
    private static (StepHeading, int, bool)? ClearStride(SkeldStepSample pose, Course course, double dx, double dy, bool singleStep = false)
    {
        (StepHeading, int, bool)? best = null;
        double bestCost = double.PositiveInfinity;
        foreach (var heading in new[] { StepHeading.Left, StepHeading.Right, StepHeading.Down, StepHeading.Up })
        {
            if ((pose.ClearMask & (byte)heading) == 0) continue;
            var (x, y) = heading.Unit();
            double gap = dx * x + dy * y;
            bool escape = gap < 0.10;
            if (escape && course.Detours >= 8) continue;
            int tenths = singleStep ? 1 : escape ? 3 : Math.Min(3, (int)Math.Floor(gap * 10));
            double length = tenths / 10.0;
            if (pose.X + x * length is <= -22.98 or >= 18.98 ||
                pose.Y + y * length is <= -18.98 or >= 6.98) continue;
            if (pose.GroupSize > 0 && pose.Strides &&
                (pose.X + x * length is <= -5.48 or >= 5.48 || pose.Y + y * length is <= -3.48 or >= 5.98)) continue;
            if (Revisits(heading, length)) continue;
            // Prefer any direct stride. Break ties in fixed compass order.
            double cost = escape ? Length(dx - length * x, dy - length * y) : -gap;
            if (cost >= bestCost) continue;
            bestCost = cost;
            best = (heading, tenths, escape);
        }
        return best;

        bool Revisits(StepHeading heading, double length)
        {
            var (x, y) = heading.Unit();
            for (var at = course.Avoid; at != null; at = at.Previous)
            {
                double u = at.X - pose.X, v = at.Y - pose.Y;
                double projected = Math.Clamp(u * x + v * y, 0, length);
                if (Length(u - projected * x, v - projected * y) < 0.075) return true;
                if (ReferenceEquals(at, course.Avoid) && u * x + v * y > 0.05 && Math.Abs(u * y - v * x) < 0.02)
                    return true;
            }
            return false;
        }
    }

    private static Preview? Plan(SkeldStepSample pose, IReadOnlyList<OfflineOwnTaskAssignmentEntry> tasks,
        IReadOnlyList<OfflineOwnTaskEntry> progress, out RouteStepCheck check, bool avoidObstacles = false)
    {
        check = RouteStepCheck.TaskListMismatch;
        if (tasks.Count == 0 || tasks.Count != progress.Count) return null;
        if (pose.InitialTasks is { } initial && (!initial.Matches(tasks) || progress.Any(t => t.Complete))) return null;
        var candidates = new List<(uint Task, int Goal)>();
        bool unfinished = false;
        for (int i = 0; i < tasks.Count; ++i)
        {
            if (tasks[i].TaskId != i || progress[i].TaskId != i) return null;
            if (progress[i].Complete) continue;
            unfinished = true;
            // For room-entry trials require a surveyed destination outside the spawn room.
            if (pose.InitialTasks?.SurveyedRooms is uint rooms
                && ((rooms & (1u << i)) == 0 || pose.InStartRoom((uint)i))) continue;
            if (Gateway(tasks[i].CatalogueType, pose.InitialTasks?.ConfirmedRoom(i) == true) is string room)
                candidates.Add(((uint)i, Index[room]));
        }
        if (candidates.Count == 0)
        {
            check = unfinished ? RouteStepCheck.NoFixedDestination : RouteStepCheck.AllComplete;
            return null;
        }

        // Project only onto the spawn area. No straight-line shortcut to a distant room.
        int start = -1;
        double gap = double.PositiveInfinity;
        for (int i = 0; i < Points.Length; ++i)
        {
            var p = Points[i];
            if (!p.Name.StartsWith("cafeteria_", StringComparison.Ordinal) && p.Name != "cafe_inner_gap") continue;
            double d = Length(p.X - pose.X, p.Y - pose.Y);
            if (d < gap) (start, gap) = (i, d);
        }
        check = RouteStepCheck.SpawnOffGraph;
        if (start < 0) return null;
        if (gap > 2.5)
        {
            // A full spawn circle can leave a settled guest in the west gap
            // between Cafeteria waypoints. Permit one approach step only.
            if (pose.GroupSize is < 1 or > 14 || pose.InitialTasks == null || pose.Stopped ||
                pose.SettledSteps is > 0 || gap > 2.75 || pose.X is < -2.85f or > -2.1f ||
                pose.Y is < -0.3f or > 1.5f) return null;
            var point = Points[start];
            double dx = point.X - pose.X, dy = point.Y - pose.Y;
            var horizontal = dx < 0 ? StepHeading.Left : StepHeading.Right;
            var vertical = dy < 0 ? StepHeading.Down : StepHeading.Up;
            // Do not use a sidestep to move farther outside the graph.
            if (!(Math.Abs(dx) >= 0.10 && (pose.ClearMask & (byte)horizontal) != 0 ||
                  Math.Abs(dy) >= 0.10 && (pose.ClearMask & (byte)vertical) != 0)) return null;
        }

        var (distance, parent) = Search(start, gap, pose.FollowCourse && !avoidObstacles);
        // MinBy keeps the earlier task instance when two routes tie.
        var best = candidates.MinBy(t => distance[t.Goal]);
        check = RouteStepCheck.NoRoomPlan;
        if (!double.IsFinite(distance[best.Goal])) return null;
        var path = new List<string>();
        for (int node = best.Goal; node >= 0; node = parent[node]) path.Add(Points[node].Name);
        path.Reverse();
        check = RouteStepCheck.Eligible;
        return new(best.Task, path.ToArray(), distance[best.Goal]);
    }

    private static (double[], int[]) Search(int start, double gap, bool avoidNorthGap)
    {
        var distance = Enumerable.Repeat(double.PositiveInfinity, Points.Length).ToArray();
        var parent = Enumerable.Repeat(-1, Points.Length).ToArray();
        var open = new PriorityQueue<int, (double Cost, int Node)>();
        distance[start] = gap;
        open.Enqueue(start, (gap, start));
        while (open.TryDequeue(out int here, out var key))
        {
            if (key.Cost > distance[here]) continue;
            foreach (var (next, weight) in Links[here])
            {
                // Trials 112 and 113 lost the intended line on this crossing.
                // V7 can try the shorter passage with the additional ship sweep
                // and bounded detours. The earlier observers keep the north route.
                if (avoidNorthGap &&
                    (Points[here].Name, Points[next].Name) is
                        ("cafeteria_spawn_north_floor", "cafe_inner_gap") or
                        ("cafe_inner_gap", "cafeteria_spawn_north_floor")) continue;
                double cost = key.Cost + weight;
                if (cost >= distance[next]) continue;
                distance[next] = cost;
                parent[next] = here;
                open.Enqueue(next, (cost, next));
            }
        }
        return (distance, parent);
    }

    // The same graph can serve a single independent participant. Return only
    // destinations supported by both that guest's assignment and the helper.
    internal sealed record VisibleMarker(float x, float y, float radius, bool below);
    internal sealed record RoomRoute(int task_id, int map_index, string room, double[][] points,
        VisibleMarker? marker);
    internal static RoomRoute[] ForGuest(PrivateHost.Pose pose, OfflineOwnTaskAssignmentObservation? assignment)
    {
        var board = pose.Tasks;
        if (assignment == null || board.Count is < 1 or > 30 || board.Count != assignment.Entries.Count)
            return [];
        var candidates = new List<(int Task, int Goal)>();
        for (int i = 0; i < board.Count; ++i)
        {
            var entry = assignment.Entries[i];
            byte native = board.Entry(i);
            if (entry.TaskId != i || entry.MapTaskIndex != (native & 63) || entry.CatalogueType == null)
                return [];
            if ((native & 128) == 0 && Gateway(entry.CatalogueType, (native & 64) != 0) is string gateway)
                candidates.Add((i, Index[gateway]));
        }
        if (candidates.Count == 0) return [];
        double Gap(int i) => Length(Points[i].X - pose.X, Points[i].Y - pose.Y);
        int start = Enumerable.Range(0, Points.Length).MinBy(Gap);
        var (distance, parent) = Search(start, Gap(start), true);
        var routes = new List<RoomRoute>();
        foreach (var (task, goal) in candidates.OrderBy(c => distance[c.Goal]))
        {
            var m = pose.Marker;
            if (m.Matches(task, pose.X, pose.Y))
            {
                routes.Insert(0, new(task, assignment.Entries[task].MapTaskIndex, Points[goal].Name,
                    [[m.X, m.Y]], new(m.X, m.Y, m.Radius, m.Below == 1)));
                continue;
            }
            if (Gap(start) > 2.5) continue;
            if (!double.IsFinite(distance[goal])) continue;
            var path = new List<double[]>();
            for (int node = goal; node >= 0; node = parent[node])
                path.Add([Points[node].X, Points[node].Y]);
            path.Reverse();
            routes.Add(new(task, assignment.Entries[task].MapTaskIndex, Points[goal].Name, path.ToArray(), null));
        }
        return routes.ToArray();
    }

    private static double Length(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);

    private static List<(int, double)>[] BuildLinks()
    {
        var links = Points.Select(_ => new List<(int, double)>()).ToArray();
        foreach (var edge in Edges)
        {
            int a = Index[edge.From], b = Index[edge.To];
            double weight = Length(Points[a].X - Points[b].X, Points[a].Y - Points[b].Y);
            links[a].Add((b, weight));
            links[b].Add((a, weight));
        }
        return links;
    }

    // Reproduce with lan_admission_probe_tests/check_skeld_layout.py --print.
    private static readonly (string Name, double X, double Y)[] Points =
    {
        ("cafeteria_center", 0.0, 5.3),
        ("cafeteria_west_door", -5.0, 1.2),
        ("cafeteria_south_door", -0.9, -3.1),
        ("cafeteria_east_door", 4.6, 1.2),
        ("west_top_hall", -9.2, 1.25),
        ("medbay_door", -8.8, -2.2),
        ("upper_engine_door", -15.45, -0.9),
        ("west_mid_hall", -17.0, -5.5),
        ("reactor_door", -19.8, -5.5),
        ("security_door", -14.5, -5.5),
        ("west_lower_hall", -16.5, -9.5),
        ("lower_engine_east", -12.1, -11.4),
        ("electrical_door", -9.1, -12.6),
        ("storage_north_hall", -0.3, -9.8),
        ("storage_center", -0.3, -15.5),
        ("storage_south_hall", -0.3, -16.0),
        ("admin_door", 2.6, -7.1),
        ("comms_north_hall", 5.2, -12.2),
        ("comms_door", 5.2, -14.4),
        ("shields_west_hall", 7.7, -12.5),
        ("shields_door", 9.3, -12.3),
        ("shields_north_hall", 9.3, -10.3),
        ("east_lower_hall", 11.8, -6.5),
        ("o2_door", 9.6, -3.4),
        ("navigation_west_hall", 13.5, -4.36),
        ("navigation_door", 16.7, -4.36),
        ("weapons_south_door", 8.45, 1.1),
        ("weapons_center", 7.4, 1.2),
        ("cafeteria_southeast_floor", 1.3, 0.5),
        ("cafeteria_south_floor", 0.0, -0.5),
        ("cafeteria_spawn_north_floor", -0.3, 2.5),
        ("east_mid_turn", 12.0, -3.4),
        ("east_lower_turn", 9.5, -6.1),
        ("storage_east_hall", 0.8, -12.2),
        ("storage_east_bottom", 0.8, -15.5),
        ("storage_west_door", -5.5, -14.4),
        ("electrical_south_hall", -9.1, -14.4),
        ("electrical_entry_floor", -9.1, -11.0),
        ("electrical_east_floor", -6.8, -11.0),
        ("electrical_upper_floor", -6.8, -8.8),
        ("shields_south_floor", 9.3, -14.15),
        ("shields_console_floor", 7.8, -14.15),
        ("cafeteria_northeast_floor", 1.7, 5.3),
        ("cafeteria_east_floor", 4.6, 3.1),
        ("medbay_floor", -9.0, -4.0),
        ("medbay_sample_floor", -6.81, -4.26),
        ("upper_engine_entry", -15.45, 1.25),
        ("upper_engine_floor", -17.0, -1.3),
        ("cafe_inner_gap", 1.3, 2.5),
        ("admin_junction", -0.8, -7.1),
        ("electrical_floor", -7.5, -8.8),
        ("electrical_data_floor", -9.74, -7.84),
        ("weapons_west_aisle", 8.31, 2.35),
        ("weapons_north_turn", 8.61, 2.77),
        ("weapons_data_floor", 8.75, 3.35),
        ("navigation_junction", 11.94, -4.36),
    };
    private static readonly (string From, string To)[] Edges =
    {
        ("cafeteria_center", "cafeteria_west_door"),
        ("cafeteria_west_door", "west_top_hall"),
        ("west_top_hall", "medbay_door"),
        ("west_mid_hall", "reactor_door"),
        ("west_mid_hall", "security_door"),
        ("west_mid_hall", "west_lower_hall"),
        ("west_lower_hall", "lower_engine_east"),
        ("lower_engine_east", "electrical_door"),
        ("storage_center", "storage_south_hall"),
        ("comms_north_hall", "comms_door"),
        ("cafeteria_east_door", "weapons_center"),
        ("weapons_center", "weapons_south_door"),
        ("weapons_south_door", "o2_door"),
        ("navigation_west_hall", "navigation_door"),
        ("shields_north_hall", "shields_door"),
        ("shields_door", "shields_west_hall"),
        ("shields_west_hall", "comms_north_hall"),
        ("cafeteria_east_door", "cafeteria_southeast_floor"),
        ("cafeteria_southeast_floor", "cafeteria_south_floor"),
        ("cafeteria_south_floor", "cafeteria_south_door"),
        ("cafeteria_center", "cafeteria_spawn_north_floor"),
        ("o2_door", "east_mid_turn"),
        ("east_lower_hall", "east_lower_turn"),
        ("east_lower_turn", "shields_north_hall"),
        ("comms_north_hall", "storage_east_hall"),
        ("storage_north_hall", "storage_east_hall"),
        ("storage_east_hall", "storage_east_bottom"),
        ("storage_east_bottom", "storage_center"),
        ("storage_center", "storage_west_door"),
        ("storage_west_door", "electrical_south_hall"),
        ("electrical_south_hall", "electrical_door"),
        ("electrical_door", "electrical_entry_floor"),
        ("electrical_entry_floor", "electrical_east_floor"),
        ("electrical_east_floor", "electrical_upper_floor"),
        ("cafeteria_center", "cafeteria_northeast_floor"),
        ("cafeteria_northeast_floor", "cafeteria_east_floor"),
        ("cafeteria_east_floor", "cafeteria_east_door"),
        ("shields_door", "shields_south_floor"),
        ("shields_south_floor", "shields_console_floor"),
        ("medbay_door", "medbay_floor"),
        ("medbay_floor", "medbay_sample_floor"),
        ("west_top_hall", "upper_engine_entry"),
        ("upper_engine_entry", "upper_engine_door"),
        ("upper_engine_door", "upper_engine_floor"),
        ("upper_engine_floor", "west_mid_hall"),
        ("cafeteria_spawn_north_floor", "cafe_inner_gap"),
        ("cafe_inner_gap", "cafeteria_southeast_floor"),
        ("cafeteria_south_door", "admin_junction"),
        ("admin_junction", "admin_door"),
        ("admin_junction", "storage_north_hall"),
        ("electrical_upper_floor", "electrical_floor"),
        ("electrical_floor", "electrical_data_floor"),
        ("weapons_south_door", "weapons_west_aisle"),
        ("weapons_west_aisle", "weapons_north_turn"),
        ("weapons_north_turn", "weapons_data_floor"),
        ("east_mid_turn", "navigation_junction"),
        ("navigation_junction", "east_lower_hall"),
        ("navigation_junction", "navigation_west_hall"),
    };

    private static readonly Dictionary<string, int> Index = Points.Select((p, i) => (p.Name, i))
        .ToDictionary(pair => pair.Name, pair => pair.i, StringComparer.Ordinal);
    private static readonly List<(int, double)>[] Links = BuildLinks();
}
