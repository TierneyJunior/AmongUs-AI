namespace EHR.LightweightPeer;

/// <summary>
/// Immutable constructor-only selection for synthetic/offline reduction. The default retains
/// the inspected Impostor server-managed Info owner constraint. Neither value proves native EHR
/// compatibility, authenticates a publisher, or enables a live connection.
/// </summary>
public enum OfflineInfoBindingProfile
{
    StrictImpostorServerManaged,
    Pc19SubjectAssociatedInfoObservation
}

/// <summary>No semantic owner classification or negative-owner mapping has been established.</summary>
public enum InfoOwnerClassification { Unclassified }

/// <summary>Raw enclosing Info owner, not its subject, producer, authenticated sender or authority.</summary>
public sealed record UnclassifiedInfoOwnerProvenance(int RawOwnerId)
{
    public InfoOwnerClassification Classification => InfoOwnerClassification.Unclassified;
    public bool PublisherAuthorityAvailable => false;
}

/// <summary>Local observation freshness only. Deliberately not interchangeable with ActorEpoch.</summary>
public readonly record struct SubjectObservationEpoch(RoundEpoch Round, long Generation);

/// <summary>
/// Separate own-subject receive projection, never an owned actor/action/admission capability.
/// ClientId is the mandatory Info subject, cross-checked with the admitted complete Control group.
/// Retained instances are historical: re-read the current getter before using observations.
/// The optional general-options role is raw receive evidence, not owned-role authority.
/// </summary>
public sealed record OfflineOwnSubjectObservation(
    SubjectObservationEpoch Subject, uint ControlNetId, uint TransformNetId, uint InfoNetId,
    byte PlayerId, int ClientId, UnclassifiedInfoOwnerProvenance InfoOwner,
    OfflineOwnMotionObservation? Motion, OfflineOwnTasksObservation? Tasks)
{
    public OfflineOwnGeneralOptionsObservation? GeneralOptions { get; init; }
    public OfflineOwnTaskAssignmentObservation? TaskAssignment { get; init; }
    public OfflineOwnTraversalObservation Traversal { get; init; } = OfflineOwnTraversalObservation.Unknown;
    public OfflineMeetingObservation Meeting { get; init; } = OfflineMeetingObservation.Unknown;
    public bool ObservationOnly => true;
    public bool PublisherAuthorityAvailable => false;
    public OfflineKnowledgeAvailability Perception => OfflineKnowledgeAvailability.Unavailable;
    public OfflineKnowledgeAvailability ActionPermissions => OfflineKnowledgeAvailability.Unavailable;
    public OfflineKnowledgeAvailability TaskObjectives => OfflineKnowledgeAvailability.Unavailable;
}
