namespace EHR.LightweightPeer;

public static partial class PeerCodec
{
    // An isolated step has one settling sample. Streaming packets instead
    // spend every physics sample moving, including the last one. The client
    // decides whether to continue only after observing actual progress.
    // The lobby and diagnostic codecs still use their original fixed windows.
    internal const int WalkTail = 1;
    internal static ushort RestCoordinate(float value) =>
        checked((ushort)Math.Round(((double)value + 50) * ushort.MaxValue / 100));
    // Camera positions, IPC and movement intent stay in scene units. Apply
    // the installed game’s actual wire range exactly once, at serialization.
    internal readonly record struct PositionAxis(float Low, float High)
    {
        internal bool Contains(float value) => value > Low && value < High;
        internal ushort Encode(float value, bool stop = false)
        {
            if (!(Low >= -500 && Low < 0 && High > 0 && High <= 500 && value >= Low && value <= High))
                throw new PeerProtocolException("coordinate-out-of-range");
            if (Low == -50 && High == 50)
                return stop ? RestCoordinate(value) : QuantizeCoordinate(value);
            // Round to the nearest point on wide maps. Truncation costs up
            // to a fifth of a normal step on every frame at +/-500 units.
            return checked((ushort)Math.Round(((double)value - Low) * ushort.MaxValue / (High - Low)));
        }
    }

    internal enum WalkPart { Step, Begin, Continue, Restart }
    internal static ReadOnlySpan<int> RefillHundredths => [30, 23, 20, 15, 10];
    internal static int WalkSamples(int hundredths, float speed, float seconds, WalkPart part = WalkPart.Step)
    {
        if (hundredths is < 2 or > 120 || !(speed > 0 && speed <= 20) ||
            !(seconds >= .005f && seconds <= .06f)) return 0;
        // One distance for the sweep, clock, wire positions and endpoint.
        // A three-frame refill can carry 0.23 at normal speed. Rounding
        // that down to 0.20 on every refill makes a clear walk look slow.
        if (part == WalkPart.Restart)
        {
            // Only after a measured stop with already-played points still
            // buffered. The receiver already has its startup samples.
            if (hundredths > 10) return 0;
            float travel = Math.Min(.08f, speed * seconds - .002f);
            if (!(travel > 0)) return 0;
            double framesNeeded = Math.Ceiling(.01 * hundredths / travel);
            return framesNeeded <= 3 ? Math.Max(2, (int)framesNeeded) : 0;
        }
        if (part == WalkPart.Continue)
        {
            if (!RefillHundredths.Contains(hundredths)) return 0;
        }
        else if (hundredths % 10 != 0 && !(part == WalkPart.Step && hundredths < 10)) return 0;
        // At 1.25x a steady 30 Hz walk can legally cover a tenth
        // each tick. Match that pace only when the guest's current
        // speed and timestep allow, with room for position rounding.
        // Never speed up a settled step, extend the sweep or the queue.
        float cap = part == WalkPart.Step ? .08f : .10f;
        float step = Math.Min(cap, speed * seconds - .002f);
        if (!(step > 0)) return 0;
        double needed = Math.Ceiling(.01 * Math.Max(10, hundredths) / step);
        if (part != WalkPart.Step)
        {
            // Large bursts make the receiver fast-forward, an empty buffer
            // makes it ease to a halt. Keep a small, bounded playback horizon.
            int low = part == WalkPart.Begin ? 7 : 2;
            int high = part == WalkPart.Begin ? 8 : 4;
            if (part is not (WalkPart.Begin or WalkPart.Continue) || needed > high ||
                Math.Max(low, needed) * seconds > .4) return 0;
            return Math.Max(low, (int)needed);
        }
        // Keep seven samples even on a short first step. Three repeated
        // endpoints could remain queued indefinitely despite the body
        // being at rest. Use the extra time for actual interpolation.
        // Only an independently observed stop can confirm this step.
        double frames = Math.Max(6, needed);
        if (frames > 24 || frames * seconds > .82) return 0;
        return (int)frames + WalkTail;
    }

    // A quarter-circle is a little shorter than its nominal refill, never
    // longer. Use the same duration and sample count as a straight refill.
    internal static int BendRadius(int hundredths) => hundredths switch
    {
        30 => 19, 23 => 14, 20 => 12, 15 => 9, _ => 0
    };

