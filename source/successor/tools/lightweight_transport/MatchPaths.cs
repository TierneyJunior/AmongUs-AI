using EHR.PrivateHost;

namespace EHR.LightweightTransport;

internal static partial class LocalSkeldRoute
{
    internal readonly record struct Place(float X, float Y, float Radius = .4f, bool Below = false, float OpenTurn = 0)
    {
        internal float Gap(float x, float y) => MathF.Sqrt((x - X) * (x - X) + (y - Y) * (y - Y));
        internal bool Near(float x, float y) => (!Below || y < Y - .01f) && Gap(x, y) <= Radius;
        internal static Place At(Station s) => new(s.X, s.Y, s.Range, s.FromBelow);
    }

    // Public room numbers match SystemTypes on this map. Only known areas may
    // be requested by the planner. Never take untrusted coordinates from IPC.
    internal static Place? Area(int area)
    {
        // EHR 8.0.3 DisableDevice.DevicePos. Room doors can be outside
        // the shop's 1.8 unit radius. These are public, fixed map locations.
        if (area == 24) return new(3.48f, -8.62f, 1.16f);
        if (area == 25) return new(-13.06f, -2.45f, 1.16f);
        string name = area switch
        {
            1 => "storage_center", 2 => "cafeteria_south_floor", 3 => "reactor_door",
            4 => "upper_engine_door", 5 => "navigation_door", 6 => "admin_door",
            7 => "electrical_upper_floor", 8 => "o2_door", 9 => "shields_console_floor",
            10 => "medbay_floor", 11 => "security_door", 12 => "weapons_center",
            13 => "lower_engine_east", 14 => "comms_door", 15 => "cafeteria_spawn_north_floor",
            16 => "west_mid_hall", 17 => "storage_north_hall", 18 => "navigation_junction",
            19 => "east_lower_turn", 20 => "west_top_hall", 21 => "cafeteria_west_door",
            22 => "cafeteria_east_door", 23 => "electrical_entry_floor", _ => ""
        };
        if (!Index.TryGetValue(name, out int i)) return null;
        return new((float)Points[i].X, (float)Points[i].Y, .72f);
    }

    internal static List<Place> Path(float x, float y, Place target, string chart, bool ghost,
        HashSet<int> blocked, RoomLimit? avoid = null, Encounter[]? visible = null, bool? horizontalFirst = null,
        bool spreadOut = false)
    {
        if (ghost || target.Gap(x, y) <= .6) return [target];
        if (chart.Length > 0)
        {
            var cells = Convert.FromBase64String(chart);
            if (avoid != null && !avoid.Within(x, y) && cells.Length == FloorGrid.Cells / 8)
            {
                // Private to this route. Never change another guest's floor.
                int first = FloorGrid.Cell(avoid.Left, avoid.Bottom), last = FloorGrid.Cell(avoid.Right, avoid.Top);
                for (int row = first / FloorGrid.Width; row <= last / FloorGrid.Width; ++row)
                    for (int column = first % FloorGrid.Width; column <= last % FloorGrid.Width; ++column)
                    {
                        int at = row * FloorGrid.Width + column;
                        cells[at / 8] &= (byte)~(1 << (at % 8));
                    }
            }
            var plan = FloorPath(x, y, target, cells, blocked, visible, horizontalFirst, spreadOut);
            if (plan.Count > 0) return plan;
        }
        if (target.Gap(x, y) < 2.5) return [target];
        // The graph is available immediately during the time-sliced wall survey.
        int start = Enumerable.Range(0, Points.Length).MinBy(i => Length(x - Points[i].X, y - Points[i].Y));
        int end = Enumerable.Range(0, Points.Length).MinBy(i => Length(target.X - Points[i].X, target.Y - Points[i].Y));
        var (_, parent) = Search(start, 0, blocked.Count != 0);
        var route = new List<Place> { target };
        for (int i = end; i >= 0; i = parent[i])
        {
            route.Add(new((float)Points[i].X, (float)Points[i].Y, .38f));
            if (i == start) break;
        }
        route.Reverse();
        return route;
    }

