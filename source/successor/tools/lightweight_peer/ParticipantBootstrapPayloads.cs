namespace EHR.LightweightPeer;

/// <summary>
/// Original strict structural parser of pinned source layouts, not a native-game certification.
/// Values exist only on this stack and are discarded. No system state is a policy observation.
/// </summary>
internal static class ParticipantBootstrapPayloads
{
    internal const string LayoutRevision = "pc19-skeld-nine-systems-intersection-v1";
    private static readonly byte[] RequiredSystems = { 3, 7, 8, 10, 11, 14, 16, 17, 37 };

    internal static void Validate(byte[] bytes, bool initial, bool targeted = false)
    {
        var reader = new WireReader(bytes);
        var seen = new HashSet<byte>();
        while (reader.Remaining != 0)
        {
            var (tag, body) = reader.Frame();
            if (targeted && tag is not (14 or 37))
                throw new PeerProtocolException("Unsupported targeted ShipStatus system route.");
            if (!seen.Add(tag)) throw new PeerProtocolException("Repeated ShipStatus system.");
            switch (tag)
            {
                case 3: // Reactor: finite countdown, packed count, participant/console byte pairs.
                    Timer(body);
                    Pairs(body);
                    break;
                case 7: // SwitchSystem: expected, actual, light level. Values are discarded.
                    _ = body.Byte(); _ = body.Byte(); _ = body.Byte();
                    break;
                case 8:
                    Timer(body);
                    // Sources disagree on nonzero console-element widths. Accept only their
                    // explicit zero-count intersection, never float-only or a guessed union.
                    if (body.PackedInt32() != 0) throw new PeerProtocolException("Unsupported LifeSupp console layout.");
                    break;
                case 10: // MedScan: bounded participant-byte list.
                    var count = Count(body);
                    var players = new HashSet<byte>();
                    for (var index = 0; index < count; index++)
                        if (!players.Add(Participant(body))) throw new PeerProtocolException("Repeated MedScan participant.");
                    break;
                case 11:
                    _ = body.Byte();
                    break;
                case 14:
                    _ = body.Bool();
                    break;
                case 16:
                    if (initial)
                    {
                        for (var door = 0; door < 13; door++) _ = body.Bool();
                    }
                    else
                    {
                        var mask = body.PackedUInt32();
                        if ((mask & ~0x1fffu) != 0) throw new PeerProtocolException("Unsupported Skeld door mask.");
                        for (var door = 0; door < 13; door++)
                            if ((mask & (1u << door)) != 0) _ = body.Bool();
                    }
                    break;
                case 17:
                    Timer(body);
                    break;
                case 37:
                    // The first list can be synthetic EHR vent blocks, NOT observed cleaning.
                    Pairs(body, uniquePlayers: true);
                    Pairs(body, uniquePlayers: true);
                    break;
                default:
                    throw new PeerProtocolException("Unknown ShipStatus system.");
            }
            body.End();
        }
        reader.End();
        if (seen.Count == 0 || (initial && !RequiredSystems.All(seen.Contains)))
            throw new PeerProtocolException("Incomplete ShipStatus layout.");
    }

    private static void Timer(WireReader reader)
    {
        var value = reader.Single();
        // Only finite wire representation is established. No inferred timer/game-state range.
        if (!float.IsFinite(value))
            throw new PeerProtocolException("Ship timer outside finite bounded profile.");
    }
    private static int Count(WireReader reader)
    {
        var count = reader.PackedInt32();
        if (count is < 0 or > ProtocolProfile.MaxClients) throw new PeerProtocolException("Ship system list exceeds profile.");
        return count;
    }
    private static byte Participant(WireReader reader)
    {
        var value = reader.Byte();
        if (value >= 254) throw new PeerProtocolException("Unsupported system participant.");
        return value;
    }
    private static void Pairs(WireReader reader, bool uniquePlayers = false)
    {
        var count = Count(reader);
        var pairs = new HashSet<(byte, byte)>();
        var players = new HashSet<byte>();
        for (var index = 0; index < count; index++)
        {
            var player = Participant(reader);
            var destination = reader.Byte();
            if (!pairs.Add((player, destination)) || (uniquePlayers && !players.Add(player)))
                throw new PeerProtocolException("Repeated ship system pair or dictionary key.");
        }
    }
}
