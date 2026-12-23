namespace EHR.LightweightPeer;

public enum OfflineMeetingReceiptKind
{
    Unknown, StartReceived, SpawnReceived, VotingCompleteReceived, CloseReceived, DespawnReceived
}

/// <summary>
/// Public meeting lifecycle receipt only. No reporter, target, vote, exile, role or result
/// is retained. Neither Close nor Despawn establishes native mobility or current HUD state.
/// </summary>
public sealed class OfflineMeetingObservation
{
    public static OfflineMeetingObservation Unknown { get; } = new(OfflineMeetingReceiptKind.Unknown, null, 0, null);
    internal OfflineMeetingObservation(OfflineMeetingReceiptKind kind, uint? meetingNetId,
        long revision, long? receivedAtMilliseconds)
    {
        Kind = kind;
        MeetingNetId = meetingNetId;
        Revision = revision;
        ReceivedAtMilliseconds = receivedAtMilliseconds;
    }
    public OfflineMeetingReceiptKind Kind { get; }
    public uint? MeetingNetId { get; }
    public long Revision { get; }
    public long? ReceivedAtMilliseconds { get; }
    public bool? InMeeting => null;
    public bool ObservationOnly => true;
    public bool OrdinaryMobilityAvailable => false;
}
