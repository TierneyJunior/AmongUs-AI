using EHR.PrivateHost;

namespace EHR.LightweightTransport;

// Headless input surface for the client-owned Skeld minigames. This has no
// network handle. The game randomises the puzzle on the client, not the host.
// Reopening an interrupted panel generates a fresh puzzle without advancing it.
internal sealed class SkeldMinigame
{
    internal enum Gesture
    {
        Wait, Toggle, Fill, Empty, Trace, Repeat, Present, Swipe, Fire, Transfer,
        Dispense, Select, Pull, Align, Connect, Pulse, Raise, Accept, Press, Clear, Center,
        TypeDigit, Tune, Hold, Scan, Deck
    }
    internal readonly record struct Input(Gesture Kind, int A, int B = 0);
    internal enum Stage { Open, Solved, Invalid }
    private readonly int task, step, index, pace;
    private readonly DeckPuzzle? deck;
    private readonly long ready;
    private readonly Random random;
    private readonly int[] layout;
    private readonly List<int> sequence = [];
    private int cursor, progress, target, alignment, sweep;
    private long last, next, windowStart;
    private int misses;
    internal Stage Status { get; private set; }
    internal long Opened { get; }
    internal int Inputs { get; private set; }
    internal int Progress => progress;
    internal long Deadline { get; }

    internal SkeldMinigame(int type, int stage, int destination, long now, Random rng, int pacePercent = 100, int display = -1,
        int pieces = 0)
    {
        task = type;
        if (DeckPuzzle.Handles(type)) deck = new(type, stage, rng, pieces);
        step = stage;
        index = destination;
        random = rng;
        Opened = last = now;
        Deadline = now + (type is 4 or 6 ? 45000 : 24000);
        // Each guest has their own tempo. Read an ordinary panel before
        // touching it, then pace the gestures themselves. Keep the scan,
        // emergency systems and actual timing windows on the device clock.
        pace = Math.Clamp(pacePercent, 90, 135);
        ready = now + (type switch
        {
            0 or 16 or 19 or 20 => 0,
            5 => Delay(2550, 4450),   // retrieve the card and line it up
            8 when step > 0 => Delay(2300, 4100),
            14 when step > 0 => Delay(1450, 2900),
            _ => Delay(1650, 3300)
        });
        next = ready + 280;
        alignment = (rng.Next(2) == 0 ? -1 : 1) * rng.Next(4, 9);
        layout = Enumerable.Range(0, type switch { 1 => 7, 12 => 4, 15 => 10, 8 or 3 => 5, _ => 8 }).ToArray();
        rng.Shuffle(layout);
        switch (type)
        {
            case 0: next = now + 10000; break; // Await the scan in the authorised slot.
            case 1:
                for (int i = 0; i < layout.Length; ++i) layout[i] = rng.Next(2);
                if (layout.All(x => x == 1)) layout[0] = 0;
                break;
            case 2: next = ready + 320; break;
            case 4: ShowNext(ready); break;
            case 6: target = rng.Next(64); break;
            case 7: next = ready + 450; break;
            case 8: target = rng.Next(5); break;
            case 13: next = windowStart = ready + 1050; break;
            case 16: next = now + 1150; break;
            case 19: target = rng.Next(3, 14); alignment = 0; break;
            case 20:
                // For a rotating keypad retain leading zeroes. The ordinary
                // life support panel continues to generate its own challenge.
                if (display is >= 0 and <= 99999)
                    for (int scale = 10000; scale != 0; scale /= 10) sequence.Add(display / scale % 10);
                else
                    for (int i = 0; i < 5; ++i) sequence.Add(rng.Next(10));
                break;
            case 60: target = rng.Next(5, 10); break;
        }
    }

    private int Delay(int low, int high) => random.Next(low, high) * pace / 100;

    private int NextInput() => task switch
    {
        1 or 3 => Delay(700, 1180),      // look up the next shield or waypoint
        4 => Delay(390, 720),            // reproduce a segment from memory
        6 => Delay(540, 950),            // acquire a new target
        11 or 21 => Delay(385, 680),
        12 => Delay(960, 1640),          // find and drag a matching wire
        14 => Delay(475, 875),
        15 => Delay(640, 1140),          // search for the next number
        18 or 60 => Delay(700, 1160),
        _ => random.Next(210, 360)       // hold, time-limited or emergency input
    };

    private void ShowNext(long now)
    {
        sequence.Add(random.Next(9));
        cursor = 0;
        next = now + 480 * sequence.Count + 600;
    }

    // The bot reads the exposed controls, not the task-completion bit.
    private Input? Decide(long now)
    {
        if (now < next) return null;
        if (deck != null) return new(Gesture.Deck, deck.Choose());
        return task switch
        {
            0 => new(Gesture.Scan, 1),
            1 => new(Gesture.Toggle, Array.IndexOf(layout, 0)),
            2 => new(step % 2 == 0 ? Gesture.Fill : Gesture.Empty, 1),
            3 => new(Gesture.Trace, layout[progress]),
            4 => new(Gesture.Repeat, sequence[cursor]),
            5 when progress == 0 => new(Gesture.Present, 1),
            5 => new(Gesture.Swipe, (int)(now - last)),
            6 => new(Gesture.Fire, target % 8, target / 8),
            7 => new(Gesture.Transfer, step),
            8 when step == 0 => new(Gesture.Dispense, progress),
            8 => new(Gesture.Select, target),
            9 or 10 => new(Gesture.Pull, 1),
            11 => new(Gesture.Align, -Math.Sign(alignment)),
            12 => new(Gesture.Connect, progress, Array.IndexOf(layout, progress)),
            13 when now >= windowStart => new(Gesture.Pulse, sweep),
            13 => null,
            14 when step == 0 => new(Gesture.Raise, index),
            14 => new(Gesture.Accept, index),
            15 => new(Gesture.Press, Array.IndexOf(layout, progress)),
            16 => new(Gesture.Hold, index),
            18 or 60 => new(Gesture.Clear, progress),
            19 => new(Gesture.Tune, Math.Sign(target - alignment)),
            20 => new(Gesture.TypeDigit, sequence[progress]),
            21 => new(Gesture.Center, -Math.Sign(alignment)),
            _ => null
        };
    }

