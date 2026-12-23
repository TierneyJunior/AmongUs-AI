namespace EHR.LightweightPeer;

public enum OfflineOwnVentEventKind { EnterReceived, ExitReceived, BootReceived }

/// <summary>Raw received vent RPC. VentId is not validated map geometry or a legal destination.</summary>
public sealed record OfflineOwnVentObservation(OfflineOwnVentEventKind Kind, int VentId,
    long DeliveryOrdinal, long? ReceivedAtMilliseconds);

/// <summary>Received climb request. SequenceId is a raw byte, not proof of ordering or completion.</summary>
public sealed record OfflineOwnLadderObservation(byte LadderId, byte SequenceId,
    long DeliveryOrdinal, long? ReceivedAtMilliseconds);

/// <summary>
/// Own-only receipt history, not native traversal state. Enter/exit/boot/climb RPC receipts do
/// not prove animations completed, current occupancy, ordinary mobility or action permission.
/// Missing events and both native state booleans remain unknown, including after lifecycle reset.
/// </summary>
public sealed class OfflineOwnTraversalObservation
{
    public static OfflineOwnTraversalObservation Unknown { get; } = new(null, null);
    internal OfflineOwnTraversalObservation(OfflineOwnVentObservation? vent, OfflineOwnLadderObservation? ladder)
    {
        Vent = vent;
        Ladder = ladder;
    }
    public OfflineOwnVentObservation? Vent { get; }
    public OfflineOwnLadderObservation? Ladder { get; }
    public long Revision => Math.Max(Vent?.DeliveryOrdinal ?? 0, Ladder?.DeliveryOrdinal ?? 0);
    public bool? InVent => null;
    public bool? OnLadder => null;
    public bool ObservationOnly => true;
    public bool OrdinaryMobilityAvailable => false;
}