    internal static (float X, float Y) BendPoint(StepHeading approach, StepHeading exit,
        int hundredths, int i, int samples)
    {
        var (ax, ay) = approach.Unit();
        var (bx, by) = exit.Unit();
        float r = BendRadius(hundredths) * .01f;
        if (r == 0 || ax * bx + ay * by != 0 || samples is < 2 or > 4 || i < 1 || i > samples)
            throw new PeerProtocolException("Invalid Local walking turn.");
        if (i == samples) return ((ax + bx) * r, (ay + by) * r);
        float angle = MathF.PI * .5f * i / samples;
        float forward = r * MathF.Sin(angle), across = r * (1 - MathF.Cos(angle));
        return (ax * forward + bx * across, ay * forward + by * across);
    }

    // The norm of simultaneous perpendicular input must equal that of
    // one key. Both heading values are validated before any samples are made.
    internal const float DiagonalUnit = .70710677f;
    internal static (float X, float Y) WalkDirection(StepHeading heading, StepHeading across)
    {
        var (x, y) = heading.Unit();
        if (across == 0) return (x, y);
        var (a, b) = across.Unit();
        if (x * a + y * b != 0) throw new PeerProtocolException("Invalid Local diagonal.");
        return ((x + a) * DiagonalUnit, (y + b) * DiagonalUnit);
    }

    // Fixed client actions from the current owned character. No raw RPC, identity,
    // result, relocation or setting is accepted over the operator pipe.
    internal sealed partial class PrivateRecipient
    {
        // Packet receipt is never evidence of arrival. Check the actor's pose.
        internal byte[] Walk(ushort sequence, float x, float y, StepHeading heading, int hundredths,
            float speed, float seconds, WalkPart part = WalkPart.Step, StepHeading bendFrom = 0,
            StepHeading across = 0)
        {
            Check(Owned && Started && !Ended && Ship != 0 && Meeting == 0, "no-stride");
            Check(bendFrom == 0 || part == WalkPart.Continue, "no-bend");
            Check(across == 0 || part == WalkPart.Continue && bendFrom == 0, "no-diagonal");
            return WalkPacket(sequence, x, y, heading, hundredths, speed, seconds, part, bendFrom, across);
        }

        internal bool FineSteps => xpos == new PositionAxis(-50, 50) && ypos == new PositionAxis(-50, 50);

        // A final fraction of a step at a surveyed panel. Reuse the
        // ordinary walking clock and interpolation, rounded up for time.
        internal byte[] PanelStep(ushort sequence, float x, float y, float dx, float dy, int span,
            float speed, float seconds, WalkPart part)
        {
            float square = dx * dx + dy * dy;
            Check(Owned && Started && !Ended && Ship != 0 && Meeting == 0 &&
                FineSteps && part is WalkPart.Step or WalkPart.Restart && span is 10 or 20 &&
                square >= .000025f && square <= .0001f * span * span && dy > 0 &&
                xpos.Contains(x + dx) && ypos.Contains(y + dy), "no-panel-step");
            return WalkPacket(sequence, x, y, StepHeading.Up, span, speed, seconds, part, trim: (dx, dy));
        }

        private bool WaitingRoom => Owned && !Started && !Ended && Ship == 0 && Meeting == 0;

        internal byte[] LobbyWalk(ushort sequence, float x, float y, StepHeading heading, int hundredths,
            float speed, float seconds, WalkPart part, StepHeading bendFrom = 0)
        {
            Check(WaitingRoom && part is WalkPart.Begin or WalkPart.Continue &&
                x is > -23 and < 19 && y is > -19 and < 7, "no-lobby-walk");
            Check(bendFrom == 0 || part == WalkPart.Continue, "no-lobby-bend");
            return WalkPacket(sequence, x, y, heading, hundredths, speed, seconds, part, bendFrom);
        }

        // An underfilled playback buffer may need a final "stopped" update.
        // Re-encode the last decoded point by rounding to its original code.
        // QuantizeCoordinate truncates and can slowly drift on repeated stops.
        internal byte[] FinishWalk(ushort sequence, float x, float y, int samples)
        {
            Check(Owned && Started && !Ended && Ship != 0 && Meeting == 0, "no-stride");
            Check(samples is >= 1 and <= 6 && xpos.Contains(x) && ypos.Contains(y), "no-rest");
            ushort qx = xpos.Encode(x, true), qy = ypos.Encode(y, true);
            return GameData(Code, 1, body =>
            {
                body.PackedUInt32(Transform);
                body.UInt16(sequence);
                body.PackedInt32(samples);
                for (int i = 0; i < samples; ++i)
                {
                    body.UInt16(qx);
                    body.UInt16(qy);
                }
            });
        }

