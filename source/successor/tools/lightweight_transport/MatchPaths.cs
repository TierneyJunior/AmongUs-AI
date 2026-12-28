using EHR.PrivateHost;

namespace EHR.LightweightTransport;

internal static partial class LocalSkeldRoute
{
    internal readonly record struct Place(float X, float Y, float Radius = .4f, bool Below = false, float OpenTurn = 0,
        TransferStop? Transfer = null)
    {
        internal float Gap(float x, float y) => MathF.Sqrt((x - X) * (x - X) + (y - Y) * (y - Y));
        internal bool Near(float x, float y) => (!Below || y < Y - .01f) && Gap(x, y) <= Radius;
        internal static Place At(Station s) => new(s.X, s.Y, s.Range, s.FromBelow);
    }

    // Shared geometry only. A Fungle survey has about 43,000 cells.
    // Hold one immutable copy instead of allocating two large buffers
    // per search. Personal restrictions and endpoint choices stay local.
    private sealed record CableChart(DeckGrid Grid, byte[] Floor, int[] Labels);
    private static CableChart? cableChart;

    private static int[] CableRegions(DeckGrid grid, byte[] bits, bool share)
    {
        var last = System.Threading.Volatile.Read(ref cableChart);
        if (share && last?.Grid == grid && bits.AsSpan().SequenceEqual(last.Floor)) return last.Labels;
        var regions = grid.Regions(bits, labels: true);
        if (share) System.Threading.Volatile.Write(ref cableChart, new(grid, (byte[])bits.Clone(), regions));
        return regions;
    }