    // Bounded A* on static free space. No diagonal corner cutting. Give the
    // collider a small margin around turns and prefer straight segments.
    private static List<Place> FloorPath(float x, float y, Place goal, byte[] bits, HashSet<int> blocked,
        Encounter[]? visible, bool? horizontalFirst, bool spreadOut)
    {
        // Give someone in view a little room when two aisles are equally
        // convenient. A person is never a wall. This one search remembers
        // neither identities nor movement and cannot grant a clear step.
        HashSet<int>? occupied = null;
        if (visible != null)
        {
            foreach (var q in visible)
            {
                if (!q.Visible || !float.IsFinite(q.X) || !float.IsFinite(q.Y) ||
                    !(q.Distance is > .4f and < 6f) || goal.Near(q.X, q.Y)) continue;
                int cell = FloorGrid.Cell(q.X, q.Y);
                occupied ??= [];
                occupied.Add(cell);
                occupied.Add(cell + FloorGrid.Width);
                occupied.Add(cell - FloorGrid.Width);
                if (cell % FloorGrid.Width != 0) occupied.Add(cell - 1);
                if ((cell + 1) % FloorGrid.Width != 0) occupied.Add(cell + 1);
            }
        }
        bool Open(int i) => FloorGrid.Open(bits, i) && !blocked.Contains(i);
        int origin = FloorGrid.Cell(x, y), chosen = -1;
        var cost = new float[FloorGrid.Cells];
        int[] prev = new int[FloorGrid.Cells];
        Array.Fill(cost, float.PositiveInfinity);
        Array.Fill(prev, -1);
        cost[origin] = 0;
        var open = new PriorityQueue<int, float>();
        open.Enqueue(origin, 0);
        // The search moves one axis at a time. Distance along those two
        // axes steers it toward the stop without fanning out down side
        // aisles. Give the straight line a small say to break long ties.
        float Estimate(float px, float py, float gap) =>
            .998f * (Math.Abs(goal.X - px) + Math.Abs(goal.Y - py)) + .002f * gap;
        float best = float.PositiveInfinity;
        int nearest = -1;
        const int width = FloorGrid.Width;
        int[] steps = [-1, 1, -width, width];
        // An area admits a range of stops. When someone in sight is
        // already at our first choice, try another part of the same room.
        // Keep the first path if a detour would introduce extra small steps.
        bool Taken(float endX, float endY)
        {
            if (!spreadOut || visible == null) return false;
            foreach (var q in visible)
            {
                if (!q.Visible || !(q.Distance is > 0 and < 6) || !goal.Near(q.X, q.Y)) continue;
                float dx = q.X - endX, dy = q.Y - endY;
                if (dx * dx + dy * dy < .45f * .45f) return true;
            }
            return false;
        }
        (int turns, int shortLegs) Shape(int cell)
        {
            int turns = 0, shortLegs = 0, length = 0, lastStep = 0;
            for (; prev[cell] >= 0; cell = prev[cell])
            {
                int step = cell - prev[cell];
                if (length > 0 && step != lastStep)
                {
                    ++turns;
                    if (length <= 2) ++shortLegs;
                    length = 0;
                }
                lastStep = step;
                ++length;
            }
            return (turns, shortLegs + (length <= 2 ? 1 : 0));
        }
        int firstStop = -1;
        (int turns, int shortLegs) firstShape = default;
        float limit = 0;
        int cap = FloorGrid.Cells * 2;
        while (open.TryDequeue(out int at, out float priority) && --cap > 0)
        {
            float px = FloorGrid.X(at), py = FloorGrid.Y(at);
            float gap = goal.Gap(px, py);
            if (priority > cost[at] + Estimate(px, py, gap) + .001f) continue;
            if (firstStop >= 0 && priority > limit) break;
            if (goal.Near(px, py) && gap <= Math.Max(.13f, goal.Radius - .08f))
            {
                if (!Taken(px, py))
                {
                    if (firstStop < 0) { chosen = at; break; }
                    var shape = Shape(at);
                    if (cost[at] <= cost[firstStop] + .45f && shape.turns <= firstShape.turns &&
                        shape.shortLegs <= firstShape.shortLegs)
                    { chosen = at; break; }
                }
                if (firstStop < 0)
                {
                    firstStop = at;
                    firstShape = Shape(at);
                    limit = priority + .65f;
                    // Spend at most another 72 node visits on spacing.
                    cap = Math.Min(cap, 73);
                }
                continue;
            }
            if (gap < best && (!goal.Below || py < goal.Y)) { nearest = at; best = gap; }
            foreach (int step in steps)
            {
                int next = step + at;
                if (!Open(next) || step == 1 && next % width == 0 || step == -1 && at % width == 0) continue;
                bool turn = prev[at] >= 0 && at - prev[at] != step;
                float weight = FloorGrid.Unit + (turn ? .035f : 0);
                // Even three occupied cells cost less than one extra turn.
                if (occupied?.Contains(next) == true) weight += .011f;
                if (!Open(next - 1) || !Open(next + 1) || !Open(next - width) || !Open(next + width)) weight += .14f;
                if (horizontalFirst is bool horizontal)
                {
                    // A tiny, stable tie-break lets two guests take different
                    // sides of a room. Prefer a clean start over a quick jog
                    // across the aisle. Neither can override a blocked cell.
                    if (at == origin && (Math.Abs(step) == 1) != horizontal) weight += .002f;
                    if (turn && cost[at] <= .51f) weight += .008f;
                }
                if (cost[at] + weight >= cost[next]) continue;
                cost[next] = cost[at] + weight;
                prev[next] = at;
                float nx = FloorGrid.X(next), ny = FloorGrid.Y(next);
                open.Enqueue(next, cost[next] + Estimate(nx, ny, goal.Gap(nx, ny)));
            }
        }
        if (chosen < 0) chosen = firstStop;
        if (chosen < 0 && best < goal.Radius + .45f) chosen = nearest;
        if (chosen < 0) return [];
        // A* stays cardinal. Mark room for a two-key turn only where the
        // entire inside square and one ring of margin are on our free floor.
        // Neither an occupied cell nor the live collision sweep is bypassed.
        float OpenTurn(int corner, int incoming, int outgoing)
        {
            if (outgoing == 0 || Math.Abs(incoming) == Math.Abs(outgoing)) return 0;
            int col = corner % width;
            bool Clear(int back, int along)
            {
                int cell = corner - incoming * back + outgoing * along;
                return Math.Abs(cell % width - col) <= 8 && Open(cell) &&
                    occupied?.Contains(cell) != true;
            }
            for (int k = -1; k <= 8; k++)
            {
                for (int j = -1; j <= k; j++)
                    if (!Clear(k, j) || !Clear(j, k)) return Math.Max(0, k - 2) * FloorGrid.Unit;
            }
            return 7 * FloorGrid.Unit;
        }

        var corners = new List<Place> { goal };
        int last = 0;
        for (int j = chosen; j != origin && j >= 0; j = prev[j])
        {
            int direction = j - prev[j];
            if (direction != last)
                corners.Add(new(FloorGrid.X(j), FloorGrid.Y(j), .14f,
                    OpenTurn: OpenTurn(j, direction, last)));
            last = direction;
        }
        corners.Reverse();
        return corners;
    }
}
