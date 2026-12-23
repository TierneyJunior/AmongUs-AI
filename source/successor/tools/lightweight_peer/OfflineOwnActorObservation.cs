using System.Collections.ObjectModel;

namespace EHR.LightweightPeer;

/// <summary>Unknown gameplay knowledge is unavailable, never inferred from a received own field.</summary>
public enum OfflineKnowledgeAvailability { Unavailable }

/// <summary>
/// Last accepted receive sample only. Quantized values are the inspected wire coordinates;
/// X/Y are their bounded inverse mapping, not interpolated, predicted or collision-checked position.
/// Local outbound fixture writes do not update this observation.
/// </summary>
public enum OfflineMotionObservationKind { TransformData, SnapTo }

public sealed record OfflineOwnMotionObservation(
    ushort Sequence, ushort QuantizedX, ushort QuantizedY, long DeliveryOrdinal)
{
    public long? ReceivedAtMilliseconds { get; init; }
    public long Revision => DeliveryOrdinal;
    public OfflineMotionObservationKind Kind { get; init; } = OfflineMotionObservationKind.TransformData;
    public float X => QuantizedX / (float)ushort.MaxValue * 100f - 50f;
    public float Y => QuantizedY / (float)ushort.MaxValue * 100f - 50f;
}

/// <summary>Opaque own task ID and its received completion bit, not a task type, location or permission.</summary>
public readonly record struct OfflineOwnTaskEntry(uint TaskId, bool Complete);

/// <summary>Defensive immutable copy of one complete own PlayerInfo task list; empty means observed empty.</summary>
public sealed class OfflineOwnTasksObservation
{
    internal OfflineOwnTasksObservation(IEnumerable<OfflineOwnTaskEntry> entries, long deliveryOrdinal)
    {
        Entries = Array.AsReadOnly(entries.ToArray());
        DeliveryOrdinal = deliveryOrdinal;
    }

    public ReadOnlyCollection<OfflineOwnTaskEntry> Entries { get; }
    public long DeliveryOrdinal { get; }
}

/// <summary>
/// Allowlisted, receive-only own actor projection. Compare to the current getter before reuse;
/// retained values are historical, not capabilities. Null subobservations mean unavailable.
/// No local HUD, visible-player, map, action or role-rule authority is implied.
/// </summary>
public sealed record OfflineOwnActorObservation(
    ActorEpoch Actor, uint ControlNetId, uint TransformNetId, uint InfoNetId, byte PlayerId,
    OfflineOwnMotionObservation? Motion, OfflineOwnTasksObservation? Tasks,
    OfflineOwnPrimaryRoleObservation? PrimaryRole)
{
    public OfflineOwnGeneralOptionsObservation? GeneralOptions { get; init; }
    public OfflineOwnTaskAssignmentObservation? TaskAssignment { get; init; }
    public bool ObservationOnly => true;
    public OfflineKnowledgeAvailability Perception => OfflineKnowledgeAvailability.Unavailable;
    public OfflineKnowledgeAvailability ActionPermissions => OfflineKnowledgeAvailability.Unavailable;
    public OfflineKnowledgeAvailability TaskObjectives => OfflineKnowledgeAvailability.Unavailable;
}
