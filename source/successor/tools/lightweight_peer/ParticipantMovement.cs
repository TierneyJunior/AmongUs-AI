using System.Collections.ObjectModel;

namespace EHR.LightweightPeer;

/// <summary>
/// Reducer-derived structural ownership of the assigned self's complete prefab-4 group.
/// This is neither ActorEpoch nor permission to move. Info owner never supplies authority.
/// </summary>
public sealed class ParticipantControlBinding
{
    internal ParticipantControlBinding(RoundEpoch round, long generation, int selfClientId,
        byte playerId, uint controlNetId, uint physicsNetId, uint transformNetId, uint infoNetId,
        OfflineOwnMotionObservation motion, BootstrapEpoch bootstrapLease)
    {
        Round = round;
        Generation = generation;
        SelfClientId = selfClientId;
        PlayerId = playerId;
        ControlNetId = controlNetId;
        PhysicsNetId = physicsNetId;
        TransformNetId = transformNetId;
        InfoNetId = infoNetId;
        Motion = motion;
        BootstrapLease = bootstrapLease;
    }

    public RoundEpoch Round { get; }
    public long Generation { get; }
    public int SelfClientId { get; }
    public byte PlayerId { get; }
    public uint ControlNetId { get; }
    public uint PhysicsNetId { get; }
    public uint TransformNetId { get; }
    public uint InfoNetId { get; }
    public ushort Sequence => Motion.Sequence;
    public long MotionRevision => Motion.Revision;
    public OfflineOwnMotionObservation Motion { get; }
    public bool StructuralOwnershipOnly => true;
    internal BootstrapEpoch BootstrapLease { get; }
}

/// <summary>Bounded direction intent, never a destination, speed or permission claim.</summary>
public sealed class ParticipantMovementInput
{
    public ParticipantMovementInput(float directionX, float directionY, int durationMilliseconds)
    {
        if (!float.IsFinite(directionX) || directionX is < -1f or > 1f)
            throw new ArgumentOutOfRangeException(nameof(directionX));
        if (!float.IsFinite(directionY) || directionY is < -1f or > 1f
            || (double)directionX * directionX + (double)directionY * directionY > 1d)
            throw new ArgumentOutOfRangeException(nameof(directionY), "Direction magnitude must not exceed one.");
        if (durationMilliseconds is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(durationMilliseconds));
        DirectionX = directionX;
        DirectionY = directionY;
        DurationMilliseconds = durationMilliseconds;
    }

    public float DirectionX { get; }
    public float DirectionY { get; }
    public int DurationMilliseconds { get; }
}

/// <summary>Facts which the current source-derived receive path does not establish.</summary>
public enum ParticipantMovementMissingPredicate
{
    own_control_binding,
    original_bootstrap,
    native_initialization,
    ordinary_mobility,
    meeting_inactive,
    vent_inactive,
    physics_speed,
    collision_geometry,
    fresh_motion
}

/// <summary>Honest admission result. Even a zero direction requires the missing native predicates.</summary>
public sealed class ParticipantMovementAssessment
{
    internal ParticipantMovementAssessment(ParticipantMovementInput input, ParticipantControlBinding? binding,
        IEnumerable<ParticipantMovementMissingPredicate> missingPredicates)
    {
        Input = input;
        Binding = binding;
        MissingPredicates = Array.AsReadOnly(missingPredicates.ToArray());
    }

    public ParticipantMovementInput Input { get; }
    public ParticipantControlBinding? Binding { get; }
    public ReadOnlyCollection<ParticipantMovementMissingPredicate> MissingPredicates { get; }
    public bool Available => false;
    public string UnavailableReason => "No source-backed native movement permission/integration producer: "
        + string.Join(", ", MissingPredicates) + ". Raw GeneralOptions speed is not native physics speed; "
        + "received coordinates and returned Ready do not establish movement permission.";
}

/// <summary>
/// Reserved typed writer boundary. No instance producer exists until native permission and
/// physics integration have source-backed implementations. No fixture or caller-supplied
/// proof flags can create this type; it exposes no raw destination setter or factory.
/// </summary>
public sealed class ParticipantMovementPlan
{
    // Intentionally unreachable: no public, internal or test-only factory. A future producer
    // must establish native predicates, integrate bounded input and preserve this exact binding.
    private ParticipantMovementPlan(ParticipantControlBinding binding, ParticipantMovementInput input,
        float x, float y)
    {
        Binding = binding;
        Input = input;
        X = x;
        Y = y;
    }
    internal string PermissionEpoch { get; } = Guid.NewGuid().ToString("D");
    internal ParticipantControlBinding Binding { get; }
    internal ParticipantMovementInput Input { get; }
    internal ushort BaseSequence => Binding.Sequence;
    internal float X { get; }
    internal float Y { get; }
}
