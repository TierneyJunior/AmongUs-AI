namespace EHR.LightweightPeer;

/// <summary>The single inspected base-game/private-server wire profile, not an EHR compatibility claim.</summary>
public static class ProtocolProfile
{
    public const string ImpostorRevision = "703915f06fcfd17bc8804d36dd67655671a66cf2";
    public const string HazelRevision = "afbf4e4330275c18caf4af688b8f9336c756331e";
    public const int WireGameVersion = 50_665_250; // Constants.GetBroadcastVersion() in Local, PC 19.1s / build 7784.
    public const int MaxMessageBytes = 32 * 1024;
    public const int MaxEvents = 128;
    public const int MaxClients = 32;
    public const int MaxComponents = 16;
    public const int MaxObjects = 256;
    public const int MaxComponentBytes = 4096;
    public const int MaxQueuedMessages = 64;
    public const string OnlineScene = "OnlineGame";

    // Deliberate absence of an EHR-online (+25), official authentication, or unknown-profile mode.
    public const bool SupportsEhrCustomRpc = false;
    public const bool SupportsLiveConnections = false;
}

/// <summary>Immutable constructor selection for synthetic receive-only fixtures. Neither value enables live EHR.</summary>
public enum OfflineObservationMode { BaseOnly, Ehr803OwnPrimaryRole }

/// <summary>
/// Observation-only own primary numeric role, not full role/add-on state or permission to act.
/// Actor and assignment ordinal are local fences, not wire identity or authentication.
/// </summary>
public sealed record OfflineOwnPrimaryRoleObservation(
    ActorEpoch Actor, uint ControlNetId, byte PlayerId, int PrimaryRoleId, long AssignmentDeliveryOrdinal)
{
    public bool ObservationOnly => true;
}

public enum PeerPhase { Disconnected, AwaitingJoinedGame, Joined, SceneBuffered, StartNotified, ReadyBuffered, Removed, Ended, AwaitingReturn, WaitingForHost }
public enum DeliveryKind { Reliable, Unreliable }

/// <summary>Opaque local epoch. It is not a remote identity or authentication token.</summary>
public readonly record struct SessionEpoch(long Value);

/// <summary>Local session/start-notification fence, absent from wire packets and never authentication.</summary>
public readonly record struct RoundEpoch(SessionEpoch Session, long Sequence);

/// <summary>Local actor-output fence; not a wire identity, authorization or proof of playability.</summary>
public readonly record struct ActorEpoch(RoundEpoch Round, long Generation);

public sealed record PeerSnapshot(
    SessionEpoch Epoch,
    PeerPhase Phase,
    int? ClientId,
    int? HostId,
    int? GameCode,
    uint? OwnedPlayerNetId,
    uint? OwnedTransformNetId,
    long LastDeliverySequence,
    int ObjectCount,
    bool Faulted)
{
    // Counts accepted start notifications, not proven live game starts.
    public long RoundSequence { get; init; }
    public RoundEpoch Round => new(Epoch, RoundSequence);
    public long OwnershipGeneration { get; init; }
    public ActorEpoch Actor => new(Round, OwnershipGeneration);
    public byte? LastEndReason { get; init; }
    public bool? LastEndShowAd { get; init; }
    // Identity/binding fields are last-known diagnostics after a fault, never usable admission.
    public bool AdmissionAvailable => !Faulted && ClientId.HasValue && Phase is
        (PeerPhase.Joined or PeerPhase.SceneBuffered or PeerPhase.StartNotified or PeerPhase.ReadyBuffered);
}

/// <summary>Structural offline observations only; deliberately excludes settings, votes and policy inputs.</summary>
public sealed record OfflineLobbyDiagnostics(int MemberCount, int GlobalObjectCount, bool NormalOptionsObserved, bool VotePayloadObserved);
