namespace EHR.LightweightPeer;

// Original bounded parsers of pinned source layouts. These records are private to the codec/session
// assembly: settings and vote payloads never confer role, visibility, movement or action authority.
internal sealed record RoleLobbyOptions(ushort Role, byte Maximum, byte Chance, byte First, byte? Second, byte? Third, bool? Flag);
internal sealed record NormalLobbyOptions(byte Preset, byte MaxPlayers, uint Keywords, byte Map,
    float Speed, float CrewLight, float ImpostorLight, float KillCooldown,
    byte CommonTasks, byte LongTasks, byte ShortTasks, int EmergencyMeetings, byte Impostors,
    byte KillDistance, int DiscussionSeconds, int VotingSeconds, bool Defaults, byte EmergencyCooldown,
    bool ConfirmImpostor, bool VisualTasks, bool AnonymousVotes, byte TaskBarUpdate, byte GameTags,
    RoleLobbyOptions[] Roles);
internal sealed record VoteLobbyEntry(int Client, int First, int Second, int Third);
internal sealed record LobbyComponentState(NormalLobbyOptions? Options = null, VoteLobbyEntry[]? Votes = null);

internal static class LobbyPayloads
{
    internal static LobbyComponentState Read(uint prefab, byte[] bytes, bool initial, LobbyComponentState previous,
        HashSet<int> clients, bool localRoster)
    {
        if (prefab == 2)
        {
            if (bytes.Length != 0) throw new PeerProtocolException("Unsupported nonempty LobbyBehaviour payload.");
            return previous;
        }
        if (prefab == 10) return ReadManager(bytes, previous, localRoster);
        if (prefab == 12)
        {
            // Upstream skips Deserialize only for an empty initializer. Empty Data is truncated.
            if (initial && bytes.Length == 0) return previous;
            var reader = new WireReader(bytes);
            var count = reader.Byte();
            if (count > ProtocolProfile.MaxClients) throw new PeerProtocolException("VoteBan record limit.");
            var seen = new HashSet<int>();
            var votes = previous.Votes?.ToDictionary(value => value.Client) ?? new Dictionary<int, VoteLobbyEntry>();
            for (var index = 0; index < count; index++)
            {
                var client = reader.Int32();
                if (client == 0) break; // Source terminator has no voter fields.
                if (!clients.Contains(client) || !seen.Add(client)) throw new PeerProtocolException("Invalid or repeated VoteBan target.");
                // Sentinels have no proven semantics at this pin. Require actual admitted IDs;
                // do not guess that zero or -1 means an empty slot (zero is allowed only if admitted).
                var first = ReadVoter(reader, clients);
                var second = ReadVoter(reader, clients);
                var third = ReadVoter(reader, clients);
                votes[client] = new VoteLobbyEntry(client, first, second, third);
            }
            reader.End();
            return previous with { Votes = votes.Values.ToArray() };
        }
        throw new PeerProtocolException("Unsupported lobby prefab.");
    }

    private static int ReadVoter(WireReader reader, HashSet<int> clients)
    {
        var voter = reader.PackedInt32();
        if (!clients.Contains(voter)) throw new PeerProtocolException("Unsupported VoteBan voter or sentinel.");
        return voter;
    }

    private static LobbyComponentState ReadManager(byte[] bytes, LobbyComponentState previous, bool localRoster)
    {
        var reader = new WireReader(bytes);
        var seen = new HashSet<byte>();
        var options = previous.Options;
        while (reader.Remaining != 0)
        {
            var (tag, body) = reader.Frame();
            if (tag > 4) throw new PeerProtocolException("Unknown normal-manager logic tag.");
            if (!seen.Add(tag)) throw new PeerProtocolException("Repeated normal-manager logic tag.");
            if (tag == 4) options = ReadOptions(body, localRoster);
            // Tags 0..3 have no meaningful deserializer at the pin: only exact empty is supported.
            body.End();
        }
        return previous with { Options = options };
    }

    // Legacy SyncSettings is inert. Validate its envelope and discard the entire result.
    internal static void ValidateLocalSettings(WireReader reader)
    {
        _ = ReadOptions(reader, localRoster: true);
        reader.End();
    }

