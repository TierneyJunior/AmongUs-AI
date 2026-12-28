using EHR.PrivateHost;

namespace EHR.LightweightTransport;

// Only final completion travels between vanilla clients. All earlier local
// stages stay with the owning guest. Never infer a step from arrival at a pin.
internal static class SkeldStations
{
    internal sealed class Progress(int index)
    {
        internal readonly int Index = index;
        internal int Stage;
        internal long ReadyAt;
        internal bool Submitted;
        internal long LastChange;
    }

    // A SetTasks receipt creates a fresh board, even when EHR reuses some
    // indexes. Workhorse and task ghosts can reset a list within one round.
    // Only the transport pump reads the peer. Inspect sees this locked copy.
    internal sealed class Board
    {
        private Guid owner;
        private long round, after;
        private byte[]? receipt;
        private readonly Dictionary<int, Progress> steps = [];
        private readonly HashSet<(int Id, int Index)> unanswered = [];

        internal bool Bind(Guid actor, long number, byte[]? list, long now)
        {
            bool changed = owner != actor || number != round;
            if (!changed && ReferenceEquals(list, receipt)) return false;
            if (changed) unanswered.Clear();
            owner = actor;
            round = number;
            receipt = list; // Peer never mutates a received list.
            after = now;
            steps.Clear();
            return true;
        }

        internal bool Assigned(Duty d, long tick) => tick > after && receipt != null &&
            d.Id >= 0 && d.Id < receipt.Length && d.Index == receipt[d.Id];

        internal Progress For(Duty d)
        {
            if (!steps.TryGetValue(d.Id, out var st) || st.Index != d.Index)
                steps[d.Id] = st = new(d.Index) { Submitted = unanswered.Contains((d.Id, d.Index)) };
            return st;
        }

        internal void Submit(Duty d)
        {
            For(d).Submitted = true;
            unanswered.Add((d.Id, d.Index));
        }

        internal void Confirm(Duty d)
        {
            if (d.Done) unanswered.Remove((d.Id, d.Index));
        }
    }

    internal static int Stages(Duty d) => d.Map >= 0 ? DeckStations.Stages(d) : d.Type switch
    {
        2 => 4, // Storage, upper engine, Storage, lower engine.
        7 or 8 or 9 or 10 or 11 or 14 => 2,
        12 => d.Steps is >= 1 and <= 6 ? d.Steps : 0,
        0 or 1 or 3 or 4 or 5 or 6 or 13 or 15 or 18 or 21 or 60 => 1,
        _ => 0
    };

    internal static int Select(Duty d, Progress own)
    {
        int i = own.Stage;
        if (d.Done || own.Submitted || own.Index != d.Index || i < 0 || i >= Stages(d)) return -1;
        if (d.Map >= 0) return DeckStations.Select(d, i);
        int room = d.Type switch
        {
            2 => i switch { 0 or 2 => 1, 1 => 4, 3 => 13, _ => -1 },
            7 or 14 when i == 1 && d.Sequence.Length == 1 => d.Sequence[0],
            7 or 14 when i == 1 => -1,
            9 or 10 when i == 1 => 1,
            11 when i == 1 => 13,
            _ => d.StartRoom
        };
        if (d.Type == 12 && (i >= d.Sequence.Length || d.Sequence.Take(Stages(d)).Distinct().Count() != Stages(d)))
            return -1;
        if (d.Type is 7 or 14 && (d.Sequence.Length != 1 || d.Sequence[0] is < 1 or > 14)) return -1;
        int candidate = -1;
        for (int j = 0; j < d.Stops.Length; ++j)
        {
            var s = d.Stops[j];
            bool matches = d.Type switch
            {
                12 => s.Id == d.Sequence[i],
                60 => d.Stops.Length == 1 || d.Sequence.Length > 0 && s.Id == d.Sequence[0],
                _ => s.Room == room
            };
            if (!matches) continue;
            if (candidate >= 0 && d.Stops[candidate].Id != s.Id)
            {
                // Require a single stage-specific console, never choose between
                // overlapping fixtures based on another player's interaction.
                if (s.FromStep > i || s.ToStep < i) continue;
                if (d.Stops[candidate].FromStep <= i && d.Stops[candidate].ToStep >= i) return -1;
            }
            candidate = j;
        }
        return candidate;
    }
}
