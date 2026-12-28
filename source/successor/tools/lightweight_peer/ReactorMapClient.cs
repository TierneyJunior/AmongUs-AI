namespace EHR.LightweightPeer;

public static partial class PeerCodec
{
    // Local, in-process map components with a separate wire consumer per seat.
    // Only a live Unity-side registration can create one. The host still
    // validates every scene. Never guess installed versions, append unknown
    // plugins, or silently consume arbitrary bytes after a vanilla spawn.
    internal sealed class ReactorMapClient
    {
        private const ulong Header = 0x72656163746f7202UL; // Reactor v3
        private readonly byte[] declaration, reply;
        private readonly uint level, submarineId;
        internal bool HasSubmerged { get; }
        private (Guid Map, Guid Lobby)? pending;
        private long receivedAt;
        internal bool HasLevel => level != 0;
        internal bool Accepted { get; private set; }

        private static void Require(bool valid)
        {
            if (!valid) throw new PeerProtocolException("map-registration");
        }

        internal ReactorMapClient(byte[] client, byte[] server)
        {
            if (client is not { Length: >= 9 and <= 512 } || server is not { Length: >= 9 and <= 96 })
                throw new PeerProtocolException("map-registration");
            declaration = (byte[])client.Clone();
            reply = (byte[])server.Clone();
            var c = new WireReader(declaration);
            Require(c.UInt64() == Header);
            int count = c.PackedInt32();
            Require(count is >= 1 and <= 3);
            var seen = new HashSet<string>();
            uint index = 0;
            for (int i = 0; i < count; i++)
            {
                string key = c.String(48);
                // Development packages can carry a full source revision
                // as SemVer build metadata. Keep it intact for Reactor.
                string version = c.String(96);
                ushort flags = c.UInt16();
                Require(seen.Add(key) && TextVersion(version));
                bool required = (flags & 1) != 0;
                if (required) index++;
                switch (key)
                {
                    case "gg.reactor.api": Require(i == 0 && flags == 0); break;
                    case "com.DigiWorm.LevelImposter":
                        Require(flags == 1 && c.String(40) == "LevelImposter");
                        level = index;
                        break;
                    case "Submerged":
                        Require(flags <= 1 && (!required || c.String(40) == "Submerged"));
                        HasSubmerged = true;
                        submarineId = required ? index : 0;
                        break;
                    default: throw new PeerProtocolException("map-module");
                }
            }
            Require(seen.Contains("gg.reactor.api"));
            c.End();
            var s = new WireReader(reply);
            Require(s.UInt64() == Header && s.String(16) == "Among Us" &&
                TextVersion(s.String(40)) && s.PackedInt32() == 0);
            s.End();
        }

        private static bool TextVersion(string value) => value.Length > 0 &&
            char.IsAsciiDigit(value[0]) && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '+' or '-' or '_');

        internal bool Same(byte[] client, byte[] server) =>
            declaration.AsSpan().SequenceEqual(client) && reply.AsSpan().SequenceEqual(server);

        internal byte[] Connect(byte[] localHello) => [..localHello, ..declaration];

        internal byte[] Scene(int code, int client)
        {
            RequireClient(client);
            return GameData(code, 6, body =>
            {
                body.PackedInt32(client);
                body.String(ProtocolProfile.OnlineScene, 32);
                body.Bytes(declaration);
            });
        }

        internal void OnSpawn(WireReader data, bool own)
        {
            if (!own && data.Remaining == 0) return;
            Require(data.Remaining == reply.Length && data.Rest(96).AsSpan().SequenceEqual(reply));
            if (own) Accepted = true;
        }

        internal void WriteAvailability(WireWriter payload, bool loaded)
        {
            Require(Accepted && HasSubmerged);
            // Submerged's SetCustomData reports only whether this local
            // installation loaded its shared map, including a load failure.
            payload.PackedUInt32(submarineId);
            if (submarineId == 0) payload.String("Submerged", 48);
            payload.PackedUInt32(210);
            payload.Frame(0, data => data.Byte(loaded ? (byte)1 : (byte)0));
        }

        // Both the spawn picker and the ghost HUD send this request. Only
        // the selector also acknowledges a choice via the spawn system.
        internal void WriteFloorRequest(WireWriter payload, bool upper, int sequence)
        {
            Require(Accepted && HasSubmerged && sequence > 0);
            payload.PackedUInt32(submarineId);
            if (submarineId == 0) payload.String("Submerged", 48);
            payload.PackedUInt32(211);
            payload.Frame(0, data =>
            {
                data.Byte(upper ? (byte)1 : (byte)0);
                data.PackedInt32(sequence);
            });
        }

        // Submerged invokes this parameterless event on the local player's
        // own control. No other player ID or target can be specified.
        internal void WriteOxygenExpiry(WireWriter payload)
        {
            Require(Accepted && HasSubmerged);
            payload.PackedUInt32(submarineId);
            if (submarineId == 0) payload.String("Submerged", 48);
            payload.PackedUInt32(214);
            payload.Frame(0, _ => { });
        }

        internal void OnHostMap(WireReader payload, long now)
        {
            // Reactor uses the ordered required-module index. Configuration
            // is only meaningful on the host's own lobby character.
            if (!HasLevel || payload.PackedUInt32() != level || payload.PackedUInt32() != 92) return;
            var (tag, body) = payload.Frame();
            Require(tag == 0 && body.Remaining == 33);
            payload.End();
            byte[] bytes = body.Rest(33);
            Require(bytes[32] <= 1);
            pending = (new Guid(bytes.AsSpan(0, 16)), new Guid(bytes.AsSpan(16, 16)));
            receivedAt = now;
        }

        internal bool Ready(int map, Guid loaded, Guid lobby, long now)
        {
            if (pending is { } target)
            {
                if (target != (loaded, lobby))
                {
                    if (now - receivedAt > 2500) throw new PeerProtocolException("level-unavailable");
                    return false;
                }
                pending = null;
            }
            return !HasLevel || map != 7 || loaded != Guid.Empty;
        }
    }
}
