using EHR.PrivateHost;

namespace EHR.LightweightTransport;

// Work on the task sent to this client. Map task indexes are assigned by
// ShipStatus and have no meaning across different ships. TaskTypes are stable.
internal static class DeckStations
{
    internal static int Stages(Duty task) => task.Submerged ? SubmarineStages(task) : task.Type switch
    {
        2 => task.Steps is 2 or 4 or 6 ? task.Steps : 2,
        7 or 8 or 14 or 28 or 29 or 33 or 38 or 42 or 55 or 56 => 2,
        9 or 10 => task.Steps == 2 ? 2 : 1,
        12 => task.Steps is >= 1 and <= 12 ? task.Steps : 0,
        37 or 44 or 48 or 53 or 64 or 68 or 69 or 73 =>
            task.Steps is >= 1 and <= 16 ? task.Steps : 0,
        >= 0 and <= 15 or 18 or 21 or >= 22 and <= 34 or >= 36 and <= 58 or 60 or
            >= 62 and <= 77 or >= 79 and <= 81 => 1,
        _ => 0 // Includes emergency panels and extension-only task types.
    };

    // The same numeric task ID can have unrelated meanings on another ship.
    // Each return value counts visits, not individual taps inside a panel.
    private static int SubmarineStages(Duty task) => task.Map != 6 ? 0 : task.Type switch
    {
        128 when task.Steps is 2 or 3 => task.Steps,     // plug leaks
        130 or 132 => 2,                                  // lunch and nav beacon
        131 or 133 when task.Steps == 3 => 3,             // books and puddles
        137 when task.Steps is >= 1 and <= 5 => task.Steps,
        129 or 134 or 135 or 136 or >= 139 and <= 151 => 1,
        _ => 0
    };

    internal static int Select(Duty d, int stage)
    {
        if (d.Stops.Length == 0 || stage < 0 || stage >= Stages(d)) return -1;
        var choices = Enumerable.Range(0, d.Stops.Length).Where(i =>
            d.Stops[i].FromStep <= stage && stage <= d.Stops[i].ToStep &&
            DeckGrid.InWorld(d.Stops[i].X, d.Stops[i].Y)).ToArray();
        if (choices.Length == 0) return -1;
        int Find(Func<Station, bool> test)
        {
            foreach (int i in choices) if (test(d.Stops[i])) return i;
            return -1;
        }
        if (d.Submerged && d.Type is 131 or 132)
            return Find(s => s.Id == stage);
        if (d.Submerged && d.Type is 128 or 133 or 137)
        {
            // The task supplies the assigned set of leaks/puddles. Traverse
            // each different fixture once, even when the ship reorders them.
            var order = d.Stops.Select(s => s.Id).Distinct().OrderBy(id => id).ToArray();
            if (order.Length < Stages(d)) return -1;
            return Find(s => s.Id == order[stage]);
        }
        if (d.Submerged && d.Type == 130)
            return Find(s => s.Id == d.Stops[0].Id);
        if (d.Type == 12)
        {
            if (d.Sequence.Length < Stages(d) || d.Sequence.Take(Stages(d)).Distinct().Count() != Stages(d)) return -1;
            return Find(s => s.Id == d.Sequence[stage]);
        }
        if (d.Type == 60 && d.Sequence.Length > 0) return Find(s => s.Id == d.Sequence[0]);
        if (d is { Map: 4, Type: 7 } && stage == 1 && d.Sequence.Length == 1 &&
            choices.Any(i => d.Stops[i] is { FromStep: 1, ToStep: 1 }))
        {
            var source = d.Stops.FirstOrDefault(s => s.Room == d.StartRoom && s.FromStep == 0 && s.ToStep == 0);
            if (source == null) return -1;
            // Either signal panel works. Keep the selection independent of
            // the guest's changing position while they walk to the panel.
            return choices.Where(i => d.Stops[i] is { FromStep: 1, ToStep: 1 } s && s.Room == d.Sequence[0])
                .OrderBy(i => d.Stops[i].Landing == null)
                .ThenBy(i => Math.Abs(d.Stops[i].X - source.X) + Math.Abs(d.Stops[i].Y - source.Y))
                .FirstOrDefault(-1);
        }
        if (d.Type is 7 or 14 && stage == 1)
            return d.Sequence.Length == 1 ? Find(s => s.Room == d.Sequence[0]) : -1;
        // A device that describes a specific stage outranks one listed for
        // all stages. Use the same order for the whole journey.
        int exact = Find(s => s.FromStep == stage && s.ToStep == stage);
        if (exact >= 0) return exact;
        if (stage == 0 || d.Type == 2 && stage % 2 == 0 || d.Type is 8 or 28 or 42 or 56)
        {
            int first = Find(s => s.Room == d.StartRoom);
            if (first >= 0) return first;
        }
        if (d.Type == 2 && stage % 2 == 1)
        {
            var engines = choices.Where(i => d.Stops[i].Room != d.StartRoom).ToArray();
            if (engines.Length > 0) return engines[(stage / 2) % engines.Length];
        }
        if (stage == 1 && d.Type is 9 or 10 or 29 or 33 or 38 or 55)
        {
            int second = Find(s => s.Room != d.StartRoom);
            if (second >= 0) return second;
        }
        return choices[stage % choices.Length];
    }
}