        private byte[] WalkPacket(ushort sequence, float x, float y, StepHeading heading, int hundredths,
            float speed, float seconds, WalkPart part, StepHeading bendFrom = 0, StepHeading across = 0,
            (float X, float Y)? trim = null)
        {
            int samples = WalkSamples(hundredths, speed, seconds, part);
            Check(samples > 0, "no-stride");
            float distance = .01f * hundredths;
            var unit = WalkDirection(heading, across);
            int frames = part == WalkPart.Step ? samples - WalkTail : samples;
            return GameData(Code, 1, body =>
            {
                body.PackedUInt32(Transform);
                body.UInt16(sequence);
                body.PackedInt32(samples);
                for (int i = 1; i <= samples; ++i)
                {
                    float step = distance * Math.Min(i, frames) / frames;
                    var (dx, dy) = bendFrom == 0 ? (unit.X * step, unit.Y * step)
                        : BendPoint(bendFrom, heading, hundredths, i, samples);
                    if (trim is { } edge)
                    {
                        float t = (float)Math.Min(i, frames) / frames;
                        (dx, dy) = (edge.X * t, edge.Y * t);
                    }
                    body.UInt16(xpos.Encode(x + dx, trim != null));
                    body.UInt16(ypos.Encode(y + dy, trim != null));
                }
            });
        }

        // Fresh character, first presentation sequence. Empty stock cosmetics and
        // local starting level only. Never copy another client's presentation.
        internal byte[] InitialAppearance()
        {
            Check(Owned && !Started && !Ended && Control != 0 && Info != 0, "no-lobby-identity");
            var writer = new WireWriter();
            writer.Frame(5, root =>
            {
                root.Int32(Code);
                root.Frame(2, w =>
                {
                    w.PackedUInt32(Control);
                    w.Byte(38);
                    w.PackedUInt32(1);
                });
                void Empty(byte rpc, string id) => root.Frame(2, w =>
                {
                    w.PackedUInt32(Control);
                    w.Byte(rpc);
                    w.String(id, 32);
                    w.Byte(1);
                });
                Empty(39, "hat_EmptyHat");
                Empty(40, "skin_EmptySkin");
                Empty(41, "pet_EmptyPet");
                Empty(42, "visor_EmptyVisor");
                Empty(43, "nameplate_NoPlate");
            });
            return writer.ToArray();
        }

        private byte[] Request(uint source, byte call, bool hostOnly, Action<WireWriter> fill)
        {
            Check(Owned && Started && Ship != 0 && source != 0 &&
                (source == Control || source == Physics || source == Meeting || source == Ship), "invalid-origin");
            return Packet(source, call, hostOnly, fill);
        }

        internal byte[] MapAvailability(bool loaded)
        {
            Check(WaitingRoom && Control != 0 && modules is { HasSubmerged: true, Accepted: true },
                "map-availability");
            return Packet(Control, byte.MaxValue, false, w => modules!.WriteAvailability(w, loaded));
        }

        internal byte[] LobbyChat(string line)
        {
            Check(WaitingRoom && Control != 0 && line.Length is > 0 and <= 70 &&
                line.All(c => char.IsAsciiLetterOrDigit(c) || " .?!,'-".Contains(c)) &&
                char.IsAsciiLetter(line[0]), "no-lobby-chat");
            return Packet(Control, 13, false, w => w.String(line, 128));
        }

        private byte[] Packet(uint source, byte call, bool hostOnly, Action<WireWriter> fill)
        {
            var writer = new WireWriter();
            writer.Frame(hostOnly ? (byte)6 : (byte)5, root =>
            {
                root.Int32(Code);
                if (hostOnly) root.PackedInt32(expectedHost);
                root.Frame(2, body =>
                {
                    body.PackedUInt32(source);
                    body.Byte(call);
                    fill(body);
                });
            });
            return writer.ToArray();
        }

        // A local Airship picker offers three out of six starting rooms.
        // Only a current menu can reach this function. Never accept a position.
        internal byte[] AirshipSpawn(int room, ushort sequence)
        {
            Check(Owned && Started && !Ended && Ship != 0 && Meeting == 0 && Transform != 0 &&
                room is >= 0 and < 6, "no-spawn-choice");
            (float x, float y) = room switch
            {
                0 => (-.7f, 8.5f), 1 => (-.7f, -1f), 2 => (-7f, -11.5f),
                3 => (33.5f, -1.5f), 4 => (20f, 10.5f), 5 => (15.5f, 0f),
                _ => throw new InvalidOperationException()
            };
            return Packet(Transform, 21, false, w =>
            {
                w.UInt16(xpos.Encode(x));
                w.UInt16(ypos.Encode(y));
                w.UInt16(sequence);
            });
        }

