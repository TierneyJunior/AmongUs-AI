using System.Buffers.Binary;
using System.Text;

namespace EHR.LightweightPeer;

public sealed class PeerProtocolException : Exception
{
    public PeerProtocolException(string message) : base(message) { }
}

// Original bounded implementation of the documented Hazel message body format.
// No socket, transport reliability, authentication or Unity implementation lives here.
internal sealed class WireReader
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly ReadOnlyMemory<byte> data;
    private int position;

    public WireReader(ReadOnlyMemory<byte> data) { this.data = data; }
    public int Remaining => data.Length - position;

    private ReadOnlySpan<byte> Take(int count)
    {
        if (count < 0 || count > Remaining) throw new PeerProtocolException("Truncated field.");
        var result = data.Span.Slice(position, count);
        position += count;
        return result;
    }

    public byte Byte() => Take(1)[0];
    public float Single() => BitConverter.Int32BitsToSingle(Int32());
    public bool Bool()
    {
        var value = Byte();
        if (value > 1) throw new PeerProtocolException("Noncanonical boolean.");
        return value == 1;
    }
    public ushort UInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
    public uint UInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    public int Int32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
    public ulong UInt64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));

    public uint PackedUInt32()
    {
        uint value = 0;
        for (var index = 0; index < 5; index++)
        {
            var current = Byte();
            if (index == 4 && (current & 0xf0) != 0)
                throw new PeerProtocolException("Packed integer overflow.");
            value |= (uint)(current & 0x7f) << (index * 7);
            if ((current & 0x80) == 0)
            {
                if (index > 0 && current == 0)
                    throw new PeerProtocolException("Noncanonical packed integer.");
                return value;
            }
        }
        throw new PeerProtocolException("Unterminated packed integer.");
    }

    public int PackedInt32() => unchecked((int)PackedUInt32());

    public string String(int maxBytes)
    {
        var count = PackedUInt32();
        if (count > maxBytes) throw new PeerProtocolException("String exceeds byte limit.");
        try { return StrictUtf8.GetString(Take((int)count)); }
        catch (DecoderFallbackException) { throw new PeerProtocolException("Invalid UTF-8."); }
    }

    // Validate a bounded received string without allocating/retaining its text.
    public void DiscardString(int maxBytes) => DiscardAndCompare(maxBytes, default);

    public bool DiscardAndCompare(int maxBytes, ReadOnlySpan<byte> expected)
    {
        var count = PackedUInt32();
        if (count > maxBytes) throw new PeerProtocolException("String exceeds byte limit.");
        var bytes = Take((int)count);
        try { _ = StrictUtf8.GetCharCount(bytes); }
        catch (DecoderFallbackException) { throw new PeerProtocolException("Invalid UTF-8."); }
        return !expected.IsEmpty && bytes.SequenceEqual(expected);
    }

    public (byte Tag, WireReader Body) Frame()
    {
        var length = UInt16();
        var tag = Byte();
        if (length > Remaining) throw new PeerProtocolException("Truncated message frame.");
        var body = data.Slice(position, length);
        position += length;
        return (tag, new WireReader(body));
    }

    public byte[] Rest(int maxBytes)
    {
        if (Remaining > maxBytes) throw new PeerProtocolException("Payload exceeds byte limit.");
        return Take(Remaining).ToArray();
    }

    public void End()
    {
        if (Remaining != 0) throw new PeerProtocolException("Unexpected trailing bytes.");
    }
}

internal sealed class WireWriter
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly List<byte> data = new();

    private void Add(ReadOnlySpan<byte> bytes)
    {
        if (data.Count + bytes.Length > ProtocolProfile.MaxMessageBytes)
            throw new PeerProtocolException("Message exceeds byte limit.");
        foreach (var value in bytes) data.Add(value);
    }

    public void Byte(byte value) { Span<byte> bytes = stackalloc byte[1]; bytes[0] = value; Add(bytes); }
    public void UInt16(ushort value) { Span<byte> bytes = stackalloc byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(bytes, value); Add(bytes); }
    public void UInt32(uint value) { Span<byte> bytes = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(bytes, value); Add(bytes); }
    public void Int32(int value) { Span<byte> bytes = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(bytes, value); Add(bytes); }
    public void UInt64(ulong value) { Span<byte> bytes = stackalloc byte[8]; BinaryPrimitives.WriteUInt64LittleEndian(bytes, value); Add(bytes); }
    public void Bytes(ReadOnlySpan<byte> value) => Add(value);

    public void PackedUInt32(uint value)
    {
        do
        {
            var current = (byte)(value & 0x7f);
            value >>= 7;
            Byte((byte)(current | (value != 0 ? 0x80 : 0)));
        } while (value != 0);
    }

    public void PackedInt32(int value) => PackedUInt32(unchecked((uint)value));

    public void String(string value, int maxBytes)
    {
        ArgumentNullException.ThrowIfNull(value);
        byte[] bytes;
        try
        {
            if (value.Length > maxBytes || StrictUtf8.GetByteCount(value) > maxBytes)
                throw new PeerProtocolException("String exceeds byte limit.");
            bytes = StrictUtf8.GetBytes(value);
        }
        catch (EncoderFallbackException) { throw new PeerProtocolException("Invalid UTF-16 input."); }
        if (bytes.Length > maxBytes) throw new PeerProtocolException("String exceeds byte limit.");
        PackedUInt32((uint)bytes.Length);
        Add(bytes);
    }

    public void Frame(byte tag, Action<WireWriter> fill)
    {
        var body = new WireWriter();
        fill(body);
        var bytes = body.ToArray();
        if (bytes.Length > ushort.MaxValue) throw new PeerProtocolException("Frame length overflow.");
        UInt16((ushort)bytes.Length);
        Byte(tag);
        Add(bytes);
    }

    public byte[] ToArray() => data.ToArray();
}
