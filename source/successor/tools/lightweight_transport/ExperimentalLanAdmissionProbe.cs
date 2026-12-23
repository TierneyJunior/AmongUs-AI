using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using EHR.LightweightPeer;

[assembly: InternalsVisibleTo("LanAdmissionProbe.Tests")]

namespace EHR.LightweightTransport;

/// <summary>Local-only request. Never serialize this object or include it in diagnostic reports.</summary>
public sealed class LanAdmissionRequest
{
    public LanAdmissionRequest(string address, int port, bool enableExperimental, bool privateTestConfirmed)
        : this(address, port, enableExperimental, privateTestConfirmed, false) { }

    public LanAdmissionRequest(string address, int port, bool enableExperimental, bool privateTestConfirmed,
        bool observeFiveSeconds)
        : this(address, port, enableExperimental, privateTestConfirmed, observeFiveSeconds, false) { }

    public LanAdmissionRequest(string address, int port, bool enableExperimental, bool privateTestConfirmed,
        bool observeFiveSeconds, bool checkBotName, int? walkHostPid = null)
        : this(address, port, enableExperimental, privateTestConfirmed, observeFiveSeconds, checkBotName, walkHostPid, false) { }

    public LanAdmissionRequest(string address, int port, bool enableExperimental, bool privateTestConfirmed,
        bool observeFiveSeconds, bool checkBotName, int? walkHostPid, bool observeHostStart, bool checkBotColor = false,
        bool observeSkeldShip = false)
        : this(address, port, enableExperimental, privateTestConfirmed, observeFiveSeconds, checkBotName,
            walkHostPid, observeHostStart, checkBotColor, observeSkeldShip, false) { }

    public LanAdmissionRequest(string address, int port, bool enableExperimental, bool privateTestConfirmed,
        bool observeFiveSeconds, bool checkBotName, int? walkHostPid, bool observeHostStart, bool checkBotColor,
        bool observeSkeldShip, bool sendLocalReady)
        : this(address, port, enableExperimental, privateTestConfirmed, observeFiveSeconds, checkBotName,
            walkHostPid, observeHostStart, checkBotColor, observeSkeldShip, sendLocalReady, false) { }

    public LanAdmissionRequest(string address, int port, bool enableExperimental, bool privateTestConfirmed,
        bool observeFiveSeconds, bool checkBotName, int? walkHostPid, bool observeHostStart, bool checkBotColor,
        bool observeSkeldShip, bool sendLocalReady, bool observeAfterReady)
        : this(address, port, enableExperimental, privateTestConfirmed, observeFiveSeconds, checkBotName,
            walkHostPid, observeHostStart, checkBotColor, observeSkeldShip, sendLocalReady, observeAfterReady, null) { }

    public LanAdmissionRequest(string address, int port, bool enableExperimental, bool privateTestConfirmed,
        bool observeFiveSeconds, bool checkBotName, int? walkHostPid, bool observeHostStart, bool checkBotColor,
        bool observeSkeldShip, bool sendLocalReady, bool observeAfterReady, int? compareSkeldPid)
        : this(address, port, enableExperimental, privateTestConfirmed, observeFiveSeconds, checkBotName,
            walkHostPid, observeHostStart, checkBotColor, observeSkeldShip, sendLocalReady, observeAfterReady, compareSkeldPid, null) { }

    public LanAdmissionRequest(string address, int port, bool enableExperimental, bool privateTestConfirmed,
        bool observeFiveSeconds, bool checkBotName, int? walkHostPid, bool observeHostStart, bool checkBotColor,
        bool observeSkeldShip, bool sendLocalReady, bool observeAfterReady, int? compareSkeldPid, int? stepSkeldPid)
    {
        StepSkeldPid = stepSkeldPid;
        CompareSkeldPid = compareSkeldPid;
        ObserveAfterReady = observeAfterReady;
        SendLocalReady = sendLocalReady;
        ObserveSkeldShip = observeSkeldShip;
        CheckBotColor = checkBotColor;
        ObserveHostStart = observeHostStart;
        WalkHostPid = walkHostPid;
        CheckBotName = checkBotName;
        ObserveFiveSeconds = observeFiveSeconds;
        Address = address;
        Port = port;
        EnableExperimental = enableExperimental;
        PrivateTestConfirmed = privateTestConfirmed;
    }
    public string Address { get; }
    public int Port { get; }
    public bool EnableExperimental { get; }
    public bool PrivateTestConfirmed { get; }
    public bool ObserveFiveSeconds { get; }
    public bool CheckBotName { get; }
    public int? WalkHostPid { get; }
    public bool ObserveHostStart { get; }
    public bool CheckBotColor { get; }
    public bool ObserveSkeldShip { get; }
    public bool SendLocalReady { get; }
    public bool ObserveAfterReady { get; }
    public int? CompareSkeldPid { get; }
    public int? StepSkeldPid { get; }
    public override string ToString() => "Experimental LAN request (connection details omitted)";
}

/// <summary>Source-backed experimental candidate, NOT a verified native-LAN compatibility profile.</summary>
public static class LanAdmissionProfile
{
    // SkeldJS 7133436e... packages/lan/lib/events/FoundGame.ts; not live native evidence.
    public const int GameCode = 32;
    // Impostor 703915f... CompatibilityManager: PC 19.0, 2026-09-29, build 7489.
    public const int WireGameVersion = ProtocolProfile.WireGameVersion;
    public const bool GameplayEnabled = false;
}

// Offline cross-check only. One stream per guest in admission order, with
// JoinedGame followed by one JoinGame for each later guest. The caller must
// independently verify transport lifetime and human occupancy. No IDs escape.
internal static class LocalLobbyReceipts
{
    internal static bool Agree(int seats, int requested, ReadOnlyMemory<byte>[][] streams)
    {
        if (seats is < 2 or > ProtocolProfile.MaxClients || requested < 1 || requested >= seats
            || streams.Length != requested) return false;
        try
        {
            var expected = new HashSet<int>();
            var assigned = new int[requested];
            int host = 0;
            for (int i = 0; i < requested; ++i)
            {
                if (streams[i] is not { } stream || stream.Length != requested - i) return false;
                var join = PeerCodec.ReadLocalRosterReceipt(stream[0], LanAdmissionProfile.GameCode, i + 1);
                if (i == 0) expected.Add(host = join.HostId);
                if (join.HostId != host || !expected.SetEquals(join.Clients) || !expected.Add(join.ClientId))
                    return false;
                assigned[i] = join.ClientId;
            }
            for (int i = 0; i < requested; ++i)
                for (int j = i + 1; j < requested; ++j)
                {
                    var arrival = PeerCodec.ReadLocalArrival(streams[i][j - i]);
                    if (arrival.GameCode != LanAdmissionProfile.GameCode || arrival.HostId != host
                        || arrival.ClientId != assigned[j]) return false;
                }
            return true;
        }
        catch (PeerProtocolException) { return false; }
    }
}

public enum LanAdmissionOutcome
{
    OptInRequired, InvalidTarget, Cancelled, ConnectFailed, ConnectTimeout, AdmissionTimeout,
    UnsupportedResponse, TransportLost, SendFailed, UnexpectedStart, OwnedBindingObserved, BindingChanged,
    BotNameUnconfirmed, WalkUnconfirmed, HostStartObserved, HostStartMissing, BotColorUnconfirmed,
    SkeldShipObserved, SkeldShipMissing, LocalReadyReturned, LocalReadyWindowCompleted
}