    internal static float BoardingRadius(TransferStop stop) =>
        Math.Max(.11f, stop.Kind == TransferKind.Lift && !stop.Call
            ? Math.Min(.22f, stop.Reach - .06f) : stop.Reach - .06f);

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
        bool spreadOut = false, DeckGrid? layout = null, TransferStop[]? transfers = null,
        bool strict = false, SlopedAisle[]? slopes = null)
    {
        var grid = layout ?? DeckGrid.Original;
        if (!grid.Valid || !DeckGrid.InWorld(x, y) || !DeckGrid.InWorld(target.X, target.Y)) return [];
        if (ghost || !strict && target.Gap(x, y) <= .6) return [target];
        if (chart.Length > 0)
        {
            var cells = Convert.FromBase64String(chart);
            if (avoid != null && !avoid.Within(x, y) && cells.Length == grid.Cells / 8)
            {
                // Private to this route. Never change another guest's floor.
                int first = grid.Cell(avoid.Left, avoid.Bottom), last = grid.Cell(avoid.Right, avoid.Top);
                for (int row = first / grid.Width; row <= last / grid.Width; ++row)
                    for (int column = first % grid.Width; column <= last % grid.Width; ++column)
                    {
                        int at = row * grid.Width + column;
                        cells[at / 8] &= (byte)~(1 << (at % 8));
                    }
            }
            var plan = FloorPath(x, y, target, cells, blocked, visible, horizontalFirst, spreadOut, grid, transfers, avoid, slopes);
            if (plan.Count > 0) return plan;
        }
        if (strict) return [];
        if (target.Gap(x, y) < 2.5) return [target];
        // No Skeld waypoints on a different deck. A nearby stop still needs
        // a real personal clearance for every stride.
        if (layout != null) return [];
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
        Encounter[]? visible, bool? horizontalFirst, bool spreadOut, DeckGrid grid, TransferStop[]? transfers, RoomLimit? avoid,
        SlopedAisle[]? slopes)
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
                int cell = grid.Cell(q.X, q.Y);
                occupied ??= [];
                occupied.Add(cell);
                occupied.Add(cell + grid.Width);
                occupied.Add(cell - grid.Width);
                if (cell % grid.Width != 0) occupied.Add(cell - 1);
                if ((cell + 1) % grid.Width != 0) occupied.Add(cell + 1);
            }
        }
        bool Open(int i) => grid.Open(bits, i) && !blocked.Contains(i);
        int origin = grid.Cell(x, y), chosen = -1;
        // Native transfers join otherwise separate walking surfaces. Edges
        // only influence planning. End the actual walking path at the first
        // usable panel, then replan from the observed arrival.
        Dictionary<int, List<(int to, TransferStop stop)>>? links = null;
        Dictionary<int, TransferStop>? arrivals = null;
        if (transfers is { Length: > 0 and <= 32 })
        {
            int[]? regions = null;
            HashSet<int>? decks = null;
            int Landing(float cx, float cy, float reach)
            {
                int center = grid.Cell(cx, cy), column = center % grid.Width;
                int span = (int)Math.Ceiling(reach / grid.Unit);
                float radius = reach * reach;
                int chosenCell = -1, preferred = -1;
                float bestDeck = radius;
                for (int dy = -span; dy <= span; dy++)
                for (int dx = -span; dx <= span; dx++)
                {
                    if (column + dx < 0 || column + dx >= grid.Width) continue;
                    int candidate = center + dy * grid.Width + dx;
                    if (!Open(candidate)) continue;
                    float a = grid.X(candidate) - cx, b = grid.Y(candidate) - cy;
                    float squared = a * a + b * b;
                    if (squared <= radius)
                    {
                        radius = squared;
                        chosenCell = candidate;
                    }
                    if (regions != null && squared <= bestDeck && decks!.Contains(regions[candidate]))
                    {
                        bestDeck = squared;
                        preferred = candidate;
                    }
                }
                return preferred >= 0 ? preferred : chosenCell;
            }
            void Connect(TransferStop stop)
            {
                if (avoid != null && (avoid.Within(stop.X, stop.Y) || avoid.Within(stop.ToX, stop.ToY))) return;
                float reach = stop.Kind == TransferKind.Zipline ? stop.Reach : Math.Max(.14f, stop.Reach - .04f);
                int from = Landing(stop.X, stop.Y, reach);
                int to = Landing(stop.ToX, stop.ToY, 1.5f);
                if (from < 0 || to < 0 || from == to) return;
                links ??= new();
                if (!links.TryGetValue(from, out var exits)) links.Add(from, exits = []);
                exits.Add((to, stop));
            }
            bool cable = false;
            foreach (var stop in transfers)
            {
                if (stop is not { Valid: true }) continue;
                if (stop.Kind == TransferKind.Zipline) cable = true;
                else Connect(stop);
            }
            if (cable && bits.Length == grid.Cells / 8)
            {
                // The closest samples to a cable can be on a cliff or
                // outside the ship. Prefer a surface with a known entrance.
                // Without such evidence use the normal nearest landing.
                regions = CableRegions(grid, bits, avoid == null);
                decks = [regions[origin], regions[grid.Cell(goal.X, goal.Y)]];
                if (links != null)
                    foreach (var (entry, exits) in links)
                    {
                        decks.Add(regions[entry]);
                        foreach (var exit in exits) decks.Add(regions[exit.to]);
                    }
                decks.Remove(0);
                foreach (var stop in transfers)
                    if (stop is { Valid: true, Kind: TransferKind.Zipline }) Connect(stop);
            }
        }
        var cost = new float[grid.Cells];
        int[] prev = new int[grid.Cells];
        Array.Fill(cost, float.PositiveInfinity);
        Array.Fill(prev, -1);
        cost[origin] = 0;
        var open = new PriorityQueue<int, float>();
        open.Enqueue(origin, 0);
        // The search moves one axis at a time. Distance along those two
        // axes steers it toward the stop without fanning out down side
        // aisles. Give the straight line a small say to break long ties.
        float Estimate(float px, float py, float gap) =>
            links != null ? 0 : .998f * (Math.Abs(goal.X - px) + Math.Abs(goal.Y - py)) + .002f * gap;
        float best = float.PositiveInfinity;
        int nearest = -1;
        int width = grid.Width;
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
        int cap = grid.Cells * 2;
        while (open.TryDequeue(out int at, out float priority) && --cap > 0)
        {
            float px = grid.X(at), py = grid.Y(at);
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
            if (links != null && links.TryGetValue(at, out var options))
            {
                foreach (var (to, stop) in options)
                {
                    // Include travel and waiting time so a short walk wins
                    // over a detour to a lift, ladder or zipline.
                    float fare = stop.Kind == TransferKind.Ladder ? 6 :
                        stop.Kind == TransferKind.Zipline ? 10 : stop.Call ? 28 : 16;
                    if (cost[at] + fare >= cost[to]) continue;
                    cost[to] = cost[at] + fare;
                    prev[to] = at;
                    (arrivals ??= new())[to] = stop;
                    open.Enqueue(to, cost[to]);
                }
            }
            foreach (int step in steps)
            {
                int next = step + at;
                if (!Open(next) || step == 1 && next % width == 0 || step == -1 && at % width == 0) continue;
                bool turn = prev[at] >= 0 && at - prev[at] != step;
                float weight = grid.Unit + (turn ? .035f : 0);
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
                arrivals?.Remove(next);
                float nx = grid.X(next), ny = grid.Y(next);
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
                    if (!Clear(k, j) || !Clear(j, k)) return Math.Max(0, k - 2) * grid.Unit;
            }
            return 7 * grid.Unit;
        }

        if (arrivals != null)
        {
            for (int cell = chosen; cell != origin && cell >= 0; cell = prev[cell])
            {
                if (!arrivals.TryGetValue(cell, out var stop)) continue;
                chosen = prev[cell];
                // An inner lift control can be reached while still
                // outside the car. Walk inside until we can really ride.
                goal = new(stop.X, stop.Y, BoardingRadius(stop), Transfer: stop);
            }
        }
        var corners = new List<Place> { goal };
        int last = 0;
        for (int j = chosen; j != origin && j >= 0; j = prev[j])
        {
            int direction = j - prev[j];
            // Keep measured heights through the narrow part, even on an
            // otherwise straight leg. Each short stride needs its own live
            // clearance. Never invent an edge or turn across a blocked cell.
            SlopedAisle? ramp = null;
            if (slopes is { Length: > 0 and <= 8 })
                foreach (var s in slopes)
                    if (s != null && s.Valid(grid) && s.Covers(j, direction, last)) { ramp = s; break; }
            if (ramp != null)
            {
                float shift = ramp.Shift(j);
                corners.Add(new(grid.X(j) + (ramp.Step == 1 ? 0 : shift),
                    grid.Y(j) + (ramp.Step == 1 ? shift : 0), .08f));
            }
            else if (direction != last)
                corners.Add(new(grid.X(j), grid.Y(j), .14f,
                    OpenTurn: OpenTurn(j, direction, last)));
            last = direction;
        }
        corners.Reverse();
        return corners;
    }
}