    private static NormalLobbyOptions ReadOptions(WireReader reader, bool localRoster)
    {
        var size = reader.PackedInt32();
        // Compare against the already bounded component. Never allocate from the declared length.
        if (localRoster)
        {
            if (size <= 0 || size != reader.Remaining)
                throw new PeerProtocolException("Unsupported modular-options nominal size.");
        }
        else if (size != 0)
            throw new PeerProtocolException(size > 0 && size == reader.Remaining
                ? "Length-prefixed modular options." : "Unsupported modular-options nominal size.");
        if (reader.Byte() != 12) throw new PeerProtocolException("Unsupported normal-options version.");
        var (tag, body) = reader.Frame();
        if (tag != 0 || body.Byte() != 1) throw new PeerProtocolException("Unsupported normal-options frame or game mode.");
        if (body.Byte() != 0) throw new PeerProtocolException("Unsupported special game mode.");
        var preset = body.Byte();
        if (preset is not (0 or 1 or 2 or 100)) throw new PeerProtocolException("Unknown rules preset.");
        var maxPlayers = body.Byte();
        if (maxPlayers is < 1 or > ProtocolProfile.MaxClients) throw new PeerProtocolException("Invalid maximum players.");
        var keywords = body.UInt32();
        if ((keywords & ~0x7ffffu) != 0) throw new PeerProtocolException("Unknown language keyword bits.");
        var map = body.Byte();
        if (map > 5) throw new PeerProtocolException("Unknown normal map.");
        var speed = BoundedFloat(body, 0.01f, 10f);
        var crewLight = BoundedFloat(body, 0f, 10f);
        var impostorLight = BoundedFloat(body, 0f, 10f);
        var killCooldown = BoundedFloat(body, 0f, 600f);
        var common = BoundedByte(body, 64);
        var longTasks = BoundedByte(body, 64);
        var shortTasks = BoundedByte(body, 64);
        if (common + longTasks + shortTasks > 64) throw new PeerProtocolException("Lobby task-count limit.");
        var meetings = BoundedInt(body, 100);
        var impostors = BoundedByte(body, maxPlayers);
        if (impostors == 0) throw new PeerProtocolException("Invalid impostor count.");
        var killDistance = BoundedByte(body, 2);
        var discussion = BoundedInt(body, 3600);
        var voting = BoundedInt(body, 3600);
        var defaults = body.Bool();
        var cooldown = body.Byte();
        var confirm = body.Bool();
        var visual = body.Bool();
        var anonymous = body.Bool();
        var taskBar = BoundedByte(body, 2);
        var gameTags = BoundedByte(body, 3);
        var count = body.PackedInt32();
        if (count is < 0 or > 11) throw new PeerProtocolException("Role-options count limit.");
        var roles = new List<RoleLobbyOptions>();
        var ids = new HashSet<ushort>();
        for (var index = 0; index < count; index++)
        {
            var role = body.UInt16(); // Known positive int16 role IDs; all other bit patterns rejected.
            if (!ids.Add(role)) throw new PeerProtocolException("Repeated role-options entry.");
            var maximum = BoundedByte(body, maxPlayers);
            var chance = BoundedByte(body, 100);
            var (roleTag, payload) = body.Frame();
            if (roleTag != 0) throw new PeerProtocolException("Unsupported role-options frame.");
            byte first;
            byte? second = null, third = null;
            bool? flag = null;
            switch (role)
            {
                case 2: case 3: case 9:
                    first = payload.Byte(); second = payload.Byte(); break;
                case 4:
                    first = payload.Byte(); second = payload.Byte(); flag = payload.Bool(); break;
                case 5:
                    flag = payload.Bool(); first = payload.Byte(); second = payload.Byte(); break;
                case 8:
                    first = payload.Byte(); flag = payload.Bool(); break;
                case 10:
                    first = payload.Byte(); second = payload.Byte(); third = payload.Byte(); break;
                case 12: case 18: case 21:
                    first = payload.Byte(); break;
                case 19:
                    first = BoundedByte(payload, 100); break; // Judge is a byte percentage, not float.
                default:
                    throw new PeerProtocolException("Unsupported role-options ID.");
            }
            payload.End();
            roles.Add(new RoleLobbyOptions(role, maximum, chance, first, second, third, flag));
        }
        body.End();
        return new NormalLobbyOptions(preset, maxPlayers, keywords, map, speed, crewLight, impostorLight,
            killCooldown, common, longTasks, shortTasks, meetings, impostors, killDistance, discussion,
            voting, defaults, cooldown, confirm, visual, anonymous, taskBar, gameTags, roles.ToArray());
    }

    private static byte BoundedByte(WireReader reader, int ceiling)
    {
        var value = reader.Byte();
        if (value > ceiling) throw new PeerProtocolException("Lobby byte field outside bounded profile.");
        return value;
    }
    private static int BoundedInt(WireReader reader, int ceiling)
    {
        var value = reader.Int32();
        if (value < 0 || value > ceiling) throw new PeerProtocolException("Lobby integer field outside bounded profile.");
        return value;
    }
    private static float BoundedFloat(WireReader reader, float minimum, float maximum)
    {
        var value = reader.Single();
        if (!float.IsFinite(value) || value < minimum || value > maximum)
            throw new PeerProtocolException("Lobby float field outside bounded profile.");
        return value;
    }
}
