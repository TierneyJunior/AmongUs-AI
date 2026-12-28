namespace EHR.LightweightTransport;

// Like the original headless Skeld panels, these are local simulations of
// input and pacing, not a claim to render each Unity minigame. A solved
// panel never bypasses the live assignment, range, stage or ownership checks.
internal sealed class DeckPuzzle
{
    private enum Control { Match, Order, Code, Align, Hold, Collect }
    private readonly Control kind;
    private readonly int[] pieces;
    private readonly int pause;
    private readonly int holdTime;
    private int offset, index, held;

    internal static bool Handles(int type) => type is >= 22 and <= 34 or >= 36 and <= 58
        or >= 62 and <= 77 or 79 or 80 or 81 or >= 128 and <= 137 or >= 139 and <= 151;

    internal DeckPuzzle(int type, int step, Random random, int shots = 0)
    {
        (kind, int n, pause) = type switch
        {
            22 or 23 or 31 or 48 or 49 or 52 or 58 => (Control.Match, 5, 740),
            25 or 26 or 36 or 47 => (Control.Code, 5, 540),
            33 or 34 or 39 or 40 or 41 or 50 or 54 or 67 or 76 or 77 => (Control.Align, 1, 500),
            28 or 42 or 56 when step > 0 => (Control.Match, 2, 750),
            24 or 27 or 28 or 30 or 32 or 37 or 38 or 42 or 45 or 56 or 66 or 70 or 75 or 79 or 80 =>
                (Control.Hold, 1, 280),
            29 or 43 or 51 or 53 or 57 or 62 or 63 or 64 or 65 or 68 or 69 or 71 or 72 or 74 =>
                (Control.Collect, random.Next(4, 9), 660),
            44 => (Control.Order, 2, 690),
            46 or 55 or 73 or 81 => (Control.Order, 5, 710),
            128 or 131 or 140 or 142 or 148 => (Control.Match, 4, 720),
            129 or 144 or 146 or 151 => (Control.Align, 1, 520),
            130 when step == 0 => (Control.Code, 4, 550),
            130 => (Control.Collect, 1, 650),
            132 when step == 0 => (Control.Hold, 1, 290),
            132 or 139 => (Control.Code, 5, 610),
            133 or 134 or 141 or 145 => (Control.Hold, 1, 290),
            135 or 147 => (Control.Collect, random.Next(4, 8), 660),
            // The depth charge panel stays open across all shots.
            136 => (Control.Collect, shots is >= 2 and <= 24 ? shots : 20, 405),
            137 or 143 or 149 or 150 => (Control.Order, 5, 710),
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
        holdTime = type is 27 or 32 or 42 or 132 or 134 ? 5900 : 3400;
        offset = random.Next(4, 9) * (random.Next(2) == 0 ? 1 : -1);
        pieces = Enumerable.Range(0, n).ToArray();
        random.Shuffle(pieces);
        if (kind == Control.Code)
            for (int i = 0; i < n; ++i) pieces[i] = random.Next(10);
    }

    internal int Interval(Random rng) => rng.Next(pause - 90, pause + 160);

    internal int Choose() => kind switch
    {
        Control.Align => -Math.Sign(offset),
        Control.Hold => 1,
        Control.Match or Control.Collect => Array.IndexOf(pieces, index),
        _ => pieces[index]
    };

    internal bool Apply(int input, long elapsed)
    {
        if (kind == Control.Hold)
        {
            if (input == 1) held += (int)Math.Clamp(elapsed, 0, 400);
            return held >= holdTime;
        }
        if (kind == Control.Align)
        {
            if (Math.Abs(input) == 1) offset += input;
            return offset == 0;
        }
        if (kind is Control.Match or Control.Collect)
        {
            if (input >= 0 && input < pieces.Length && pieces[input] == index) ++index;
        }
        else if (input == pieces[index]) ++index;
        return index == pieces.Length;
    }
}
