namespace EHR.LightweightPeer;

/// <summary>A buffered payload, NOT a receipt of sending, connection, acknowledgement, or game success.</summary>
public sealed class BufferedPeerMessage
{
    private readonly byte[] payload;
    public SessionEpoch Epoch { get; }
    public DeliveryKind Delivery { get; }
    public byte[] CopyPayload() => (byte[])payload.Clone();

    public BufferedPeerMessage(SessionEpoch epoch, DeliveryKind delivery, ReadOnlySpan<byte> payload)
    {
        if (payload.Length == 0 || payload.Length > ProtocolProfile.MaxMessageBytes)
            throw new PeerProtocolException("Invalid buffered payload size.");
        Epoch = epoch;
        Delivery = delivery;
        this.payload = payload.ToArray();
    }
}

/// <summary>
/// Injectable offline buffer contract. Implementations must perform no I/O. This is not a Hazel adapter.
/// An actual network adapter is intentionally absent and requires a separately reviewed implementation.
/// </summary>
public interface IOfflinePeerBuffer
{
    bool TryEnqueue(BufferedPeerMessage message);
    void Clear();
}

public sealed class MemoryPeerBuffer : IOfflinePeerBuffer
{
    private readonly Queue<BufferedPeerMessage> messages = new();
    public int Count => messages.Count;

    public bool TryEnqueue(BufferedPeerMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (messages.Count >= ProtocolProfile.MaxQueuedMessages) return false;
        messages.Enqueue(message);
        return true;
    }

    public BufferedPeerMessage? Dequeue() => messages.Count == 0 ? null : messages.Dequeue();
    public void Clear() => messages.Clear();
}