/// <summary>Cause of an unsupported response, without peer details or message content.</summary>
public enum LanResponseIssue
{
    None, InvalidEnvelope, InboundQueueFull, ProtocolRejected, SelfAssignedHost, Unclassified
}

// Own receive sample at CheckName versus clean completion. No mobility inference.
public enum LanPoseEvidence
{
    None, UnchangedWireEdge, UnchangedNearOrigin, UnchangedInterior, Refreshed,
    PreReadyOnly, PostReadyWireEdge, PostReadyNearOrigin, PostReadySnap, PostReadyTransform,
    RevokedPostReadySnap, RevokedPostReadyTransform
}

public enum LanCursorComparison
{
    Unavailable, SubjectMismatch, Current, LobbyOnly, Different,
    OneBehind, OneAhead, Behind, Ahead
}

public enum LanProtocolIssue
{
    None, Framing, FieldEncoding, TrailingData, UnsupportedRoot, UnsupportedNested, UnsupportedRpc,
    Platform, Assignment, Membership, WrongGame, BeforeMembership, ObjectOwnership, Other,
    JoinedPlatformTag, JoinedPlatformLayout, PeerPlatformTag, PeerPlatformLayout,
    InfoOwner, InfoShape, LobbyOwner, LobbyShape, LobbyOptions, PlayerShape, SpawnType,
    Components, PlayerBinding, Target, UnregisteredObject,
    RpcSettings, RpcCheckName, RpcCheckColor, RpcStartCounter, RpcLobbyExpiring, RpcExtendTimer,
    RpcVersion, RpcRetryVersion, RpcCustomSettings, RpcLobbyTimer, RpcPlayerNames, RpcClientNames,
    RpcPopup, RpcLobbyObject, RpcNotification, CosmeticTarget, CosmeticBinding, ChatBinding,
    InfoHost, InfoSelf, InfoMinusTwo, InfoMinusThree,
    UnknownLogic, RepeatedLogic, SizedOptions, OptionsSize, OptionsVersion,
    OptionsFrame, SpecialMode, OptionsPreset, OptionsCapacity, OptionsLanguage,
    OptionsRole, OptionsRoleFrame, OptionsRoleCount, RepeatedRole,
    OptionsMap, OptionsByte, OptionsInt, OptionsFloat, EmptySettings, DirectedColor, DirectedItem,
    ShipPhase, ShipShape, ShipSystem, ShipIncomplete,
    LateManager, LateLobby, LateCosmetic, LateInfo, LateLobbyEvent, RoleTarget, RoleBinding,
    RoleValue, TaskBinding, PresentationBinding, ShipTimer, ShipLifeSupport, ShipList,
    TransformBinding, ReadyMembership, InfoIdentity, RepeatedStart, SizeLimit, RosterChange,
    LateClientNames, LatePlayerNames, LateSettings, LateCounter, LateLobbySpawn, LateManagerSpawn, LateVoteBanSpawn,
    AssignmentSource, AssignmentSubject, PresentationBroadcast, PendingPresentationSource,
    PresentationContext, PresentationControl, PresentationInfo,
    EffectRoute, EffectBinding, PetBinding, ParticipantPhase, DirectedPresentation,
    TaskRoute, CompletionBinding, AssignmentOptions, RosterPayload, ShipRoute,
    SessionState, HostReceipt, EmptyBatch, ZeroSource, BlockedName,
    IntroState, IntroFlagContext, IntroFlagOrder, IntroRemoval,
    UnreliableDirectedName, UnreliableBroadcastName, UnreliableColor, UnreliableItem, GroupRemoval,
    GroupComponentRemoved, LobbyTeardownSequence, PairInfoPresentation,
    LocalRosterScope, DeliveryOrder, EndGameRpc, RoundBoundary, MemberTransition, LocalSettingsShape,
    LocalSettingsBinding, ParticipantRoute, TransitRoute, MeetingRoute, VoteBanShape, ObjectReuse, ManagerChange,
    DeathTarget, MurderRoute, MurderShape, MurderControl, MurderBinding, ExileBinding,
    AssignmentRoute, AssignmentSelf, AssignmentHost,
    SettingsRoster, SettingsBeforeObjects, SettingsSourceAbsent, SettingsSourceMismatch
}

/// <summary>Fixed-category local result. No endpoint, identity, payload, remote text, or exception data.</summary>
public sealed record LanAdmissionReport(LanAdmissionOutcome Outcome, bool TransportConnected,
    bool JoinedObserved, bool SceneAttemptReturned, bool OwnedBindingObserved,
    bool CleanupCompleted, bool CleanupFaulted)
{
    public bool JoinAttemptReturned { get; internal init; }
    public bool LobbyCounterObserved { get; internal init; }
    public bool LegacySettingsObserved { get; internal init; }
    public bool ManagerOptionsObserved { get; internal init; }
    /// <summary>Final Local manager setting, never proof of admission at that size.</summary>
    public byte? AdvertisedSeats { get; internal init; }
    public bool FiveSecondBindingObserved { get; internal init; }
    public bool NameRequestReturned { get; internal init; }
    public bool OwnNameReplyObserved { get; internal init; }
    public bool ColorRequestReturned { get; internal init; }
    public bool OwnColorReplyObserved { get; internal init; }
    public bool CustomSettingsChunkObserved { get; internal init; }
    public bool StartNotificationObserved { get; internal init; }
    public int? StartAfterBindingMs { get; internal init; }
    public int? ShipWaitMs { get; internal init; }
    public bool ShipValidated { get; internal init; }
    public bool ReadyAttempted { get; internal init; }
    public bool ReadyReturned { get; internal init; }
    public LanPoseEvidence OwnPoseEvidence { get; internal init; }
    public LanCursorComparison CursorComparison { get; internal init; }
    public bool SkeldStepAttempted { get; internal init; }
    public bool SkeldStepReturned { get; internal init; }
    public bool SkeldStopObserved { get; internal init; }
    public int WalkUpdatesReturned { get; internal init; }
    public bool HostWalkObserved { get; internal init; }
    public LanResponseIssue ResponseIssue { get; internal init; }
    public LanProtocolIssue ProtocolIssue { get; internal init; }
    public bool GameplayEnabled => false;
}

