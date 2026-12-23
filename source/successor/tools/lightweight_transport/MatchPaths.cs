using EHR.PrivateHost;

namespace EHR.LightweightTransport;

internal static partial class LocalSkeldRoute
{
    internal readonly record struct Place(float X, float Y, float Radius = .4f, bool Below = false)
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
        HashSet<int> blocked, RoomLimit? avoid = null)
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
            var plan = FloorPath(x, y, target, cells, blocked);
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
    private static List<Place> FloorPath(float x, float y, Place goal, byte[] bits, HashSet<int> blocked)
    {
        bool Open(int i) => FloorGrid.Open(bits, i) && !blocked.Contains(i);
        int origin = FloorGrid.Cell(x, y), chosen = -1;
        var cost = new float[FloorGrid.Cells];
        int[] prev = new int[FloorGrid.Cells];
        Array.Fill(cost, float.PositiveInfinity);
        Array.Fill(prev, -1);
        cost[origin] = 0;
        var open = new PriorityQueue<int, float>();
        open.Enqueue(origin, 0);
        float best = float.PositiveInfinity;
        int nearest = -1;
        const int width = FloorGrid.Width;
        int[] steps = [-1, 1, -width, width];
        int cap = FloorGrid.Cells * 2;
        while (open.TryDequeue(out int at, out float priority) && --cap > 0)
        {
            float px = FloorGrid.X(at), py = FloorGrid.Y(at);
            float gap = goal.Gap(px, py);
            if (priority > cost[at] + gap + .001f) continue;
            if (goal.Near(px, py) && gap <= Math.Max(.13f, goal.Radius - .08f))
            { chosen = at; break; }
            if (gap < best && (!goal.Below || py < goal.Y)) { nearest = at; best = gap; }
            foreach (int step in steps)
            {
                int next = step + at;
                if (!Open(next) || step == 1 && next % width == 0 || step == -1 && at % width == 0) continue;
                bool turn = prev[at] >= 0 && at - prev[at] != step;
                float weight = FloorGrid.Unit + (turn ? .035f : 0);
                if (!Open(next - 1) || !Open(next + 1) || !Open(next - width) || !Open(next + width)) weight += .14f;
                if (cost[at] + weight >= cost[next]) continue;
                cost[next] = cost[at] + weight;
                prev[next] = at;
                open.Enqueue(next, cost[next] + goal.Gap(FloorGrid.X(next), FloorGrid.Y(next)));
            }
        }
        if (chosen < 0 && best < goal.Radius + .45f) chosen = nearest;
        if (chosen < 0) return [];
        var corners = new List<Place> { goal };
        int last = 0;
        for (int j = chosen; j != origin && j >= 0; j = prev[j])
        {
            int direction = j - prev[j];
            if (direction != last)
                corners.Add(new(FloorGrid.X(j), FloorGrid.Y(j), .14f));
            last = direction;
        }
        corners.Reverse();
        return corners;
    }
}