        internal bool InMotionRange(float x, float y) => xpos.Contains(x) && ypos.Contains(y);

        internal byte[] GhostDeck(bool upper, int sequence)
        {
            Check(Owned && Started && !Ended && Ship != 0 && Control != 0 && Meeting == 0 &&
                modules is { HasSubmerged: true, Accepted: true } && sequence > 0, "no-ghost-deck");
            return Request(Control, byte.MaxValue, false,
                rpc => modules!.WriteFloorRequest(rpc, upper, sequence));
        }

        internal byte[] OxygenExpired()
        {
            Check(Owned && Started && !Ended && Ship != 0 && Control != 0 && Meeting == 0 &&
                modules is { HasSubmerged: true, Accepted: true }, "no-mask-timer");
            return Request(Control, byte.MaxValue, false, rpc => modules!.WriteOxygenExpiry(rpc));
        }

        internal byte[] SubmergedSpawn(bool upper, int sequence)
        {
            Check(Owned && Started && !Ended && Ship != 0 && Control != 0 && Meeting == 0 &&
                modules is { HasSubmerged: true, Accepted: true } && sequence > 0, "no-deck-choice");
            var message = new WireWriter();
            message.Frame(5, root =>
            {
                root.Int32(Code);
                root.Frame(2, rpc =>
                {
                    rpc.PackedUInt32(Control);
                    rpc.Byte(byte.MaxValue);
                    modules!.WriteFloorRequest(rpc, upper, sequence);
                });
                root.Frame(2, rpc =>
                {
                    rpc.PackedUInt32(Ship);
                    rpc.Byte(35);
                    rpc.Byte(143);
                    rpc.PackedUInt32(Control);
                    rpc.Byte(upper ? (byte)1 : (byte)0);
                });
            });
            return message.ToArray();
        }

        internal byte[] Finished(int index)
        {
            Check(Meeting == 0 && Assignment != null && index >= 0 && index < Assignment.Length, "unknown-task");
            return Request(Control, 1, false, w => w.PackedUInt32((uint)index));
        }

        internal byte[] SystemUse(int system, int amount)
        {
            Check(Meeting == 0 && system switch
            {
                3 or 21 => amount is 32 or 33 or 64 or 65,
                7 => amount is >= 0 and < 5,
                8 => amount is 64 or 65,
                10 => amount is >= 0 and <= 255 && (amount & 31) == Player,
                14 => amount is 0 or 16 or 17 or 32 or 33 or 64 or 65,
                58 => amount is 16 or 17 or 32 or 33 or 64 or 65,
                16 => amount is >= 64 and < 128,
                17 => amount is 3 or 7 or 8 or 14 or 21 or 57 or 58,
                18 or 26 or 47 => amount is >= 1 and <= 4,
                130 => amount == 64 && modules is { HasSubmerged: true, Accepted: true },
                >= 136 and <= 140 => amount == 2,
                143 => amount == 0,
                _ => false
            }, "bad-system-input");
            return Request(Ship, 35, false, w =>
            {
                w.Byte((byte)system); w.PackedUInt32(Control); w.Byte((byte)amount);
            });
        }

        internal byte[] Climb(byte ladder, byte last)
        {
            Check(Meeting == 0, "no-ladder");
            return Request(Physics, 31, false, w =>
            {
                w.Byte(ladder);
                w.Byte(unchecked((byte)(last + 1)));
            });
        }

        internal byte[] CheckZipline(bool top)
        {
            Check(Meeting == 0, "no-zipline");
            // Ask the host. Only the host may allow or start the ride.
            return Request(Control, 51, true, w => w.Byte(top ? (byte)1 : (byte)0));
        }

        internal byte[] Scanner(bool on, byte count) =>
            Request(Control, 15, false, w => { w.Byte(on ? (byte)1 : (byte)0); w.Byte(count); });

        // Only the owning guest can enter or leave the ship's Security
        // console. The bound PC build supplies the release constant.
        internal byte[] SecurityConsole(bool enter, byte release)
        {
            Check(Meeting == 0 && release == 2, "bad-monitor-input");
            return Request(Ship, 35, false, w =>
            {
                w.Byte(11); w.PackedUInt32(Control); w.Byte(enter ? (byte)1 : release);
            });
        }