/// <summary>
/// Bounded attempt owner shared by the experimental facade and socket-free tests. It grants no
/// general transport access. A separate loopback-only selection permits one own-name request.
/// </summary>
internal static class LanAdmissionProbeRunner
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan ObservationInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StartWindow = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan ShipWindow = TimeSpan.FromSeconds(4);

    private static bool SameLobbyActor(PeerSnapshot first, PeerSnapshot current) =>
        current is { Faulted: false, Phase: PeerPhase.SceneBuffered, RoundSequence: 0 }
        && first.Actor == current.Actor && first.ClientId == current.ClientId && first.HostId == current.HostId
        && first.OwnedPlayerNetId == current.OwnedPlayerNetId
        && first.OwnedTransformNetId == current.OwnedTransformNetId;

    // Only exact, locally authored reducer diagnostics qualify. Never pass the
    // rejection string to the caller, even when it is unfamiliar or empty.
    internal static LanProtocolIssue ClassifyRejection(string rejection) => rejection switch
    {
        "Truncated message frame." or "Invalid payload size." => LanProtocolIssue.Framing,
        "Truncated field." or "Noncanonical boolean." or "Packed integer overflow."
            or "Noncanonical packed integer." or "Unterminated packed integer."
            or "String exceeds byte limit." or "Invalid UTF-8." => LanProtocolIssue.FieldEncoding,
        "Unexpected trailing bytes." => LanProtocolIssue.TrailingData,
        "Unsupported root tag; compatibility remains unavailable." => LanProtocolIssue.UnsupportedRoot,
        "Unsupported nested tag; compatibility remains unavailable." => LanProtocolIssue.UnsupportedNested,
        "Unsupported RPC observation." => LanProtocolIssue.UnsupportedRpc,
        "Empty Local SyncSettings." => LanProtocolIssue.EmptySettings,
        "Unaccepted lobby RPC Settings." => LanProtocolIssue.RpcSettings,
        "Group settings roster." => LanProtocolIssue.SettingsRoster,
        "Group settings before objects." => LanProtocolIssue.SettingsBeforeObjects,
        "Group settings source absent." => LanProtocolIssue.SettingsSourceAbsent,
        "Group settings source mismatch." => LanProtocolIssue.SettingsSourceMismatch,
        "Unaccepted lobby RPC CheckName." => LanProtocolIssue.RpcCheckName,
        "Unaccepted lobby RPC CheckColor." => LanProtocolIssue.RpcCheckColor,
        "Unaccepted lobby RPC StartCounter." => LanProtocolIssue.RpcStartCounter,
        "Unaccepted lobby RPC LobbyExpiring." => LanProtocolIssue.RpcLobbyExpiring,
        "Unaccepted lobby RPC ExtendTimer." => LanProtocolIssue.RpcExtendTimer,
        "Unaccepted lobby RPC Version." => LanProtocolIssue.RpcVersion,
        "Unaccepted lobby RPC RetryVersion." => LanProtocolIssue.RpcRetryVersion,
        "Unaccepted lobby RPC CustomSettings." => LanProtocolIssue.RpcCustomSettings,
        "Unaccepted lobby RPC LobbyTimer." => LanProtocolIssue.RpcLobbyTimer,
        "Unaccepted lobby RPC PlayerNames." => LanProtocolIssue.RpcPlayerNames,
        "Unaccepted lobby RPC ClientNames." => LanProtocolIssue.RpcClientNames,
        "Unaccepted lobby RPC Popup." => LanProtocolIssue.RpcPopup,
        "Unaccepted lobby RPC LobbyObject." => LanProtocolIssue.RpcLobbyObject,
        "Unaccepted lobby RPC Notification." => LanProtocolIssue.RpcNotification,
        "Directed Local color." => LanProtocolIssue.DirectedColor,
        "Directed Local cosmetic item." => LanProtocolIssue.DirectedItem,
        "Unsupported targeted cosmetic observation." => LanProtocolIssue.CosmeticTarget,
        "Cosmetic source is not an admitted Control component."
            or "Cosmetic source lacks a complete eligible participant binding."
            or "Cosmetic Info reference disagrees with its Control binding." => LanProtocolIssue.CosmeticBinding,
        "Chat receipt requires an active registered participant Control." => LanProtocolIssue.ChatBinding,
        "Unknown platform tag." => LanProtocolIssue.Platform,
        "ShipStatus requires same-round started Normal Skeld evidence." => LanProtocolIssue.ShipPhase,
        "Unsupported or repeated Skeld ShipStatus structure." => LanProtocolIssue.ShipShape,
        "Unknown ShipStatus system." or "Repeated ShipStatus system." => LanProtocolIssue.ShipSystem,
        "Incomplete ShipStatus layout." => LanProtocolIssue.ShipIncomplete,
        "JoinedGame unknown platform tag." => LanProtocolIssue.JoinedPlatformTag,
        "JoinedGame unknown platform layout." => LanProtocolIssue.JoinedPlatformLayout,
        "JoinGame unknown platform tag." => LanProtocolIssue.PeerPlatformTag,
        "JoinGame unknown platform layout." => LanProtocolIssue.PeerPlatformLayout,
        "Client identity must be server assigned and nonnegative." => LanProtocolIssue.Assignment,
        "Too many joined clients including self." or "Duplicate joined client ID."
            or "Unexpected or repeated JoinedGame." or "Host is absent from joined membership." or "Local probe roster changed."
            => LanProtocolIssue.Membership,
        "Cross-game delivery." => LanProtocolIssue.WrongGame,
        "No server-assigned client identity." => LanProtocolIssue.BeforeMembership,
        "Unsupported object owner." => LanProtocolIssue.ObjectOwnership,
        "Unsupported PlayerInfo owner profile." => LanProtocolIssue.InfoOwner,
        "Info envelope assigned to host." => LanProtocolIssue.InfoHost,
        "Info envelope assigned to self." => LanProtocolIssue.InfoSelf,
        "Info envelope uses minus two." => LanProtocolIssue.InfoMinusTwo,
        "Info envelope uses minus three." => LanProtocolIssue.InfoMinusThree,
        "Unsupported PlayerInfo structure." or "Unknown PlayerInfo flags." => LanProtocolIssue.InfoShape,
        "Unsupported global lobby owner." => LanProtocolIssue.LobbyOwner,
        "Unsupported global lobby structure." or "Repeated singleton lobby prefab."
            or "Unsupported nonempty LobbyBehaviour payload." => LanProtocolIssue.LobbyShape,
        "Unknown normal-manager logic tag." => LanProtocolIssue.UnknownLogic,
        "Repeated normal-manager logic tag." => LanProtocolIssue.RepeatedLogic,
        "Length-prefixed modular options." => LanProtocolIssue.SizedOptions,
        "Unsupported modular-options nominal size." => LanProtocolIssue.OptionsSize,
        "Unsupported normal-options version." => LanProtocolIssue.OptionsVersion,
        "Unsupported normal-options frame or game mode." => LanProtocolIssue.OptionsFrame,
        "Unsupported special game mode." => LanProtocolIssue.SpecialMode,
        "Unknown rules preset." => LanProtocolIssue.OptionsPreset,
        "Invalid maximum players." => LanProtocolIssue.OptionsCapacity,
        "Unknown language keyword bits." => LanProtocolIssue.OptionsLanguage,
        "Unsupported role-options ID." => LanProtocolIssue.OptionsRole,
        "Unsupported role-options frame." => LanProtocolIssue.OptionsRoleFrame,
        "Role-options count limit." => LanProtocolIssue.OptionsRoleCount,
        "Repeated role-options entry." => LanProtocolIssue.RepeatedRole,
        "Unknown normal map." => LanProtocolIssue.OptionsMap,
        "Lobby byte field outside bounded profile." => LanProtocolIssue.OptionsByte,
        "Lobby integer field outside bounded profile." => LanProtocolIssue.OptionsInt,
        "Lobby float field outside bounded profile." => LanProtocolIssue.OptionsFloat,
        "Invalid impostor count." => LanProtocolIssue.LobbyOptions,
        "Lobby task-count limit." => LanProtocolIssue.LobbyOptions,
        "Unsupported Player spawn structure or owner." or "Nonempty physics initialization is unsupported."
            or "Nonparticipant player ID." => LanProtocolIssue.PlayerShape,
        "Unsupported lobby prefab." or "Unsupported prefab; current gameplay compatibility remains unavailable."
            => LanProtocolIssue.SpawnType,
        "Invalid component count." or "Invalid or duplicate component ID."
            or "Duplicate network ID or unsupported component frame tag." => LanProtocolIssue.Components,
        "PlayerControl and PlayerInfo ownership disagree." or "PlayerInfo names an unadmitted client."
            or "Object owner is not an admitted client." => LanProtocolIssue.PlayerBinding,
        "Cross-client targeted delivery." => LanProtocolIssue.Target,
        "Data references an unknown network ID." => LanProtocolIssue.UnregisteredObject,
        "Normal manager data after start." => LanProtocolIssue.LateManager,
        "Local manager movement settings changed." => LanProtocolIssue.ManagerChange,
        "Lobby behaviour data after start."
            or "Other lobby data after start." => LanProtocolIssue.LateLobby,
        "Lobby cosmetic after start." => LanProtocolIssue.LateCosmetic,
        "Local Info spawn after start." => LanProtocolIssue.LateInfo,
        "Unsupported lobby transition after start." => LanProtocolIssue.LateLobbyEvent,
        "Late client names." => LanProtocolIssue.LateClientNames,
        "Late player names." => LanProtocolIssue.LatePlayerNames,
        "Late legacy settings." => LanProtocolIssue.LateSettings,
        "Late start counter." => LanProtocolIssue.LateCounter,
        "Late lobby behaviour spawn." => LanProtocolIssue.LateLobbySpawn,
        "Late manager spawn." => LanProtocolIssue.LateManagerSpawn,
        "Late VoteBan spawn." => LanProtocolIssue.LateVoteBanSpawn,
        "Local intro state changed." => LanProtocolIssue.IntroState,
        "Local pair Info presentation changed." => LanProtocolIssue.PairInfoPresentation,
        "Invalid Local intro flag context." => LanProtocolIssue.IntroFlagContext,
        "Invalid Local intro flag order." => LanProtocolIssue.IntroFlagOrder,
        "Local intro component removed." => LanProtocolIssue.IntroRemoval,
        "Directed Local assignment." => LanProtocolIssue.RoleTarget,
        "Unbound Local assignment." => LanProtocolIssue.RoleBinding,
        "Local assignment source mismatch." => LanProtocolIssue.AssignmentSource,
        "Local assignment subject mismatch." => LanProtocolIssue.AssignmentSubject,
        "Local presentation broadcast." => LanProtocolIssue.PresentationBroadcast,
        "Pending presentation source mismatch." => LanProtocolIssue.PendingPresentationSource,
        "Presentation context mismatch." => LanProtocolIssue.PresentationContext,
        "Targeted vanilla role receipt requires explicit EHR profile." => LanProtocolIssue.RoleTarget,
        "Vanilla role receipt requires a started registered participant Control." => LanProtocolIssue.PresentationControl,
        "Vanilla role receipt lacks matching participant Info and component group." => LanProtocolIssue.PresentationInfo,
        "Undeclared vanilla role in pinned receive profile." => LanProtocolIssue.RoleValue,
        "Task assignment requires a started admitted PlayerInfo source."
            or "Task assignment lacks a complete matching actor binding." => LanProtocolIssue.TaskBinding,
        "Presentation receipt requires an active registered participant Control." => LanProtocolIssue.PresentationBinding,
        "Ship timer outside finite bounded profile." => LanProtocolIssue.ShipTimer,
        "Unsupported LifeSupp console layout." => LanProtocolIssue.ShipLifeSupport,
        "Repeated MedScan participant."
            or "Ship system list exceeds profile."
            or "Unsupported system participant."
            or "Repeated ship system pair or dictionary key." => LanProtocolIssue.ShipList,
        "SnapTo requires a started registered transform."
            or "Invalid transform sample count."
            or "Physics updates are unsupported." => LanProtocolIssue.TransformBinding,
        "Ready names an unadmitted client." => LanProtocolIssue.ReadyMembership,
        "PlayerInfo identity changed."
            or "PlayerControl identity changed."
            or "Invalid participant identity."
            or "Ambiguous participant binding." => LanProtocolIssue.InfoIdentity,
        "Unexpected start notification." => LanProtocolIssue.RepeatedStart,
        "Payload exceeds byte limit."
            or "Too many events." => LanProtocolIssue.SizeLimit,
        "UnsupportedHostMigration." => LanProtocolIssue.RosterChange,
        "Unreliable Local directed name." => LanProtocolIssue.UnreliableDirectedName,
        "Unreliable Local broadcast name." => LanProtocolIssue.UnreliableBroadcastName,
        "Unreliable Local color." => LanProtocolIssue.UnreliableColor,
        "Unreliable Local item." => LanProtocolIssue.UnreliableItem,
        "Local group removal." => LanProtocolIssue.GroupRemoval,
        "Local group component removed." => LanProtocolIssue.GroupComponentRemoved,
        "Local lobby teardown out of sequence." => LanProtocolIssue.LobbyTeardownSequence,
        "Role-effect receipt requires broadcast route."
            or "Visibility receipt requires broadcast route." => LanProtocolIssue.EffectRoute,
        "Role-effect receipt requires a registered participant Control."
            or "Unsupported targeted EHR cooldown-reset receipt."
            or "Role-effect target cannot be zero."
            or "Role-effect target requires a registered participant Control."
            or "Targeted EHR reset must name the assigned-self Control." => LanProtocolIssue.EffectBinding,
        "Pet receipt requires an active registered participant component." => LanProtocolIssue.PetBinding,
        "Meeting receive requires a started nonhost participant and unchanged admitted host." => LanProtocolIssue.ParticipantPhase,
        "Participant presentation requires broadcast route."
            or "Level receipt requires broadcast route."
            or "Scanner receipt requires broadcast route."
            or "Chat-note receipt requires broadcast route." => LanProtocolIssue.DirectedPresentation,
        "Task assignment requires the inspected broadcast route."
            or "Task completion receipt requires broadcast route." => LanProtocolIssue.TaskRoute,
        "Task index is absent from the explicitly selected offline Skeld catalogue." => LanProtocolIssue.RosterPayload,
        "Task completion receipt requires a started registered participant Control."
            or "Task completion receipt lacks matching participant Info and component group." => LanProtocolIssue.CompletionBinding,
        "Nonparticipant general-options target."
            or "Death reason exceeds bounded observation profile."
            or "Nonfinite general options."
            or "Unsupported role removal operation."
            or "Undeclared role value in bounded projection."
            or "Nonparticipant role target." => LanProtocolIssue.AssignmentOptions,
        "Too many outfits for bounded profile."
            or "Duplicate outfit type."
            or "Too many tasks for bounded profile."
            or "Task assignment count exceeds the bounded profile." => LanProtocolIssue.RosterPayload,
        "Unsupported targeted ShipStatus system route."
            or "Unsupported Skeld door mask." => LanProtocolIssue.ShipRoute,
        "Unsupported state transition."
            or "Unsupported delivery while between rounds."
            or "Delivery after terminal removal."
            or "UnsupportedWaitForHost."
            or "Scene names an unadmitted client." => LanProtocolIssue.SessionState,
        "EHR receipt requires the unchanged admitted host Control and active participant session." => LanProtocolIssue.HostReceipt,
        "Empty event batch." => LanProtocolIssue.EmptyBatch,
        "Zero RPC source component ID."
            or "Zero cosmetic Info component ID."
            or "Zero component network ID." => LanProtocolIssue.ZeroSource,
        "Unsupported EHR blocked-name flag." => LanProtocolIssue.BlockedName,
        "Invalid Local roster scope." => LanProtocolIssue.LocalRosterScope,
        "Stale, duplicate, or disconnected offline delivery."
            or "Session faulted; begin a fresh offline epoch."
            or "Negative receive timestamp." => LanProtocolIssue.DeliveryOrder,
        "Unaccepted Local EndGame RPC." => LanProtocolIssue.EndGameRpc,
        "End notification requires an observed start."
            or "Unsupported end-game reason."
            or "Unsupported terminal host state."
            or "Return changed client identity or host; fresh epoch required."
            or "Unsupported AlterGame operation."
            or "Noncanonical privacy boolean."
            or "Unsupported scene observation." => LanProtocolIssue.RoundBoundary,
        "Repeated or over-limit peer membership."
            or "Removal names an unadmitted client."
            or "Kick names an unadmitted client."
            or "Inconsistent repeated kick."
            or "Departed-client history limit; fresh epoch required." => LanProtocolIssue.MemberTransition,
        "Unsupported settings terminator or excessive option count."
            or "General options require the inspected broadcast route." => LanProtocolIssue.LocalSettingsShape,
        "General options require a started nonhost own binding."
            or "General-options source is not current host Control." => LanProtocolIssue.LocalSettingsBinding,
        "Death reason receipt requires broadcast route." => LanProtocolIssue.ParticipantRoute,
        "Nonparticipant death-reason target." => LanProtocolIssue.DeathTarget,
        "Murder receipt requires broadcast route." => LanProtocolIssue.MurderRoute,
        "Unsupported murder target or undeclared result flags." => LanProtocolIssue.MurderShape,
        "Murder receipt requires registered participant source and target Controls." => LanProtocolIssue.MurderControl,
        "Murder receipt lacks complete matching source/target bindings." => LanProtocolIssue.MurderBinding,
        "Exile receipt requires a started registered participant Control." => LanProtocolIssue.ExileBinding,
        "Role observations require the inspected broadcast route." => LanProtocolIssue.AssignmentRoute,
        "Role observation requires a started nonhost own binding." => LanProtocolIssue.AssignmentSelf,
        "Role source is not the current host Control component." => LanProtocolIssue.AssignmentHost,
        "Traversal observation requires broadcast route."
            or "Platform receipt requires broadcast route."
            or "Zipline receipt requires broadcast route."
            or "Transit receipt requires a started registered participant Control."
            or "Traversal requires a started registered participant Physics component."
            or "Traversal lacks a complete participant component group."
            or "Own traversal lacks an alive assigned-self subject binding."
            or "Unsupported vent RPC."
            or "Unsupported traversal RPC." => LanProtocolIssue.TransitRoute,
        "StartMeeting requires broadcast route."
            or "CastVote receipt requires broadcast route."
            or "StartMeeting requires a registered participant Control."
            or "Meeting lifecycle receipt names an unknown or obsolete HUD."
            or "Meeting private update requires a current registered HUD."
            or "MeetingHud spawn requires broadcast route."
            or "MeetingHud despawn requires broadcast route."
            or "MeetingHud Data requires broadcast route."
            or "Unsupported or repeated MeetingHud structure."
            or "Meeting vote-area count exceeds bounded profile."
            or "Meeting list count exceeds bounded profile." => LanProtocolIssue.MeetingRoute,
        "VoteBan record limit."
            or "Invalid or repeated VoteBan target."
            or "Unsupported VoteBan voter or sentinel." => LanProtocolIssue.VoteBanShape,
        "Object registry limit."
            or "Spawn root reused while an earlier component group remains." => LanProtocolIssue.ObjectReuse,
        _ => LanProtocolIssue.Other
    };

    internal static bool TryCreateEndpoint(LanAdmissionRequest request, out IPEndPoint? endpoint)
    {
        endpoint = null;
        if (request.Port is < 1 or > 65535 || request.Address is null
            || !IPAddress.TryParse(request.Address, out var address)
            || address.AddressFamily != AddressFamily.InterNetwork
            || address.ToString() != request.Address) return false;
        var octets = address.GetAddressBytes();
        var loopback = octets[0] == 127 && octets[1] == 0 && octets[2] == 0 && octets[3] == 1;
        var privateLan = octets[0] == 10
            || octets[0] == 172 && octets[1] is >= 16 and <= 31
            || octets[0] == 192 && octets[1] == 168;
        // Deliberately conservative: no .0/.255 candidates, even on a subnet where they are hosts.
        // A private numeric address is a destination restriction, not proof of owner authorization.
        if (!loopback && (!privateLan || octets[3] is 0 or 255)) return false;
        endpoint = new IPEndPoint(address, request.Port);
        return true;
    }

    internal static async Task<LanAdmissionReport> RunAsync(LanAdmissionRequest? request,
        ITransportClock clock, Func<IPEndPoint, ITransportDriver> factory,
        Func<TimeSpan, CancellationToken, Task> delay, CancellationToken cancellationToken = default,
        Func<int, LobbyStepSample?>? readStep = null, Func<int, SkeldCursorSample?>? readCursor = null,
        Func<int, SkeldStepSample?>? readSkeld = null)
    {
        // All configuration and cancellation refusals precede driver/socket construction.
        if (request is null || !request.EnableExperimental || !request.PrivateTestConfirmed)
            return Empty(LanAdmissionOutcome.OptInRequired);
        if (!TryCreateEndpoint(request, out var endpoint)) return Empty(LanAdmissionOutcome.InvalidTarget);
        if (request.CompareSkeldPid.HasValue && !request.ObserveAfterReady) return Empty(LanAdmissionOutcome.OptInRequired);
        if (request.CompareSkeldPid is <= 0) return Empty(LanAdmissionOutcome.InvalidTarget);
        if (request.StepSkeldPid.HasValue && (!request.ObserveAfterReady || request.CompareSkeldPid.HasValue))
            return Empty(LanAdmissionOutcome.OptInRequired);
        if (request.StepSkeldPid is <= 0) return Empty(LanAdmissionOutcome.InvalidTarget);
        if (request.ObserveAfterReady && !request.SendLocalReady) return Empty(LanAdmissionOutcome.OptInRequired);
        if (request.SendLocalReady && !request.ObserveSkeldShip) return Empty(LanAdmissionOutcome.OptInRequired);
        if (request.CheckBotName && !request.ObserveFiveSeconds) return Empty(LanAdmissionOutcome.OptInRequired);
        if (request.ObserveSkeldShip && !request.CheckBotColor) return Empty(LanAdmissionOutcome.OptInRequired);
        if (request.CheckBotColor && !request.ObserveHostStart) return Empty(LanAdmissionOutcome.OptInRequired);
        if (request.ObserveHostStart && (!request.CheckBotName || request.WalkHostPid.HasValue))
            return Empty(LanAdmissionOutcome.OptInRequired);
        if (request.ObserveHostStart && request.Port != 22023) return Empty(LanAdmissionOutcome.InvalidTarget);
        if (request.WalkHostPid.HasValue && !request.CheckBotName) return Empty(LanAdmissionOutcome.OptInRequired);
        if (request.WalkHostPid is <= 0 || (request.WalkHostPid.HasValue && request.Port != 22023))
            return Empty(LanAdmissionOutcome.InvalidTarget);
        if (request.CheckBotName && !endpoint!.Address.Equals(IPAddress.Loopback))
            return Empty(LanAdmissionOutcome.InvalidTarget);
        if (cancellationToken.IsCancellationRequested) return Empty(LanAdmissionOutcome.Cancelled);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(delay);

        var controller = new TransportController(clock, () => factory(endpoint!),
            operationPolicy: request.ObserveAfterReady ? TransportOperationPolicy.LocalIntro : TransportOperationPolicy.Probe)
            { LocalAdmissionProbe = true, LocalNameProbe = request.CheckBotName, LocalWalkProbe = request.WalkHostPid.HasValue,
                LocalColorProbe = request.CheckBotColor, LocalShipProbe = request.ObserveSkeldShip,
                LocalReadyProbe = request.SendLocalReady, SkeldStepProbe = request.StepSkeldPid.HasValue };
        readSkeld ??= SkeldStepSample.Read;
        bool stepAttempted = false, stepReturned = false, stepStopped = false;
        readStep ??= LobbyStepSample.Read;
        readCursor ??= SkeldCursorSample.Read;
        var comparison = LanCursorComparison.Unavailable;
        int walked = 0;
        bool walkObserved = false;
        TimeSpan lastStep = TimeSpan.Zero;
        var outcome = LanAdmissionOutcome.ConnectFailed;
        var connected = false;
        var joinReturned = false;
        var counterObserved = false;
        (bool Settings, bool Options, bool Custom) settingsObserved = default;
        var issue = LanResponseIssue.None;
        var protocolIssue = LanProtocolIssue.None;
        var joined = false;
        var sceneReturned = false;
        var owned = false;
        PeerSnapshot? initialBinding = null;
        var boundAt = TimeSpan.Zero;
        var firstBindingAt = TimeSpan.Zero;
        bool shipValidated = false, readyAttempted = false, readyReturned = false;
        TimeSpan readyAt = TimeSpan.Zero;
        ActorEpoch readyActor = default;
        var readyWindow = request.ObserveAfterReady ? TimeSpan.FromSeconds(12) : TimeSpan.FromMilliseconds(750);
        var startWindow = request.ObserveAfterReady ? TimeSpan.FromSeconds(16) : StartWindow;
        bool nameQueued = false, nameReturned = false, reply = false;
        bool colorQueued = false, colorReturned = false, colorReply = false;
        bool startObserved = false;
        TimeSpan startedAt = TimeSpan.Zero;
        int? shipWaitMs = null;
        var pose = LanPoseEvidence.None;
        byte? advertisedSeats = null;
        var cleanupCompleted = false;
        var cleanupFaulted = false;
        long epoch = 0;
        try
        {
            // Non-personal bot labels only. No account tokens, Steam IDs, real display names,
            // game files, environment variables, discovery or network-interface enumeration.
            var hello = HazelEnvelopeCodec.HelloBody(new("EHRBotProbe", "EHRHeadless", 0, 1, 0));
            var receipt = await controller.ConnectAsync(LanAdmissionProfile.GameCode, hello,
                cancellationToken).ConfigureAwait(false);
            epoch = receipt.Epoch;
            if (receipt.Outcome != TransportOutcome.TransportConnected)
                outcome = MapTerminal(receipt.Outcome);
            else
            {
                connected = true;
                var joinQueued = false;
                var sceneQueued = false;
                outcome = LanAdmissionOutcome.AdmissionTimeout;
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var state = controller.Snapshot;
                    if (state.Terminal) { outcome = MapTerminal(state.TerminalReason); break; }
                    if (startObserved && !readyReturned && clock.Now - startedAt >= ShipWindow) break;

                    // Consume whole transactional batches before further output or milestones.
                    // The controller retains strict fail-closed parsing, bounds and arrival order.
                    while (state.InboundCount > 0 && !state.Terminal)
                    {
                        controller.ProcessOneInbound(epoch);
                        state = controller.Snapshot;
                        // Terminal cleanup clears identity. Preserve the actual transport or
                        // protocol cause instead of labelling the cleared state a replacement.
                        if (state.Terminal) break;
                        if (state.Protocol is { Faulted: false } peer)
                        {
                            joined |= peer.AdmissionAvailable;
                            if (peer.RoundSequence != 0)
                            {
                                var now = clock.Now;
                                if (startObserved && !readyReturned && now - startedAt >= ShipWindow) break;
                                outcome = LanAdmissionOutcome.UnexpectedStart;
                                bool passiveIntro = request.ObserveAfterReady && readyReturned && controller.LocalIntroMatches(readyActor);
                                // Never authorize a different actor or a subsequent round.
                                if (request.ObserveHostStart && initialBinding is { } first && nameReturned
                                    && (!request.CheckBotColor || (colorReturned && controller.OwnColorReplyObserved))
                                    && controller.OwnLabelReplyObserved && peer.Phase == PeerPhase.StartNotified
                                    && peer.RoundSequence == 1 && peer.Epoch == first.Epoch
                                    && (peer.OwnershipGeneration == first.OwnershipGeneration || passiveIntro)
                                    && peer.ClientId == first.ClientId && peer.HostId == first.HostId
                                    && peer.OwnedPlayerNetId == first.OwnedPlayerNetId
                                    && peer.OwnedTransformNetId == first.OwnedTransformNetId
                                    && (startObserved || now - boundAt < startWindow))
                                {
                                    if (!startObserved) startedAt = now;
                                    startObserved = true;
                                    reply = true;
                                    if (request.ObserveSkeldShip)
                                    {
                                        if (!controller.LocalShipObserved && !passiveIntro)
                                        {
                                            if (shipValidated) { outcome = LanAdmissionOutcome.BindingChanged; break; }
                                            outcome = LanAdmissionOutcome.SkeldShipMissing;
                                            continue;
                                        }
                                        shipValidated = true;
                                        shipWaitMs ??= (int)(now - startedAt).TotalMilliseconds;
                                        outcome = LanAdmissionOutcome.SkeldShipObserved;
                                        if (request.SendLocalReady) continue; // Drain the entire queue first.
                                    }
                                    else outcome = LanAdmissionOutcome.HostStartObserved;
                                }
                                break;
                            }
                            if (initialBinding is not null && !SameLobbyActor(initialBinding, peer))
                            {
                                outcome = LanAdmissionOutcome.BindingChanged;
                                break;
                            }
                            if (peer.AdmissionAvailable && peer.ClientId == peer.HostId)
                            {
                                issue = LanResponseIssue.SelfAssignedHost;
                                outcome = LanAdmissionOutcome.UnsupportedResponse;
                                break;
                            }
                        }
                    }
                    if (outcome is LanAdmissionOutcome.UnexpectedStart or LanAdmissionOutcome.UnsupportedResponse
                        or LanAdmissionOutcome.BindingChanged or LanAdmissionOutcome.HostStartObserved
                        || (outcome == LanAdmissionOutcome.SkeldShipObserved && !request.SendLocalReady)) break;
                    if (state.Terminal) { outcome = MapTerminal(state.TerminalReason); break; }
                    if (startObserved)
                    {
                        // One explicit Local Ready and, only in the separate VM step test,
                        // one fixed guest movement after validated placement.
                        if (readyReturned)
                        {
                            var sinceReady = clock.Now - readyAt;
                            if (request.StepSkeldPid is int stepPid && !stepReturned
                                && sinceReady >= TimeSpan.FromSeconds(10) && sinceReady < TimeSpan.FromMilliseconds(11500)
                                && readSkeld(stepPid) is { } origin && controller.TryQueueSkeldStep(epoch, readyActor, origin))
                            {
                                var result = await controller.FlushOneAsync(epoch).ConfigureAwait(false);
                                if (result.Outcome != WriteOutcome.AttemptReturned)
                                {
                                    outcome = LanAdmissionOutcome.SendFailed;
                                    break;
                                }
                                stepReturned = true;
                                // Leave time for interpolation and the host's at-rest checks.
                                // The send window and overall 30-second deadline stay fixed.
                                readyWindow = TimeSpan.FromSeconds(13);
                                continue;
                            }
                            if (clock.Now - readyAt >= readyWindow)
                            {
                                if (!request.ObserveAfterReady) outcome = LanAdmissionOutcome.LocalReadyReturned;
                                else if (controller.TryCompleteLocalIntro(epoch, readyActor,
                                    request.CompareSkeldPid is int cursorPid ? readCursor(cursorPid) : null, out comparison,
                                    request.StepSkeldPid is int finalPid && stepReturned ? readSkeld(finalPid) : null, out stepStopped))
                                {
                                    pose = controller.CompletedPoseEvidence;
                                    outcome = request.StepSkeldPid.HasValue && !stepStopped
                                        ? LanAdmissionOutcome.WalkUnconfirmed : LanAdmissionOutcome.LocalReadyWindowCompleted;
                                }
                                else
                                {
                                    var final = controller.Snapshot;
                                    if (!final.Terminal && final.InboundCount != 0) continue;
                                    outcome = final.Terminal ? MapTerminal(final.TerminalReason) : LanAdmissionOutcome.BindingChanged;
                                }
                                break;
                            }
                        }
                        else if (clock.Now - startedAt >= ShipWindow) break;
                        else if (request.SendLocalReady && shipValidated)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (!controller.TryQueueLocalReady(epoch, state.Protocol!.Actor))
                            {
                                var refused = controller.Snapshot;
                                if (refused.Terminal) { outcome = MapTerminal(refused.TerminalReason); break; }
                                if (refused.InboundCount != 0) continue;
                                outcome = LanAdmissionOutcome.SendFailed;
                                break;
                            }
                            var sent = await controller.FlushOneAsync(epoch).ConfigureAwait(false);
                            if (sent.Outcome != WriteOutcome.AttemptReturned)
                            {
                                var after = controller.Snapshot;
                                outcome = after.Terminal ? MapTerminal(after.TerminalReason) : LanAdmissionOutcome.SendFailed;
                                break;
                            }
                            readyReturned = true;
                            readyActor = state.Protocol!.Actor;
                            readyAt = clock.Now;
                            continue;
                        }
                        await delay(PollInterval, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    var protocol = state.Protocol!;
                    if (!joinQueued && protocol.Phase == PeerPhase.AwaitingJoinedGame)
                    {
                        if (!controller.TryQueueProbeAdmissionBody(epoch, PeerCodec.JoinGame(LanAdmissionProfile.GameCode)))
                        {
                            var refused = controller.Snapshot;
                            if (refused.Terminal) { outcome = MapTerminal(refused.TerminalReason); break; }
                            if (refused.InboundCount != 0) continue;
                            outcome = LanAdmissionOutcome.SendFailed; break;
                        }
                        joinQueued = true;
                    }
                    if (!sceneQueued && controller.Snapshot.OutboundCount == 0
                        && protocol.Phase == PeerPhase.Joined && protocol.ClientId is int self)
                    {
                        if (!controller.TryQueueProbeAdmissionBody(epoch, PeerCodec.SceneChange(LanAdmissionProfile.GameCode, self)))
                        {
                            var refused = controller.Snapshot;
                            if (refused.Terminal) { outcome = MapTerminal(refused.TerminalReason); break; }
                            if (refused.InboundCount != 0) continue;
                            outcome = LanAdmissionOutcome.SendFailed; break;
                        }
                        sceneQueued = true;
                    }

                    if (request.CheckBotName && initialBinding is not null && !nameQueued
                        && clock.Now - boundAt >= TimeSpan.FromMilliseconds(750))
                    {
                        if (!controller.TryQueueLocalName(epoch, initialBinding.Actor))
                        {
                            var refused = controller.Snapshot;
                            if (refused.Terminal) { outcome = MapTerminal(refused.TerminalReason); break; }
                            if (refused.InboundCount != 0) continue;
                            outcome = LanAdmissionOutcome.SendFailed;
                            break;
                        }
                        nameQueued = true;
                    }
                    if (request.CheckBotColor && nameReturned && !colorQueued && initialBinding is not null
                        && controller.OwnLabelReplyObserved && clock.Now - boundAt >= TimeSpan.FromMilliseconds(150)
                        && clock.Now - boundAt < TimeSpan.FromSeconds(4))
                    {
                        if (!controller.TryQueueLocalColor(epoch, initialBinding.Actor))
                        {
                            var refused = controller.Snapshot;
                            if (refused.Terminal) { outcome = MapTerminal(refused.TerminalReason); break; }
                            if (refused.InboundCount != 0) continue;
                            outcome = LanAdmissionOutcome.BotColorUnconfirmed;
                            break;
                        }
                        colorQueued = true;
                    }
                    if (request.WalkHostPid is int pid && nameReturned && initialBinding is not null
                        && !walkObserved && controller.OwnLabelReplyObserved && controller.Snapshot.OutboundCount == 0
                        && clock.Now - boundAt >= TimeSpan.FromMilliseconds(3650)
                        && clock.Now - boundAt < TimeSpan.FromMilliseconds(6500)
                        && (walked == 0 || clock.Now - lastStep >= TimeSpan.FromMilliseconds(225))
                        && readStep(pid) is { } sample)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        walkObserved = controller.TryLocalWalk(epoch, initialBinding.Actor, sample, walked) && walked == 4;
                    }
                    if (controller.Snapshot.OutboundCount > 0)
                    {
                        var isScene = protocol.Phase == PeerPhase.Joined;
                        var write = await controller.FlushOneAsync(epoch).ConfigureAwait(false);
                        if (write.Outcome == WriteOutcome.AttemptReturned)
                        {
                            if (nameReturned && request.WalkHostPid.HasValue)
                            {
                                walked++;
                                lastStep = clock.Now;
                            }
                            else if (colorQueued) colorReturned = true;
                            else if (nameQueued)
                            {
                                nameReturned = true;
                                boundAt = clock.Now;
                            }
                            else if (isScene) sceneReturned = true;
                            else joinReturned = true;
                        }
                        else if (write.Outcome is not (WriteOutcome.RateLimited or WriteOutcome.Busy or WriteOutcome.Empty))
                        {
                            var after = controller.Snapshot;
                            if (nameQueued)
                            {
                                outcome = after.Terminal ? MapTerminal(after.TerminalReason) : LanAdmissionOutcome.SendFailed;
                                break;
                            }
                            if (write.Outcome == WriteOutcome.RejectedState && !after.Terminal && after.InboundCount != 0)
                            {
                                // No driver call occurred. Drain the newly queued input before
                                // deciding whether the same semantic intent is still admissible.
                                if (isScene) sceneQueued = false; else joinQueued = false;
                                continue;
                            }
                            // A JoinedGame arriving before a queued Join is submitted makes that
                            // obsolete Join unnecessary. Never repeat it or manufacture identity.
                            if (!(write.Outcome == WriteOutcome.RejectedState && after.Protocol?.Phase == PeerPhase.Joined))
                            {
                                outcome = after.Terminal ? MapTerminal(after.TerminalReason) : LanAdmissionOutcome.SendFailed;
                                break;
                            }
                        }
                    }

                    state = controller.Snapshot;
                    if (state.Terminal) { outcome = MapTerminal(state.TerminalReason); break; }
                    // Optional observation uses the same admission deadline. Snapshot
                    // identity includes the generation so despawn and reuse cannot extend a lease.
                    if (request.ObserveFiveSeconds && sceneReturned)
                    {
                        if (initialBinding is null && state.InboundCount == 0 && state.OutboundCount == 0
                            && controller.ProbeSettingsObserved.Options
                            && state.Protocol is { Faulted: false, Phase: PeerPhase.SceneBuffered, RoundSequence: 0,
                                OwnedPlayerNetId: not null, OwnedTransformNetId: not null } binding)
                        {
                            initialBinding = binding;
                            boundAt = clock.Now;
                            firstBindingAt = boundAt;
                        }
                        if (initialBinding is null || (request.CheckBotName && !nameReturned)
                            || (request.ObserveHostStart && clock.Now - boundAt < startWindow)
                            || (request.WalkHostPid.HasValue && !walkObserved && clock.Now - boundAt < TimeSpan.FromMilliseconds(6500))
                            || clock.Now - boundAt < ObservationInterval)
                        {
                            await delay(PollInterval, cancellationToken).ConfigureAwait(false);
                            continue;
                        }
                    }
                    // Read and revoke under the controller's same lock, so pending earlier input
                    // cannot be ignored between a success snapshot and the terminal latch.
                    if (sceneReturned && controller.TryCompleteAdmissionProbe(epoch))
                    {
                        owned = true;
                        advertisedSeats = controller.CompletedAdvertisedSeats;
                        reply = nameReturned && controller.OwnLabelReplyObserved;
                        if (reply) pose = controller.CompletedPoseEvidence;
                        outcome = request.CheckBotName && !reply ? LanAdmissionOutcome.BotNameUnconfirmed
                            : request.CheckBotColor && (!colorReturned || !controller.OwnColorReplyObserved) ? LanAdmissionOutcome.BotColorUnconfirmed
                            : request.ObserveHostStart ? LanAdmissionOutcome.HostStartMissing
                            : request.WalkHostPid.HasValue && !walkObserved ? LanAdmissionOutcome.WalkUnconfirmed
                            : LanAdmissionOutcome.OwnedBindingObserved;
                        break;
                    }
                    await delay(PollInterval, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) { outcome = LanAdmissionOutcome.Cancelled; }
        catch (Exception) { outcome = connected ? LanAdmissionOutcome.TransportLost : LanAdmissionOutcome.ConnectFailed; }
        finally
        {
            try
            {
                var current = controller.Snapshot;
                readyAttempted = controller.LocalReadyAttempted;
                stepAttempted = controller.SkeldStepAttempted;
                if (startObserved && request.ObserveSkeldShip && shipWaitMs is null)
                    shipWaitMs = (int)(clock.Now - startedAt).TotalMilliseconds;
                counterObserved = controller.ProbeCounterObserved;
                settingsObserved = controller.ProbeSettingsObserved;
                colorReply = colorReturned && controller.OwnColorReplyObserved;
                // Read the latched reason before local shutdown. A self-host
                // assignment comes from the reducer, not a transport failure.
                if (outcome == LanAdmissionOutcome.UnsupportedResponse && issue == LanResponseIssue.None)
                    issue = current.TerminalReason switch
                    {
                        TransportOutcome.MalformedInbound => LanResponseIssue.InvalidEnvelope,
                        TransportOutcome.InboundOverflow => LanResponseIssue.InboundQueueFull,
                        TransportOutcome.ProtocolRejected => LanResponseIssue.ProtocolRejected,
                        _ => LanResponseIssue.Unclassified
                    };
                if (issue == LanResponseIssue.ProtocolRejected)
                    protocolIssue = controller.ProbeProtocolIssue;
                if (!current.Terminal) controller.Disconnect(current.Epoch);
                // Deadline/cancellation revoke admission promptly, but cannot certify that native
                // work drained. Wait for the actual owned completion, even if a driver stalls.
                await controller.Completion.ConfigureAwait(false);
                cleanupCompleted = true;
            }
            catch (Exception) { cleanupFaulted = true; }
            finally { controller.Dispose(); }
        }
        return new(outcome, connected, joined, sceneReturned, owned, cleanupCompleted, cleanupFaulted)
        {
            JoinAttemptReturned = joinReturned,
            LobbyCounterObserved = counterObserved,
            LegacySettingsObserved = settingsObserved.Settings,
            ManagerOptionsObserved = settingsObserved.Options,
            AdvertisedSeats = advertisedSeats,
            FiveSecondBindingObserved = owned && initialBinding is not null,
            NameRequestReturned = nameReturned,
            OwnNameReplyObserved = reply,
            ColorRequestReturned = colorReturned,
            OwnColorReplyObserved = colorReply,
            CustomSettingsChunkObserved = settingsObserved.Custom,
            StartNotificationObserved = startObserved,
            StartAfterBindingMs = startObserved ? (int)(startedAt - firstBindingAt).TotalMilliseconds : null,
            ShipWaitMs = shipWaitMs,
            ShipValidated = shipValidated,
            ReadyAttempted = readyAttempted,
            ReadyReturned = readyReturned,
            OwnPoseEvidence = pose,
            CursorComparison = comparison,
            SkeldStepAttempted = stepAttempted,
            SkeldStepReturned = stepReturned,
            SkeldStopObserved = stepStopped,
            WalkUpdatesReturned = walked,
            HostWalkObserved = owned && reply && walkObserved,
            ResponseIssue = issue,
            ProtocolIssue = protocolIssue
        };
    }

    private static LanAdmissionReport Empty(LanAdmissionOutcome outcome) => new(outcome, false, false, false, false, true, false);

    private static LanAdmissionOutcome MapTerminal(TransportOutcome? reason) => reason switch
    {
        TransportOutcome.Cancelled => LanAdmissionOutcome.Cancelled,
        TransportOutcome.ConnectDeadline => LanAdmissionOutcome.ConnectTimeout,
        TransportOutcome.ConnectFailed or TransportOutcome.ConnectReturnedNotConnected => LanAdmissionOutcome.ConnectFailed,
        TransportOutcome.LifetimeExpired => LanAdmissionOutcome.AdmissionTimeout,
        TransportOutcome.ProtocolRejected or TransportOutcome.MalformedInbound or TransportOutcome.InboundOverflow
            => LanAdmissionOutcome.UnsupportedResponse,
        TransportOutcome.SendFailed or TransportOutcome.SendStateLost => LanAdmissionOutcome.SendFailed,
        _ => LanAdmissionOutcome.TransportLost
    };
}
