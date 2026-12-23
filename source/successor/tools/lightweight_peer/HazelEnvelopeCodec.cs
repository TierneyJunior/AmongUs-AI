using System.Buffers.Binary;

namespace EHR.LightweightPeer;

public sealed record OfflineHelloIdentity(string PlayerName, string PlatformName, uint Language, byte ChatMode, int CrossplayFlags);
public enum HazelEnvelopeKind : byte { Unreliable = 0, Reliable = 1, Hello = 8, Disconnect = 9, Acknowledgement = 10, Ping = 12 }
public sealed record HazelEnvelope(HazelEnvelopeKind Kind, ushort? Nonce, byte[] Body);

/// <summary>
/// Buffer-only inspection of the pinned Hazel UDP envelope. No timers, sockets, retry, fragment
/// reassembly, peer authentication or connection result is implemented by this codec.
/// </summary>
public static class HazelEnvelopeCodec
{
    public static byte[] HelloBody(OfflineHelloIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (string.IsNullOrWhiteSpace(identity.PlayerName) || string.IsNullOrWhiteSpace(identity.PlatformName))
            throw new PeerProtocolException("Explicit nonempty offline fixture identity is required.");
        if (identity.ChatMode is not (1 or 2)) throw new PeerProtocolException("Unsupported chat mode.");
        var writer = new WireWriter();
        writer.Int32(ProtocolProfile.WireGameVersion);
        writer.String(identity.PlayerName, 32);
        writer.UInt32(0); // lastNonceReceived in the inspected private-server handshake.
        writer.UInt32(identity.Language);
        writer.Byte(identity.ChatMode);
        writer.Frame(2, platform => platform.String(identity.PlatformName, 64)); // StandaloneSteam.
        writer.Int32(identity.CrossplayFlags);
        writer.Byte(0);
        return writer.ToArray();
    }

    public static byte[] Hello(ushort nonce, OfflineHelloIdentity identity)
    {
        var applicationBody = HelloBody(identity);
        var body = new byte[applicationBody.Length + 1];
        // Hazel SendHello contributes this version byte. Do not add it twice in a future adapter.
        body[0] = 0;
        applicationBody.CopyTo(body, 1);
        return WithNonce(HazelEnvelopeKind.Hello, nonce, body);
    }

    public static byte[] Reliable(ushort nonce, ReadOnlySpan<byte> framedMessages) =>
        WithNonce(HazelEnvelopeKind.Reliable, nonce, framedMessages);

    public static byte[] Acknowledge(ushort nonce, byte receivedPreviousMask) =>
        WithNonce(HazelEnvelopeKind.Acknowledgement, nonce, new[] { receivedPreviousMask });

    public static byte[] Disconnect() => new byte[] { 9 };

    private static byte[] WithNonce(HazelEnvelopeKind kind, ushort nonce, ReadOnlySpan<byte> body)
    {
        if (body.Length == 0 || body.Length > ProtocolProfile.MaxMessageBytes - 3)
            throw new PeerProtocolException("Invalid datagram body size.");
        var result = new byte[body.Length + 3];
        result[0] = (byte)kind;
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(1, 2), nonce);
        body.CopyTo(result.AsSpan(3));
        return result;
    }

    public static HazelEnvelope Decode(ReadOnlySpan<byte> datagram)
    {
        if (datagram.Length == 0 || datagram.Length > ProtocolProfile.MaxMessageBytes)
            throw new PeerProtocolException("Invalid datagram size.");
        var kind = (HazelEnvelopeKind)datagram[0];
        if (kind == HazelEnvelopeKind.Disconnect)
        {
            // Bare disconnect is the only admitted form in this bounded slice.
            if (datagram.Length != 1) throw new PeerProtocolException("Disconnect reason payload is not supported.");
            return new HazelEnvelope(kind, null, Array.Empty<byte>());
        }
        if (kind == HazelEnvelopeKind.Unreliable)
        {
            if (datagram.Length == 1) throw new PeerProtocolException("Empty unreliable datagram.");
            return new HazelEnvelope(kind, null, datagram[1..].ToArray());
        }
        if (kind is not (HazelEnvelopeKind.Reliable or HazelEnvelopeKind.Hello or HazelEnvelopeKind.Acknowledgement or HazelEnvelopeKind.Ping))
            throw new PeerProtocolException("Unsupported Hazel datagram kind (including fragments).");
        if (datagram.Length < 3) throw new PeerProtocolException("Truncated transport nonce.");
        var nonce = BinaryPrimitives.ReadUInt16BigEndian(datagram.Slice(1, 2));
        var body = datagram[3..];
        if (kind == HazelEnvelopeKind.Ping && body.Length != 0 ||
            kind == HazelEnvelopeKind.Acknowledgement && body.Length > 1 ||
            kind == HazelEnvelopeKind.Reliable && body.Length == 0 ||
            kind == HazelEnvelopeKind.Hello && (body.Length < 2 || body[0] != 0))
            throw new PeerProtocolException("Invalid Hazel envelope body.");
        return new HazelEnvelope(kind, nonce, body.ToArray());
    }
}