        internal byte[] VentAction(int id, ushort sequence, int op)
        {
            Check(Meeting == 0 && id is >= 0 and <= 254 && op is >= 0 and <= 4, "bad-vent-input");
            var update = Request(Ship, 35, false, w =>
            {
                w.Byte(37); w.PackedUInt32(Control); w.UInt16(sequence); w.Byte((byte)op); w.Byte((byte)id);
            });
            if (op is not (2 or 3)) return update;
            var animation = Request(Physics, op == 2 ? (byte)19 : (byte)20, false, w => w.PackedInt32(id));
            return [.. animation, .. update];
        }

        internal byte[] Report(int target)
        {
            Check(Meeting == 0 && (target is >= 0 and < 15 || target == 255) && target != Player, "bad-report");
            return Request(Control, 11, true, w => w.Byte((byte)target));
        }

        internal byte[] Vote(int target)
        {
            Check(Meeting != 0 && (target is >= 0 and < 15 || target == 253), "bad-ballot");
            return Request(Meeting, 24, true, w => { w.Byte((byte)Player); w.Byte((byte)target); });
        }

        internal byte[] Chat(string line)
        {
            Check(Meeting != 0 && line.Length is > 0 and <= 100 && !line.Any(char.IsControl), "bad-speech");
            return Request(Control, 13, false, w => w.String(line, 400));
        }

        internal byte[] RoleInstruction(string instruction)
        {
            Check(Meeting != 0 && instruction.Length is >= 5 and <= 90 &&
                (instruction.StartsWith("/cmd ", StringComparison.Ordinal) ||
                    instruction.StartsWith("/rv ", StringComparison.Ordinal) || instruction is "/ms yes" or "/ms no") &&
                instruction.Skip(1).All(c => char.IsAsciiLetterOrDigit(c) || " .?'-".Contains(c)), "bad-selection");
            // A directed EHR instruction must never be broadcast as discussion.
            return Request(Control, 13, true, w => w.String(instruction, 360));
        }

        internal byte[]? Guide(uint target, int image)
        {
            if (!Owned || Meeting != 0 || !Started || Ship == 0 || image is < 0 or > 254 ||
                !speakers.TryGetValue(target, out var recipient) || !members.Contains(recipient.client) ||
                recipient.client < 0 || recipient.client == Client) return null;
            var writer = new WireWriter();
            writer.Frame(6, root =>
            {
                root.Int32(Code);
                root.PackedInt32(recipient.client);
                root.Frame(2, body =>
                {
                    body.PackedUInt32(Ship);
                    body.Byte(67);
                    body.PackedUInt32(1);
                    body.Byte((byte)image);
                });
            });
            return writer.ToArray();
        }

        internal byte[] CheckTarget(uint target, bool protect)
        {
            Check(Meeting == 0 && target != Control && speakers.ContainsKey(target), "bad-target");
            return Request(Control, protect ? (byte)48 : (byte)47, true, w => w.PackedUInt32(target));
        }

        internal byte[] CheckDisguise(uint target)
        {
            Check(Meeting == 0 && speakers.ContainsKey(target), "bad-outfit");
            return Request(Control, 55, true, w => { w.PackedUInt32(target); w.Byte(1); });
        }

        internal byte[] MeetingSelection(int player)
        {
            Check(Meeting != 0 && player >= 0 && player < 15 && player != Player, "bad-selection");
            uint target = speakers.Single(x => x.Value.player == player).Key;
            return Request(Control, 55, true, w => { w.PackedUInt32(target); w.Byte(1); });
        }

        internal byte[] CheckCloak(float duration, bool appear)
        {
            Check(Meeting == 0 && duration is >= 0 and <= 300, "bad-duration");
            return appear ? Request(Control, 64, true, w => w.Byte(1)) :
                Request(Control, 62, true, w => w.Int32(BitConverter.SingleToInt32Bits(duration)));
        }

        internal byte[] Pet(float x, float y, float petX, float petY)
        {
            Check(Meeting == 0, "bad-pet");
            return Request(Physics, 49, false, w =>
            {
                w.UInt16(xpos.Encode(x)); w.UInt16(ypos.Encode(y));
                w.UInt16(xpos.Encode(petX)); w.UInt16(ypos.Encode(petY));
            });
        }
        internal byte[] CancelPet() => Request(Physics, 50, false, _ => { });
        internal byte[] Overrule(int player, ushort nonce)
        {
            Check(Meeting != 0 && player is >= 0 and < 15, "bad-overrule");
            return Request(Meeting, 66, true, w => { w.Byte((byte)Player); w.Byte((byte)player); w.UInt16(nonce); });
        }
    }
}