    internal Stage Tick(long now)
    {
        if (Status != Stage.Open) return Status;
        if (now > Deadline || now < last || now - last > 2500 && now > next + 1000)
            return Status = Stage.Invalid;
        if (Decide(now) is not { } input) return Status;
        bool solved = false;
        long elapsed = now - Math.Max(ready, last);
        last = now;
        ++Inputs;
        next = now + NextInput();
        switch (input.Kind)
        {
            case Gesture.Deck when deck != null:
                next = now + deck.Interval(random) * pace / 100;
                solved = deck.Apply(input.A, elapsed);
                break;
            case Gesture.Scan:
                solved = task == 0 && now - Opened >= 10000;
                break;
            case Gesture.Toggle:
                if (task != 1 || input.A < 0 || input.A >= layout.Length) return Status = Stage.Invalid;
                layout[input.A] ^= 1;
                ++progress;
                solved = layout.All(light => light == 1);
                break;
            case Gesture.Fill: case Gesture.Empty:
                if (task != 2 || (step % 2 == 0) != (input.Kind == Gesture.Fill)) return Status = Stage.Invalid;
                progress += (int)Math.Min(400, elapsed);
                solved = progress >= 3000;
                break;
            case Gesture.Trace:
                if (task != 3 || layout[progress] != input.A) return Status = Stage.Invalid;
                solved = ++progress == 5;
                break;
            case Gesture.Repeat:
                if (task != 4 || input.A != sequence[cursor]) return Status = Stage.Invalid;
                if (++cursor == sequence.Count)
                {
                    progress = sequence.Count;
                    solved = progress >= 5;
                    if (!solved) ShowNext(now);
                }
                break;
            case Gesture.Present:
                if (task != 5 || progress != 0) return Status = Stage.Invalid;
                ++progress;
                next = now + 590;
                break;
            case Gesture.Swipe:
                if (task != 5 || progress != 1 || elapsed != input.A) return Status = Stage.Invalid;
                solved = elapsed is >= 500 and <= 980;
                if (!solved && ++misses >= 2) return Status = Stage.Invalid;
                if (!solved) progress = 0;
                break;
            case Gesture.Fire:
                if (task != 6 || input.A + 8 * input.B != target) return Status = Stage.Invalid;
                target = random.Next(64);
                solved = ++progress == 20;
                break;
            case Gesture.Transfer:
                if (task != 7 || input.A != step) return Status = Stage.Invalid;
                progress = Math.Min(100, (int)((now - ready) / 87));
                solved = progress == 100;
                break;
            case Gesture.Dispense:
                if (task != 8 || step != 0 || input.A != progress) return Status = Stage.Invalid;
                next = now + 450;
                solved = ++progress == 5;
                break;
            case Gesture.Select:
                solved = task == 8 && step == 1 && input.A == target;
                break;
            case Gesture.Pull:
                if (task is not (9 or 10)) return Status = Stage.Invalid;
                progress += (int)Math.Min(400, elapsed);
                solved = progress >= 2200;
                break;
            case Gesture.Align: case Gesture.Center:
                if (task is not (11 or 21) || Math.Abs(input.A) != 1) return Status = Stage.Invalid;
                alignment += input.A;
                solved = alignment == 0;
                break;
            case Gesture.Connect:
                if (task != 12 || input.A != progress || layout[input.B] != input.A) return Status = Stage.Invalid;
                solved = ++progress == 4;
                break;
            case Gesture.Pulse:
                if (task != 13 || input.A != sweep) return Status = Stage.Invalid;
                if (now > windowStart + 290)
                {
                    if (++misses > 2) return Status = Stage.Invalid;
                    sweep = 0;
                }
                else ++sweep;
                solved = sweep == 3;
                windowStart = now + 1400 - 260 * sweep;
                break;
            case Gesture.Raise: case Gesture.Accept:
                if (task != 14 || input.A != index || (step == 0) != (input.Kind == Gesture.Raise))
                    return Status = Stage.Invalid;
                solved = ++progress >= (step == 0 ? 4 : 2);
                break;
            case Gesture.Press:
                if (task != 15 || layout[input.A] != progress) return Status = Stage.Invalid;
                solved = ++progress == layout.Length;
                break;
            case Gesture.Hold:
                solved = task == 16 && input.A == index && now - Opened >= 1100;
                break;
            case Gesture.Clear:
                if (task is not (18 or 60) || input.A != progress) return Status = Stage.Invalid;
                solved = ++progress >= (task == 60 ? target : 6);
                break;
            case Gesture.Tune:
                if (task != 19 || Math.Abs(input.A) != 1) return Status = Stage.Invalid;
                alignment += input.A;
                solved = alignment == target;
                break;
            case Gesture.TypeDigit:
                if (task != 20 || input.A != sequence[progress]) return Status = Stage.Invalid;
                solved = ++progress == sequence.Count;
                break;
            default: return Status = Stage.Invalid;
        }
        return solved ? Status = Stage.Solved : Status;
    }
}
