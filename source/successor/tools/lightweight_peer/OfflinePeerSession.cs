namespace EHR.LightweightPeer;

/// <summary>
/// Single-threaded, offline structural session model. Incoming buffers are explicitly supplied by
/// an offline server fixture. It never connects, authenticates, reports gameplay success or runs AI.
/// </summary>
public sealed class OfflinePeerSession
{
    private sealed record Component(uint SpawnType, int Owner, uint Group, int Index, byte? PlayerId, ushort? Sequence)
    {
        // Only admitted own components retain coordinates. Foreign samples are consumed and discarded.
        public OfflineOwnMotionObservation? OwnMotion { get; init; }
        public OfflineOwnGeneralOptionsObservation? GeneralOptions { get; init; }
        public OfflineOwnTraversalObservation? Traversal { get; init; }
        // The fixture send cursor must not suppress a later genuinely received sample.
        public ushort? OwnReceiveSequence { get; init; }
        // Local diagnostics retain only cursor provenance when a pose is revoked.
        public long? LocalCursorRevision { get; init; }
        public bool LocalCursorSnap { get; init; }
    }
    private sealed record PlayerInfo(byte PlayerId, int ClientId, bool Disconnected, bool Dead, ushort Role)
    {
        public OfflineOwnTasksObservation? OwnTasks { get; init; }
        public OfflineOwnTaskAssignmentObservation? OwnTaskAssignment { get; init; }
        public bool InitialTasksRevoked { get; init; }
    }
    private readonly IOfflinePeerBuffer buffer;
    private readonly OfflineObservationMode observationMode;
    private readonly OfflineTaskCatalogueProfile taskCatalogue;
    private readonly OfflineInfoBindingProfile infoBindingProfile;
    private bool localHostMarker;
    private (int Host, uint Control, long Ordinal, long Time)? pendingLocalSettings;
    private enum IntroFlag { Initial, Pending, Restored }
    private IntroFlag localSelfFlag, localHostFlag;
    private Dictionary<int, IntroFlag> localOtherFlags = new();

    // One Info transition per remote guest. A repeated update for one
    // client cannot satisfy a missing transition for another.
    private bool AllOtherGuests(Dictionary<int, IntroFlag> flags, IntroFlag required) =>
        flags.Count == clients.Count - 2 && clients.All(id =>
            id == clientId || id == hostId || flags.TryGetValue(id, out var state) && state == required);
    private int localFlagRevocations;
    private readonly ParticipantBootstrapProfile bootstrapProfile;
    private uint? shipNetId;
    private OfflineMeetingObservation meetingObservation = OfflineMeetingObservation.Unknown;
    // One same-round tombstone supports source-observed Close following HUD despawn.
    private uint? lastMeetingNetId;
    private long bootstrapGeneration;
    private BootstrapEpoch? bootstrapEpoch;
    private bool participantReadyAttempted;
    private BootstrapEpoch? participantReadyLease;
    private sealed record PrimaryAssignment(int RoleId, long DeliveryOrdinal);
    private PrimaryAssignment? primaryAssignment;
    private Dictionary<uint, Component> components = new();
    private Dictionary<uint, PlayerInfo> playerInfos = new();
    private HashSet<int> clients = new();
    private Dictionary<uint, LobbyComponentState> lobby = new();
    private HashSet<int> departed = new();
    private Dictionary<int, bool> pendingKicks = new();
    private HashSet<int> returningClients = new();
    private int? removedClientId;
    private int? removalHostId;
    private bool? removedByBan;
    private HashSet<int> removalHostCandidates = new();
    private long generation;
    private long lastDeliverySequence;
    private long roundSequence;
    private long ownershipGeneration;
    private long subjectGeneration;
    private long taskAssignmentSequence;
    private uint? roundTaskOptionsNetId;
    private ActorEpoch? readyActor;
    private byte? lastEndReason;
    private bool? lastEndShowAd;
    private int? gameCode;
    private int? clientId;
    private int? hostId;
    private PeerPhase phase;
    private bool faulted;

    public OfflinePeerSession(IOfflinePeerBuffer? buffer = null, OfflineObservationMode observationMode = OfflineObservationMode.BaseOnly,
        OfflineTaskCatalogueProfile taskCatalogue = OfflineTaskCatalogueProfile.None,
        OfflineInfoBindingProfile infoBindingProfile = OfflineInfoBindingProfile.StrictImpostorServerManaged,
        ParticipantBootstrapProfile bootstrapProfile = ParticipantBootstrapProfile.None)
    {
        if (observationMode is not (OfflineObservationMode.BaseOnly or OfflineObservationMode.Ehr803OwnPrimaryRole))
            throw new ArgumentOutOfRangeException(nameof(observationMode));
        if (taskCatalogue is not (OfflineTaskCatalogueProfile.None or OfflineTaskCatalogueProfile.ImpostorPc19Skeld))
            throw new ArgumentOutOfRangeException(nameof(taskCatalogue));
        if (infoBindingProfile is not (OfflineInfoBindingProfile.StrictImpostorServerManaged or OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation))
            throw new ArgumentOutOfRangeException(nameof(infoBindingProfile));
        if (bootstrapProfile is not (ParticipantBootstrapProfile.None or ParticipantBootstrapProfile.Pc19SkeldStrict)
            || (bootstrapProfile != ParticipantBootstrapProfile.None
                && infoBindingProfile != OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation))
            throw new ArgumentOutOfRangeException(nameof(bootstrapProfile));
        this.bootstrapProfile = bootstrapProfile;
        this.infoBindingProfile = infoBindingProfile;
        this.buffer = buffer ?? new MemoryPeerBuffer();
        this.observationMode = observationMode;
        this.taskCatalogue = taskCatalogue;
    }

    /// <summary>Own-only read-only observation; never a gameplay/policy capability or full role inventory.</summary>
    public OfflineOwnPrimaryRoleObservation? OwnPrimaryRoleObservation
    {
        get
        {
            if (observationMode != OfflineObservationMode.Ehr803OwnPrimaryRole || faulted || primaryAssignment is not { } assignment
                || !clientId.HasValue || !hostId.HasValue || clientId == hostId || !clients.Contains(hostId.Value)
                || phase is not (PeerPhase.StartNotified or PeerPhase.ReadyBuffered)) return null;
            var owned = FindOwned(components, playerInfos, clientId);
            return owned is null ? null : new OfflineOwnPrimaryRoleObservation(
                new ActorEpoch(new RoundEpoch(new SessionEpoch(generation), roundSequence), ownershipGeneration),
                owned.PlayerNetId, owned.Info.PlayerId, assignment.RoleId, assignment.DeliveryOrdinal);
        }
    }

    internal bool LocalInitialTasksRevoked => FindOwned(components, playerInfos, clientId)?.Info.InitialTasksRevoked != false;

    /// <summary>Allowlisted own state only; unavailable before start, without a complete alive binding, or after fault.</summary>
    public OfflineOwnActorObservation? OwnActorObservation
    {
        get
        {
            if (faulted || phase is not (PeerPhase.StartNotified or PeerPhase.ReadyBuffered)) return null;
            var owned = FindOwned(components, playerInfos, clientId);
            if (owned is null || owned.Info.Dead || owned.Info.Disconnected) return null;
            return new OfflineOwnActorObservation(
                new ActorEpoch(new RoundEpoch(new SessionEpoch(generation), roundSequence), ownershipGeneration),
                owned.PlayerNetId, owned.TransformNetId, owned.InfoNetId, owned.Info.PlayerId,
                components[owned.TransformNetId].OwnMotion, owned.Info.OwnTasks, OwnPrimaryRoleObservation)
                { TaskAssignment = owned.Info.OwnTaskAssignment, GeneralOptions = components[owned.PlayerNetId].GeneralOptions };
        }
    }

    /// <summary>Immutable, offline-only structural selection. Not a live/native compatibility selector.</summary>
    public OfflineInfoBindingProfile InfoBindingProfile => infoBindingProfile;

    /// <summary>
    /// Separate receive-only subject projection. It deliberately cannot supply ActorEpoch or any
    /// owned/admission projection. Raw Info owner is unclassified provenance, not publisher authority.
    /// </summary>
    public OfflineOwnSubjectObservation? OwnSubjectObservation
    {
        get
        {
            if (infoBindingProfile != OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation
                || faulted || phase != PeerPhase.StartNotified) return null;
            var subject = FindSubjectBinding(components, playerInfos, clientId);
            if (subject is null || subject.Info.Dead || subject.Info.Disconnected) return null;
            var physics = components.Values.Where(component => component.Group == components[subject.PlayerNetId].Group
                && component.Index == 1 && component.SpawnType == 4 && component.Owner == clientId).ToArray();
            if (physics.Length != 1) return null;
            return new OfflineOwnSubjectObservation(
                new SubjectObservationEpoch(new RoundEpoch(new SessionEpoch(generation), roundSequence), subjectGeneration),
                subject.PlayerNetId, subject.TransformNetId, subject.InfoNetId, subject.Info.PlayerId,
                subject.Info.ClientId, new UnclassifiedInfoOwnerProvenance(components[subject.InfoNetId].Owner),
                components[subject.TransformNetId].OwnMotion, subject.Info.OwnTasks)
                { TaskAssignment = subject.Info.OwnTaskAssignment, GeneralOptions = components[subject.PlayerNetId].GeneralOptions,
                    Traversal = physics[0].Traversal ?? OfflineOwnTraversalObservation.Unknown, Meeting = meetingObservation };
        }
    }

    /// <summary>
    /// Current structural self Control/Physics/Transform binding, distinct from subject
    /// observations and fixture ownership. Requires a received transform sample and a live
    /// bootstrap lease, but does not establish native initialization or action permission.
    /// </summary>
    public ParticipantControlBinding? ParticipantControlBinding
    {
        get
        {
            if (infoBindingProfile != OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation
                || bootstrapProfile != ParticipantBootstrapProfile.Pc19SkeldStrict || faulted
                || phase != PeerPhase.StartNotified || bootstrapEpoch is not { } lease
                || clientId is not int self || !clients.Contains(self) || !hostId.HasValue
                || self == hostId || !clients.Contains(hostId.Value)) return null;
            var subject = FindSubjectBinding(components, playerInfos, self);
            if (subject is null || subject.Info.Dead || subject.Info.Disconnected) return null;
            var control = components[subject.PlayerNetId];
            var group = components.Where(pair => pair.Value.Group == control.Group).ToArray();
            if (group.Length != 3 || group.Any(pair => pair.Value.SpawnType != 4
                || pair.Value.Owner != self || pair.Value.PlayerId != subject.Info.PlayerId)
                || group.Select(pair => pair.Value.Index).OrderBy(index => index).SequenceEqual(new[] { 0, 1, 2 }) == false)
                return null;
            var physics = group.Single(pair => pair.Value.Index == 1);
            var transform = components[subject.TransformNetId];
            if (transform.OwnMotion is not { } motion || transform.OwnReceiveSequence != motion.Sequence
                || transform.Sequence != motion.Sequence) return null;
            return new ParticipantControlBinding(lease.Round, subjectGeneration, self, subject.Info.PlayerId,
                subject.PlayerNetId, physics.Key, subject.TransformNetId, subject.InfoNetId, motion, lease);
        }
    }

    /// <summary>Rechecks current reducer identity, original bootstrap lease and received sample.</summary>
    public bool IsCurrentParticipantControlBinding(ParticipantControlBinding expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        var current = ParticipantControlBinding;
        return current is not null && ReferenceEquals(expected.BootstrapLease, current.BootstrapLease)
            && expected.Round == current.Round && expected.Generation == current.Generation
            && expected.SelfClientId == current.SelfClientId && expected.PlayerId == current.PlayerId
            && expected.ControlNetId == current.ControlNetId && expected.PhysicsNetId == current.PhysicsNetId
            && expected.TransformNetId == current.TransformNetId && expected.InfoNetId == current.InfoNetId
            && ReferenceEquals(expected.Motion, current.Motion);
    }

    // A private host may confirm only the connected peer's own observed identity.
    // This also runs in the waiting room, before a bootstrap lease exists.
    internal (int Host, int Client, byte Player, uint Control, uint Transform, uint Info)? PrivateSubject()
    {
        if (bootstrapProfile != ParticipantBootstrapProfile.Pc19SkeldStrict ||
            infoBindingProfile != OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation ||
            faulted || phase is not (PeerPhase.SceneBuffered or PeerPhase.StartNotified) ||
            clientId is not int self || hostId is not int host || self == host ||
            !clients.Contains(host) || !clients.Contains(self) ||
            FindSubjectBinding(components, playerInfos, self) is not { Info.Disconnected: false } subject)
            return null;
        var transform = components[subject.TransformNetId];
        if (transform.Owner != self || transform.PlayerId != subject.Info.PlayerId) return null;
        return (host, self, subject.Info.PlayerId, subject.PlayerNetId, subject.TransformNetId, subject.InfoNetId);
    }

    public ParticipantMovementAssessment AssessParticipantMovement(ParticipantMovementInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var binding = ParticipantControlBinding;
        var missing = new List<ParticipantMovementMissingPredicate>();
        if (binding is null) missing.Add(ParticipantMovementMissingPredicate.own_control_binding);
        if (bootstrapEpoch is null || !participantReadyAttempted
            || !ReferenceEquals(participantReadyLease, bootstrapEpoch))
            missing.Add(ParticipantMovementMissingPredicate.original_bootstrap);
        if (binding is null) missing.Add(ParticipantMovementMissingPredicate.fresh_motion);
        // No receive observation supplies these native facts. GeneralOptions.RawSpeed is
        // deliberately not consulted: a raw option is not native PlayerPhysics speed.
        missing.AddRange(new[]
        {
            ParticipantMovementMissingPredicate.native_initialization,
            ParticipantMovementMissingPredicate.ordinary_mobility,
            ParticipantMovementMissingPredicate.meeting_inactive,
            ParticipantMovementMissingPredicate.vent_inactive,
            ParticipantMovementMissingPredicate.physics_speed,
            ParticipantMovementMissingPredicate.collision_geometry
        });
        return new ParticipantMovementAssessment(input, binding, missing);
    }

    public bool TryCreateParticipantMovementPlan(ParticipantMovementInput input,
        out ParticipantMovementPlan? plan, out ParticipantMovementAssessment assessment)
    {
        assessment = AssessParticipantMovement(input);
        plan = null;
        return false; // Structural ownership never substitutes for native physics permission.
    }

    /// <summary>
    /// Typed writer fence only; no movement-plan producer exists in this implementation.
    /// Transport must additionally enforce its original lease, inbound, time and send budgets.
    /// </summary>
    internal bool CanBufferParticipantMovement(ParticipantMovementPlan plan) =>
        plan is not null && !faulted && phase == PeerPhase.StartNotified && participantReadyAttempted
        && gameCode.HasValue && ReferenceEquals(participantReadyLease, plan.Binding.BootstrapLease)
        && IsCurrentParticipantControlBinding(plan.Binding)
        && components[plan.Binding.TransformNetId].Sequence == plan.BaseSequence
        && float.IsFinite(plan.X) && float.IsFinite(plan.Y)
        && plan.X is >= -50f and <= 50f && plan.Y is >= -50f and <= 50f;

    internal void BufferParticipantMovement(ParticipantMovementPlan plan)
    {
        if (!CanBufferParticipantMovement(plan))
            throw new PeerProtocolException("Stale or unavailable participant movement plan.");
        var component = components[plan.Binding.TransformNetId];
        var sequence = unchecked((ushort)(plan.BaseSequence + 1));
        Enqueue(PeerCodec.TransformData(gameCode!.Value, plan.Binding.TransformNetId, sequence,
            plan.X, plan.Y), DeliveryKind.Unreliable);
        // Advance only the output cursor. Never manufacture a received motion observation.
        // Exact base-sequence revalidation makes this plan single-use.
        components[plan.Binding.TransformNetId] = component with { Sequence = sequence };
    }

    /// <summary>Read-only structural ship receipt; never proof of native readiness or gameplay.</summary>
    public ParticipantBootstrapReceipt? BootstrapReceipt =>
        !faulted && phase == PeerPhase.StartNotified && bootstrapEpoch is not null && shipNetId is uint ship
        ? new(bootstrapProfile, ship, Snapshot.Round, bootstrapGeneration, ParticipantBootstrapPayloads.LayoutRevision) : null;

    internal bool LocalShipObserved => localHostMarker && !faulted && phase == PeerPhase.StartNotified
        && roundSequence == 1 && shipNetId.HasValue && roundTaskOptionsNetId.HasValue
        && clients.Count == 2 && clientId != hostId && hostId is int host && clients.Contains(host)
        && FindOwned(components, playerInfos, clientId) is { Info.Dead: false, Info.Disconnected: false }
        && FindSubjectBinding(components, playerInfos, host) is { Info.Disconnected: false };

    // Receive-only continuity, never an output capability. EHR 8.0.3 AssignRoles
    // broadcasts temporary Disconnected flags before restoring both Info records.
    internal bool LocalIntroMatches(ActorEpoch ready, bool completing)
    {
        var actor = Snapshot.Actor;
        return localHostMarker && !faulted && phase == PeerPhase.StartNotified && roundSequence == 1
            && actor.Round == ready.Round && actor.Generation - ready.Generation == localFlagRevocations
            && shipNetId.HasValue && roundTaskOptionsNetId.HasValue && clients.Count == 2
            && hostId is int host && clientId is int self && self != host && clients.Contains(self) && clients.Contains(host)
            && FindOwned(components, playerInfos, self) is { Info.Dead: false } local
            && FindSubjectBinding(components, playerInfos, host) is { } remote
            && local.Info.Disconnected == (localSelfFlag == IntroFlag.Pending)
            && remote.Info.Disconnected == (localHostFlag == IntroFlag.Pending)
            && (!completing || (localSelfFlag == localHostFlag && localSelfFlag != IntroFlag.Pending && LocalShipObserved));
    }

    internal bool LocalIntroRestored => localSelfFlag == IntroFlag.Restored && localHostFlag == IntroFlag.Restored;

    internal BootstrapEpoch? ParticipantBootstrapEpoch =>
        !faulted && phase == PeerPhase.StartNotified ? bootstrapEpoch : null;
    internal bool ParticipantReadyAttempted => participantReadyAttempted;

    internal bool CanBufferParticipantReady(BootstrapEpoch expected) =>
        bootstrapProfile == ParticipantBootstrapProfile.Pc19SkeldStrict && !faulted
        && phase == PeerPhase.StartNotified && !participantReadyAttempted
        && ReferenceEquals(expected, bootstrapEpoch) && BootstrapReceipt is not null
        && OwnSubjectObservation is not null && clientId != hostId && hostId.HasValue && clients.Contains(hostId.Value);

    internal void BufferParticipantReady(BootstrapEpoch expected)
    {
        if (!CanBufferParticipantReady(expected)) throw new PeerProtocolException("Stale or unavailable participant bootstrap lease.");
        Enqueue(PeerCodec.Ready(gameCode!.Value, clientId!.Value), DeliveryKind.Reliable);
        participantReadyAttempted = true;
        participantReadyLease = expected;
        // Deliberately retain StartNotified: this is a lifecycle attempt, not owned-fixture Ready.
    }

    // A cross-client comparison for an isolated lobby. No names, poses, roles or actions.
    internal (int Client, byte Player, uint Control, uint Transform, uint Info)[]? LocalLobbyMembers()
    {
        if (pendingLocalSettings != null || !localHostMarker || faulted || phase != PeerPhase.SceneBuffered || roundSequence != 0
            || clientId == hostId || !clients.Contains(hostId ?? -1) || !clients.Contains(clientId ?? -1))
            return null;
        return BoundLocalMembers();
    }

    // Receive-only. Keep the existing solo Ready and movement checks separate.
    internal uint? LocalPairShip(ActorEpoch lobbyActor, int host, int self, int seats,
        (int Client, byte Player, uint Control, uint Transform, uint Info)[] expected, bool restored = false)
    {
        // Temporary Info disconnections during EHR intro revoke output. Only
        // the read-only end check can account for those generation changes.
        if (restored && (!LocalIntroRestored || !AllOtherGuests(localOtherFlags, IntroFlag.Restored))) return null;
        var generation = lobbyActor.Generation + (restored ? localFlagRevocations : 0);
        if (!localHostMarker || faulted || phase != PeerPhase.StartNotified || roundSequence != 1
            || hostId != host || clientId != self || host == self || clients.Count is < 2 or > 15
            || expected.Length != clients.Count || seats < clients.Count
            || !clients.Contains(host) || !clients.Contains(self) || lobbyActor.Round.Sequence != 0
            || Snapshot.Actor != new ActorEpoch(new RoundEpoch(lobbyActor.Round.Session, 1), generation)
            || roundTaskOptionsNetId is not uint optionsId || !lobby.TryGetValue(optionsId, out var manager)
            || manager.Options is not { Map: 0 } options || options.MaxPlayers != seats
            || BoundLocalMembers() is not { } current || !current.SequenceEqual(expected))
            return null;
        return shipNetId;
    }

    // Evidence only. The initial cursor can survive a revoked pose. Never use
    // this classification as a movement lease or export coordinates.
    internal (bool Advanced, bool Retained, bool Snap)? LocalPairMotion(long baseline)
    {
        if (!localHostMarker || faulted || phase != PeerPhase.StartNotified || roundSequence != 1
            || clients.Count != 3 || clientId == hostId || !LocalIntroRestored || !AllOtherGuests(localOtherFlags, IntroFlag.Restored)
            || FindOwned(components, playerInfos, clientId) is not { Info.Dead: false, Info.Disconnected: false } own)
            return null;
        var t = components[own.TransformNetId];
        if (t.OwnReceiveSequence is not ushort sequence || sequence != t.Sequence) return null;
        bool advanced = t.LocalCursorRevision > baseline;
        return (advanced, advanced && t.OwnMotion is { } motion && motion.Sequence == sequence
            && motion.Revision == t.LocalCursorRevision, advanced && t.LocalCursorSnap);
    }

    internal byte[]? LocalPairReadyRequest(ActorEpoch lobbyActor, int host, int self, int seats,
        (int Client, byte Player, uint Control, uint Transform, uint Info)[] expected, uint ship) =>
        LocalPairShip(lobbyActor, host, self, seats, expected) == ship
        && gameCode is int game && clientId is int own ? PeerCodec.Ready(game, own) : null;

    private (int Client, byte Player, uint Control, uint Transform, uint Info)[]? BoundLocalMembers()
    {
        var members = new List<(int, byte, uint, uint, uint)>();
        foreach (var id in clients.Order())
        {
            if (FindSubjectBinding(components, playerInfos, id) is not { Info.Dead: false, Info.Disconnected: false } b)
                return null;
            members.Add((id, b.Info.PlayerId, b.PlayerNetId, b.TransformNetId, b.InfoNetId));
        }
        return members.ToArray();
    }

    // Advertised room setting only. A legacy SyncSettings payload never supplies it.
    internal byte? LocalAdvertisedSeats()
    {
        if (!localHostMarker || faulted || phase != PeerPhase.SceneBuffered || roundSequence != 0)
            return null;
        byte? seats = null;
        foreach (var state in lobby.Values)
        {
            if (state.Options is not { } options) continue;
            if (seats.HasValue || options.MaxPlayers < clients.Count) return null;
            seats = options.MaxPlayers;
        }
        return seats;
    }

    // Read-only Local diagnostic. Never return a location or another player's motion.
    internal (long Revision, bool Edge, bool NearZero, OfflineMotionObservationKind Kind)? LocalPoseCategory(bool afterIntro = false)
    {
        if (afterIntro ? !LocalShipObserved : phase != PeerPhase.SceneBuffered || roundSequence != 0) return null;
        if (!localHostMarker || faulted
            || clients.Count != 2 || clientId == hostId || clientId is not int self
            || FindOwned(components, playerInfos, self) is not { } own || own.Info.Dead || own.Info.Disconnected)
            return null;
        var transform = components[own.TransformNetId];
        if (transform.OwnMotion is not { } sample || sample.Sequence != transform.OwnReceiveSequence
            || sample.Sequence != transform.Sequence) return null;
        return (sample.Revision, sample.QuantizedX is 0 or ushort.MaxValue || sample.QuantizedY is 0 or ushort.MaxValue,
            Math.Abs(sample.X) < 0.01f && Math.Abs(sample.Y) < 0.01f, sample.Kind);
    }

    // Compare only against this session's assigned actor. Never bind from a host witness.
    internal (ushort Sequence, long? Revision, bool Snap)? LocalIntroCursor()
    {
        if (!LocalShipObserved || FindOwned(components, playerInfos, clientId) is not { } own) return null;
        var transform = components[own.TransformNetId];
        return transform.OwnReceiveSequence is ushort seq && seq == transform.Sequence
            ? (seq, transform.LocalCursorRevision, transform.LocalCursorSnap) : null;
    }

    internal bool MatchesLocalSubject(int client, byte player, uint control, uint transform) =>
        localHostMarker && clientId == client && clientId != hostId
        && FindOwned(components, playerInfos, client) is { } own && own.PlayerNetId == control
        && own.Info.PlayerId == player && own.TransformNetId == transform;

    internal bool MatchesLocalWalker(int client, byte player, uint control, uint transform, ushort sequence) =>
        MatchesLocalSubject(client, player, control, transform)
        && components[transform].OwnReceiveSequence == sequence;

    internal bool MatchesPairSpawn(int client, byte player, uint control, uint transform, ushort initial, int guests = 2) =>
        guests is >= 1 and <= 14 && clients.Count == guests + 1 && MatchesLocalWalker(client, player, control, transform, initial)
        && components[transform].Sequence == initial && components[transform].LocalCursorRevision is null;

    // Only the assigned client can supply the Ready identity. No raw writer or caller-supplied ID.
    internal byte[]? LocalReadyRequest(ActorEpoch expected) =>
        LocalShipObserved && Snapshot.Actor == expected && gameCode is int game && clientId is int self
            && clients.Contains(self) ? PeerCodec.Ready(game, self) : null;

    internal byte[]? LocalColorRequest(ActorEpoch expected, int priorGuests = 0)
    {
        if (LocalNameRequest(expected, priorGuests) is null || Snapshot is not
            { GameCode: int code, HostId: int host, OwnedPlayerNetId: uint own }) return null;
        return PeerCodec.LocalCheckColor(code, host, own, priorGuests + 1);
    }

    // Both network IDs come from the roster. Only the newest guest can request cosmetics.
    internal byte[]? LocalNameRequest(ActorEpoch expected, int priorGuests = 0)
    {
        if (!localHostMarker || faulted || phase != PeerPhase.SceneBuffered || roundSequence != 0
            || priorGuests is < 0 or > 13 || clients.Count != priorGuests + 2
            || (priorGuests > 0 && LocalLobbyMembers() is null)
            || clientId is not int self || hostId is not int host || self == host
            || !clients.Contains(host) || !clients.Contains(self) || gameCode is not int code
            || Snapshot.Actor != expected || !lobby.Values.Any(state => state.Options is not null)
            || FindOwned(components, playerInfos, self) is not { } own || own.Info.Disconnected || own.Info.Dead)
            return null;
        return PeerCodec.LocalCheckName(code, host, own.PlayerNetId, priorGuests + 1);
    }

    public PeerSnapshot Snapshot
    {
        get
        {
            var owned = FindOwned(components, playerInfos, clientId);
            return new PeerSnapshot(new SessionEpoch(generation), phase, clientId, hostId, gameCode,
                owned?.PlayerNetId, owned?.TransformNetId, lastDeliverySequence, components.Count, faulted)
            { RoundSequence = roundSequence, OwnershipGeneration = ownershipGeneration,
                LastEndReason = lastEndReason, LastEndShowAd = lastEndShowAd };
        }
    }

    public OfflineLobbyDiagnostics LobbyDiagnostics => new(clients.Count, lobby.Count,
        lobby.Values.Any(value => value.Options is not null), lobby.Values.Any(value => value.Votes is not null));

    public SessionEpoch BeginOfflineJoin(int requestedGameCode)
    {
        Disconnect();
        generation = checked(generation + 1);
        Enqueue(PeerCodec.JoinGame(requestedGameCode), DeliveryKind.Reliable);
        gameCode = requestedGameCode;
        phase = PeerPhase.AwaitingJoinedGame;
        return new SessionEpoch(generation);
    }

    public void Disconnect()
    {
        localHostMarker = false;
        pendingLocalSettings = null;
        localSelfFlag = localHostFlag = IntroFlag.Initial;
        localOtherFlags.Clear();
        localFlagRevocations = 0;
        buffer.Clear();
        components.Clear();
        playerInfos.Clear();
        clients.Clear();
        lobby.Clear();
        departed.Clear();
        pendingKicks.Clear();
        returningClients.Clear();
        removedClientId = removalHostId = null;
        removedByBan = null;
        removalHostCandidates.Clear();
        gameCode = clientId = hostId = null;
        lastDeliverySequence = 0;
        roundSequence = 0;
        ownershipGeneration = 0;
        subjectGeneration = 0;
        taskAssignmentSequence = 0;
        roundTaskOptionsNetId = null;
        readyActor = null;
        shipNetId = null;
        meetingObservation = OfflineMeetingObservation.Unknown;
        lastMeetingNetId = null;
        bootstrapGeneration = 0;
        bootstrapEpoch = null;
        participantReadyAttempted = false;
        participantReadyLease = null;
        primaryAssignment = null;
        lastEndReason = null;
        lastEndShowAd = null;
        phase = PeerPhase.Disconnected;
        faulted = false;
    }

    /// <summary>
    /// deliverySequence is a local ordered fixture/adapter ordinal, NOT a field on the wire.
    /// Epoch checking cannot authenticate delayed datagrams reused on a live socket.
    /// Rejecting malformed current-epoch input latches a fault without partial admission/mutation.
    /// </summary>
    public bool TryReceiveOffline(SessionEpoch epoch, long deliverySequence, ReadOnlyMemory<byte> payload, out string rejection, long? receivedAtMilliseconds = null)
        => TryReceiveOffline(epoch, deliverySequence, payload, out rejection, receivedAtMilliseconds, null, out _);

    internal bool TryReceiveOffline(SessionEpoch epoch, long deliverySequence, ReadOnlyMemory<byte> payload,
        out string rejection, long? receivedAtMilliseconds, int? localProbeGame,
        out (bool Counter, bool Settings, bool Options, bool OwnLabel, bool? OwnColorMatch, bool CustomSettings) acceptedLobby,
        bool localStartSettings = false, bool observeLocalShip = false, bool localReady = false, bool localIntro = false,
        int localPriorGuests = 0, int localGuestLimit = 0, bool reliableGroupDelivery = false,
        bool groupIdentityConfirmed = false, bool observePairStart = false,
        (int Client, uint Control)? settingsHostHint = null, (int Host, int Slot)? privateRoom = null)
    {
        acceptedLobby = default;
        bool sawCounter = false, sawSettings = false, sawOwnLabel = false, sawCustomSettings = false;
        bool? ownColorMatch = null;
        rejection = "";
        if (epoch.Value != generation || phase == PeerPhase.Disconnected || deliverySequence <= lastDeliverySequence || deliverySequence <= 0)
        {
            rejection = "Stale, duplicate, or disconnected offline delivery.";
            return false;
        }
        if (faulted) { rejection = "Session faulted; begin a fresh offline epoch."; return false; }

        // Decode and validate every event before committing any identity, ownership or sequence.
        try
        {
            if (receivedAtMilliseconds < 0) throw new PeerProtocolException("Negative receive timestamp.");
            bool observeIntro = localIntro && localReady && observeLocalShip && localHostMarker
                && localProbeGame.HasValue && localProbeGame == gameCode && observationMode == OfflineObservationMode.BaseOnly
                && phase == PeerPhase.StartNotified && roundSequence == 1 && shipNetId.HasValue && roundTaskOptionsNetId.HasValue;
            var selfFlag = localSelfFlag;
            var hostFlag = localHostFlag;
            var otherFlags = localOtherFlags;
            bool ownFlagChanged = false;
            int introSize = observePairStart ? localGuestLimit + 1 : 2;
            bool pairIntro = observePairStart && observeIntro && clients.Count == introSize;
            bool pairConnected = pairIntro && clients.All(id =>
                FindSubjectBinding(components, playerInfos, id) is { Info.Dead: false, Info.Disconnected: false });
            bool afterLocalReady = observeLocalShip && localStartSettings && localReady && (LocalShipObserved || pairConnected)
                && localProbeGame.HasValue && localProbeGame == gameCode && observationMode == OfflineObservationMode.BaseOnly;
            // EHR AssignRoles calls SetRoleSelf after both temporary Info updates.
            // Keep this exception distinct from ordinary connected-only assignments.
            bool pendingSelfPresentation = observeIntro && localStartSettings
                && selfFlag == IntroFlag.Pending && hostFlag == IntroFlag.Pending
                && (!pairIntro || AllOtherGuests(otherFlags, IntroFlag.Pending));
            bool group = localGuestLimit != 0;
            if (observePairStart && (localGuestLimit is < 1 or > 14 || !groupIdentityConfirmed || !localHostMarker
                || clients.Count != introSize || !observeLocalShip || localStartSettings != reliableGroupDelivery
                || phase is not (PeerPhase.SceneBuffered or PeerPhase.StartNotified)))
                throw new PeerProtocolException("Invalid Local roster scope.");
            if ((group || localPriorGuests != 0) && (localGuestLimit is < 1 or > 14 || localPriorGuests < 0
                || localPriorGuests >= localGuestLimit || !localProbeGame.HasValue
                || (!observePairStart && (localStartSettings || observeLocalShip))
                || ((localReady || localIntro) && !pairIntro) || observationMode != OfflineObservationMode.BaseOnly
                || infoBindingProfile != OfflineInfoBindingProfile.StrictImpostorServerManaged))
                throw new PeerProtocolException("Invalid Local roster scope.");
            bool assisted = privateRoom.HasValue;
            if (privateRoom is { } local && (group || !localProbeGame.HasValue || localProbeGame != gameCode
                || local.Slot is < 1 or > 14 || local.Host < 0 || observationMode != OfflineObservationMode.Ehr803OwnPrimaryRole
                || infoBindingProfile != OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation
                || bootstrapProfile != ParticipantBootstrapProfile.Pc19SkeldStrict))
                throw new PeerProtocolException("Invalid assisted Local scope.");
            int lobbyLimit = assisted ? 15 : group ? localGuestLimit + 1 : 2;
            var events = PeerCodec.Decode(payload, observationMode, infoBindingProfile, localProbeGame,
                localStartSettings, afterLocalReady, pendingSelfPresentation, localPriorGuests, localGuestLimit,
                privateRoom?.Slot);
            var nextComponents = new Dictionary<uint, Component>(components);
            var nextInfos = new Dictionary<uint, PlayerInfo>(playerInfos);
            var nextClients = new HashSet<int>(clients);
            var nextLobby = new Dictionary<uint, LobbyComponentState>(lobby);
            var nextDeparted = new HashSet<int>(departed);
            var nextKicks = new Dictionary<int, bool>(pendingKicks);
            var nextReturning = new HashSet<int>(returningClients);
            var nextRound = roundSequence;
            var nextShipNetId = shipNetId;
            var nextMeeting = meetingObservation;
            var nextLastMeetingNetId = lastMeetingNetId;
            var nextBootstrapGeneration = bootstrapGeneration;
            var nextBootstrapEpoch = bootstrapEpoch;
            var nextParticipantReadyAttempted = participantReadyAttempted;
            var invalidateBootstrap = false;
            var nextOwnershipGeneration = ownershipGeneration;
            var nextSubjectGeneration = subjectGeneration;
            var nextTaskAssignmentSequence = taskAssignmentSequence;
            var nextRoundTaskOptionsNetId = roundTaskOptionsNetId;
            var nextPrimaryAssignment = primaryAssignment;
            var nextEndReason = lastEndReason;
            var nextEndShowAd = lastEndShowAd;
            var clearOutput = false;
            // Wait/Joined also clear obsolete offline Join buffers. That housekeeping must not
            // revoke the controller's still-owned return attempt or masquerade as actor loss.
            var invalidateActor = false;
            var invalidateSubject = false;
            var nextRemoved = removedClientId;
            var nextRemovalHost = removalHostId;
            var nextRemovedByBan = removedByBan;
            var nextRemovalCandidates = new HashSet<int>(removalHostCandidates);
            var nextClient = clientId;
            var nextHost = hostId;
            var nextLocalHostMarker = localHostMarker;
            var pendingSettings = pendingLocalSettings;
            if (pendingSettings is { } pending &&
                (settingsHostHint != (pending.Host, pending.Control) || !group || observePairStart
                    || receivedAtMilliseconds is not long arrival || arrival < pending.Time || arrival - pending.Time > 500
                    || deliverySequence - pending.Ordinal > 8))
                throw new PeerProtocolException("Group settings source absent.");
            var nextPhase = phase;
            foreach (var message in events)
            {
                if (message.GameCode != gameCode) throw new PeerProtocolException("Cross-game delivery.");
                if (assisted && (message is PrivacyEvent { IsPublic: true } ||
                    !reliableGroupDelivery && message is JoinedEvent or PeerJoinedEvent or StartEvent or EndEvent))
                    throw new PeerProtocolException("Invalid private membership delivery.");
                // EHR can send directed display names after both reliable replies.
                // Still validate recipient, phase, eligible Control and Info below.
                if (group && !reliableGroupDelivery && message is LobbyCosmeticEvent unreliable
                    && !(groupIdentityConfirmed && unreliable.Call == 6 && unreliable.Target.HasValue))
                    throw new PeerProtocolException(unreliable.Call switch
                    {
                        6 when unreliable.Target.HasValue => "Unreliable Local directed name.",
                        6 => "Unreliable Local broadcast name.",
                        8 => "Unreliable Local color.",
                        _ => "Unreliable Local item."
                    });
                if (group && message is RemovedEvent or KickEvent)
                    throw new PeerProtocolException("Local group removal.");
                if (group && message is DespawnEvent gone)
                {
                    // Only the empty singleton LobbyBehaviour can retire on the way to Skeld.
                    // The ordinary despawn reducer below removes it, making repeats invalid.
                    if (!nextComponents.TryGetValue(gone.NetId, out var part) || part.SpawnType != 2
                        || part.Owner != -2 || !nextLobby.ContainsKey(gone.NetId))
                        throw new PeerProtocolException("Local group component removed.");
                    if (!observePairStart || !reliableGroupDelivery || gone.Target.HasValue
                        || nextPhase != PeerPhase.StartNotified || nextRound != 1 || nextShipNetId.HasValue
                        || !nextRoundTaskOptionsNetId.HasValue || nextClients.Count != introSize)
                        throw new PeerProtocolException("Local lobby teardown out of sequence.");
                }
                if (group && ((message is StartEvent && (!observePairStart || !reliableGroupDelivery))
                    || message is EndEvent or WaitForHostEvent or PrivacyEvent { IsPublic: true }
                    || (message is JoinedEvent or PeerJoinedEvent && !reliableGroupDelivery)))
                    throw new PeerProtocolException("Local probe roster changed.");
                bool lobbyCount = nextClients.Count >= 2 && nextClients.Count <= lobbyLimit;
                if (nextPhase == PeerPhase.Removed)
                {
                    // Bounded terminal acknowledgements cannot restore membership, IDs or commands.
                    if (message is RemovedEvent acknowledgement && acknowledgement.ClientId == nextRemoved &&
                        ((acknowledgement.HostId == nextRemovalHost && acknowledgement.HostId != nextRemoved) || nextRemovalCandidates.Contains(acknowledgement.HostId)))
                    {
                        // A removed host may observe a replacement from its pre-terminal membership.
                        // Lock the first consistent acknowledgement; this never grants active authority.
                        nextRemovalHost = acknowledgement.HostId;
                        nextRemovalCandidates.Clear();
                        continue;
                    }
                    if (message is KickEvent repeatedKick && repeatedKick.ClientId == nextRemoved && nextRemovedByBan == repeatedKick.IsBan)
                        continue;
                    throw new PeerProtocolException("Delivery after terminal removal.");
                }
                if (message is JoinedEvent joined)
                {
                    if (privateRoom is { } expected && (!joined.LocalHostMarker || joined.HostId != expected.Host
                        || joined.ClientId == joined.HostId)) throw new PeerProtocolException("Private host mismatch.");
                    if (group && (!joined.LocalHostMarker || joined.Clients.Length != localPriorGuests + 1
                        || joined.HostId == joined.ClientId))
                        throw new PeerProtocolException("Local probe roster changed.");
                    var returning = nextPhase is PeerPhase.AwaitingReturn or PeerPhase.WaitingForHost;
                    if (!returning && (nextPhase != PeerPhase.AwaitingJoinedGame || nextClient.HasValue))
                        throw new PeerProtocolException("Unexpected or repeated JoinedGame.");
                    if (returning && (joined.ClientId != nextClient || joined.HostId != nextHost))
                        throw new PeerProtocolException("Return changed client identity or host; fresh epoch required.");
                    if (joined.HostId != joined.ClientId && !joined.Clients.Contains(joined.HostId))
                        throw new PeerProtocolException("Host is absent from joined membership.");
                    nextClient = joined.ClientId;
                    nextHost = joined.HostId;
                    nextLocalHostMarker = (assisted || !returning) && joined.LocalHostMarker;
                    nextClients.Clear();
                    nextClients.UnionWith(joined.Clients);
                    nextClients.Add(joined.ClientId);
                    if (returning)
                    {
                        // JoinedGame enumerates all server members, including peers still in limbo.
                        // One later JoinGame observation per retained old-round peer is permitted.
                        nextReturning.IntersectWith(nextClients);
                        nextReturning.Remove(joined.ClientId);
                        nextReturning.Remove(joined.HostId);
                        nextDeparted.Clear(); nextKicks.Clear();
                        clearOutput = true;
                    }
                    nextPhase = PeerPhase.Joined;
                    continue;
                }
                if (message is WaitForHostEvent waiting)
                {
                    if (nextPhase != PeerPhase.AwaitingReturn || waiting.ClientId != nextClient || nextClient == nextHost)
                        throw new PeerProtocolException("UnsupportedWaitForHost.");
                    nextPhase = PeerPhase.WaitingForHost;
                    clearOutput = true;
                    continue;
                }
                if (!nextClient.HasValue) throw new PeerProtocolException("No server-assigned client identity.");
                if (message is RelayEvent relay && relay.Target.HasValue && relay.Target != nextClient)
                    throw new PeerProtocolException("Cross-client targeted delivery.");
                // No old actor/state update can restore ownership while awaiting a fresh lobby.
                if ((nextPhase is PeerPhase.Ended or PeerPhase.AwaitingReturn or PeerPhase.WaitingForHost) &&
                    message is not (RemovedEvent or KickEvent or DespawnEvent or PrivacyEvent))
                    throw new PeerProtocolException("Unsupported delivery while between rounds.");
                var previousOwned = FindOwned(nextComponents, nextInfos, nextClient);
                var previousSubject = infoBindingProfile == OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation
                    ? FindSubjectBinding(nextComponents, nextInfos, nextClient) : null;
                // Reliable, color-confirmed Local broadcasts can overlap the first Start notification.
                bool localStartBroadcast = observeLocalShip && localStartSettings
                    && message is LobbyNamesReceiptEvent or LobbyCounterReceiptEvent or EhrSettingsReceiptEvent { Target: null }
                        or LobbyCosmeticEvent { Call: 6, Target: null }
                    && localProbeGame == message.GameCode && nextPhase == PeerPhase.StartNotified
                    && nextRound == 1 && !nextShipNetId.HasValue && nextLocalHostMarker
                    && nextHost == hostId && nextClient == clientId && nextClients.Count == introSize
                    && nextClient != nextHost && nextClients.Contains(nextClient.Value)
                    && previousOwned is { Info.Dead: false, Info.Disconnected: false };
                // Local countdown broadcasts can follow Start in the same reliable batch.
                // Only consume these display records while waiting for the first ship.
                localStartBroadcast |= assisted && reliableGroupDelivery && nextLocalHostMarker &&
                    message is LobbyNamesReceiptEvent or LobbyCounterReceiptEvent or LobbyCosmeticEvent { Call: 6, Target: null }
                    && nextPhase == PeerPhase.StartNotified && !nextShipNetId.HasValue && lobbyCount &&
                    nextHost == privateRoom?.Host && nextClient == clientId && nextClients.Contains(nextClient.Value) &&
                    previousSubject is { Info.Dead: false, Info.Disconnected: false };
                switch (message)
                {
                    case PeerJoinedEvent peerJoined:
                        if (nextLocalHostMarker && ((!group && !assisted) || nextClients.Count >= lobbyLimit))
                            throw new PeerProtocolException("Local probe roster changed.");
                        RequireLobbyPhase(nextPhase);
                        if (peerJoined.HostId != nextHost) throw new PeerProtocolException("UnsupportedHostMigration.");
                        if (nextClients.Contains(peerJoined.ClientId) && nextReturning.Remove(peerJoined.ClientId)) break;
                        if (nextClients.Count >= ProtocolProfile.MaxClients || nextDeparted.Contains(peerJoined.ClientId) || !nextClients.Add(peerJoined.ClientId))
                            throw new PeerProtocolException("Repeated or over-limit peer membership.");
                        break;
                    case RemovedEvent removed:
                        if (!nextClients.Contains(removed.ClientId)) throw new PeerProtocolException("Removal names an unadmitted client.");
                        if (removed.ClientId == nextClient)
                        {
                            if (removed.HostId == removed.ClientId || !nextClients.Contains(removed.HostId))
                                throw new PeerProtocolException("Unsupported terminal host state.");
                            if (removed.ClientId != nextHost && removed.HostId != nextHost)
                                throw new PeerProtocolException("UnsupportedHostMigration.");
                            nextRemoved = nextClient;
                            nextRemovalHost = removed.HostId;
                            nextRemovalCandidates.Clear();
                            nextRemovedByBan = nextKicks.TryGetValue(removed.ClientId, out var priorBan) ? priorBan : null;
                            nextClient = nextHost = null;
                            nextPhase = PeerPhase.Removed;
                            nextComponents.Clear(); nextInfos.Clear(); nextClients.Clear(); nextLobby.Clear(); nextKicks.Clear(); nextDeparted.Clear();
                            nextReturning.Clear();
                            break;
                        }
                        if (removed.ClientId == nextHost || removed.HostId != nextHost)
                            throw new PeerProtocolException("UnsupportedHostMigration.");
                        if (nextPhase is not (PeerPhase.Ended or PeerPhase.AwaitingReturn or PeerPhase.WaitingForHost)) RequireLobbyPhase(nextPhase);
                        if (nextDeparted.Count >= ProtocolProfile.MaxClients) throw new PeerProtocolException("Departed-client history limit; fresh epoch required.");
                        nextClients.Remove(removed.ClientId);
                        nextDeparted.Add(removed.ClientId);
                        nextKicks.Remove(removed.ClientId);
                        nextReturning.Remove(removed.ClientId);
                        PurgeClient(removed.ClientId, nextComponents, nextInfos, nextLobby);
                        break;
                    case KickEvent kick:
                        if (!nextClients.Contains(kick.ClientId)) throw new PeerProtocolException("Kick names an unadmitted client.");
                        if (nextKicks.TryGetValue(kick.ClientId, out var previousBan) && previousBan != kick.IsBan)
                            throw new PeerProtocolException("Inconsistent repeated kick.");
                        if (kick.ClientId == nextClient)
                        {
                            nextRemoved = nextClient;
                            nextRemovalHost = nextHost;
                            nextRemovalCandidates = nextClient == nextHost
                                ? nextClients.Where(id => id != nextClient).ToHashSet() : new HashSet<int>();
                            nextRemovedByBan = kick.IsBan;
                            nextClient = nextHost = null;
                            nextPhase = PeerPhase.Removed;
                            nextComponents.Clear(); nextInfos.Clear(); nextClients.Clear(); nextLobby.Clear(); nextKicks.Clear(); nextDeparted.Clear();
                            nextReturning.Clear();
                        }
                        else
                        {
                            if (kick.ClientId == nextHost) throw new PeerProtocolException("UnsupportedHostMigration.");
                            nextKicks[kick.ClientId] = kick.IsBan;
                        }
                        break;
                    case SceneEvent scene:
                        if (!nextClients.Contains(scene.ClientId)) throw new PeerProtocolException("Scene names an unadmitted client.");
                        break; // Observation only, including an echo of our own ID.
                    case ReadyEvent ready:
                        if (!nextClients.Contains(ready.ClientId)) throw new PeerProtocolException("Ready names an unadmitted client.");
                        break; // Never acknowledges BufferReady or grants readiness.
                    case StartEvent:
                        if (nextPhase != PeerPhase.SceneBuffered) throw new PeerProtocolException("Unexpected start notification.");
                        if (nextRound == long.MaxValue) throw new PeerProtocolException("Round sequence exhausted; fresh epoch required.");
                        nextRound++;
                        nextMeeting = OfflineMeetingObservation.Unknown;
                        nextLastMeetingNetId = null;
                        nextShipNetId = null;
                        nextBootstrapEpoch = null;
                        nextParticipantReadyAttempted = false;
                        invalidateBootstrap = bootstrapProfile != ParticipantBootstrapProfile.None;
                        // Options are a necessary cross-check, not detection of actual ShipStatus.
                        // Catalogue use also requires the immutable, explicit constructor selection.
                        nextRoundTaskOptionsNetId = nextLobby
                            .Where(pair => pair.Value.Options?.Map == 0)
                            .Select(pair => (uint?)pair.Key).SingleOrDefault();
                        ClearOwnTaskAssignments(nextInfos, nextClient.Value);
                        ClearOwnTraversal(nextComponents, nextClient.Value);
                        nextPrimaryAssignment = null;
                        nextReturning.Clear();
                        nextPhase = PeerPhase.StartNotified;
                        break;
                    case EndEvent end:
                        if (nextPhase is not (PeerPhase.StartNotified or PeerPhase.ReadyBuffered))
                            throw new PeerProtocolException("End notification requires an observed start.");
                        nextPhase = PeerPhase.Ended;
                        nextShipNetId = null;
                        nextBootstrapEpoch = null;
                        invalidateBootstrap = bootstrapProfile != ParticipantBootstrapProfile.None;
                        nextPrimaryAssignment = null;
                        nextRoundTaskOptionsNetId = null;
                        nextEndReason = end.Reason;
                        nextEndShowAd = end.ShowAd; // Diagnostic only; never displays or requests an advertisement.
                        nextReturning = new HashSet<int>(nextClients);
                        nextComponents.Clear(); nextInfos.Clear(); nextLobby.Clear(); nextKicks.Clear();
                        clearOutput = true;
                        invalidateActor = true;
                        invalidateSubject = infoBindingProfile == OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation;
                        break;
                    case PrivacyEvent:
                        // Normal server join batch includes this observation; it grants no authority.
                        break;
                    case LobbyCosmeticEvent cosmetic:
                        // The existing relay check already requires an assigned-self recipient.
                        if (localProbeGame.HasValue && cosmetic.Target.HasValue
                            && (!nextLocalHostMarker || !lobbyCount || nextHost == nextClient
                                || cosmetic.Call != 6 || !cosmetic.InfoNetId.HasValue))
                            throw new PeerProtocolException("Unsupported targeted cosmetic observation.");
                        bool roundNamePresentation = cosmetic.Call == 6
                            && observationMode == OfflineObservationMode.Ehr803OwnPrimaryRole
                            && infoBindingProfile == OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation
                            && nextPhase == PeerPhase.StartNotified;
                        // StartGameHost restores the local host name before spawning ShipStatus.
                        // Require the existing host binding and discard the display name.
                        if (!roundNamePresentation && !localStartBroadcast)
                            RequireLobbyPhase(nextPhase, "Lobby cosmetic after start.");
                        if (!nextComponents.TryGetValue(cosmetic.SourceNetId, out var cosmeticSource)
                            || cosmeticSource.SpawnType != 4 || cosmeticSource.Index != 0
                            || !nextClients.Contains(cosmeticSource.Owner))
                            throw new PeerProtocolException("Cosmetic source is not an admitted Control component.");
                        var cosmeticBinding = FindSubjectBinding(nextComponents, nextInfos, cosmeticSource.Owner);
                        if (localStartBroadcast && (cosmeticSource.Owner != nextHost || !cosmetic.InfoNetId.HasValue))
                            throw new PeerProtocolException("Lobby cosmetic after start.");
                        if (cosmeticBinding is null || cosmeticBinding.PlayerNetId != cosmetic.SourceNetId
                            || (!roundNamePresentation && cosmeticBinding.Info.Dead) || cosmeticBinding.Info.Disconnected)
                            throw new PeerProtocolException("Cosmetic source lacks a complete eligible participant binding.");
                        if (cosmetic.InfoNetId.HasValue &&
                            (cosmetic.InfoNetId.Value != cosmeticBinding.InfoNetId
                                || !nextInfos.TryGetValue(cosmetic.InfoNetId.Value, out var cosmeticInfo)
                                || cosmeticInfo.ClientId != cosmeticSource.Owner
                                || cosmeticInfo.PlayerId != cosmeticSource.PlayerId))
                            throw new PeerProtocolException("Cosmetic Info reference disagrees with its Control binding.");
                        sawOwnLabel |= (!group || reliableGroupDelivery) && nextLocalHostMarker && cosmetic.Call == 6 && cosmetic.BotLabel
                            && cosmeticSource.Owner == nextClient && cosmetic.InfoNetId == cosmeticBinding.InfoNetId;
                        if (nextLocalHostMarker && cosmetic.Call == 8 && !cosmetic.Target.HasValue
                            && cosmeticSource.Owner == nextClient && cosmetic.InfoNetId == cosmeticBinding.InfoNetId)
                            ownColorMatch = cosmetic.BotColor && ownColorMatch != false;
                        // The recognized bounded body was fully consumed. Discard presentation values;
                        // this cannot mutate identity, own role, actor generation or output authority.
                        break;
                    case LocalResetReceiptEvent:
                    case TaskAssignmentEvent:
                        // Only reliable, post-restoration receipts on this Local probe.
                        bool restoredLocal = observeIntro && afterLocalReady && nextPhase == PeerPhase.StartNotified
                            && selfFlag == IntroFlag.Restored && hostFlag == IntroFlag.Restored
                            && (!pairIntro || AllOtherGuests(otherFlags, IntroFlag.Restored))
                            && nextLocalHostMarker && !invalidateActor && nextRound == 1 && nextShipNetId == shipNetId
                            && nextRoundTaskOptionsNetId == roundTaskOptionsNetId && nextClients.Count == introSize
                            && nextClient == clientId && nextHost == hostId && nextHost is int restoredHost
                            && nextClients.Contains(restoredHost) && nextClients.Contains(nextClient.Value)
                            && previousOwned is { Info.Dead: false, Info.Disconnected: false }
                            && FindSubjectBinding(nextComponents, nextInfos, restoredHost) is { Info.Dead: false, Info.Disconnected: false };
                        if (message is LocalResetReceiptEvent reset)
                        {
                            if (!restoredLocal || reset.Target != nextClient || previousOwned?.PlayerNetId != reset.ControlNetId)
                                throw new PeerProtocolException("Targeted EHR reset must name the assigned-self Control.");
                            break; // Never apply effects or infer a cooldown from an animation.
                        }
                        var tasks = (TaskAssignmentEvent)message;
                        // Local Info is spawned with owner -2, unlike the offline -4 profile.
                        if (nextPhase is not (PeerPhase.StartNotified or PeerPhase.ReadyBuffered)
                            || !nextComponents.TryGetValue(tasks.InfoNetId, out var taskComponent)
                            || taskComponent.SpawnType != 11
                            || (infoBindingProfile == OfflineInfoBindingProfile.StrictImpostorServerManaged
                                && taskComponent.Owner != (restoredLocal ? -2 : -4))
                            || !nextInfos.TryGetValue(tasks.InfoNetId, out var taskInfo)
                            || !nextClients.Contains(taskInfo.ClientId))
                            throw new PeerProtocolException("Task assignment requires a started admitted PlayerInfo source.");
                        var taskBinding = FindSubjectBinding(nextComponents, nextInfos, taskInfo.ClientId);
                        if (taskBinding is null || taskBinding.InfoNetId != tasks.InfoNetId)
                            throw new PeerProtocolException("Task assignment lacks a complete matching actor binding.");
                        // The opt-in paired observer uses only this client's own post-restore
                        // assignment. Other Local probes still discard all task contents.
                        if (restoredLocal && (!pairIntro || taskCatalogue != OfflineTaskCatalogueProfile.ImpostorPc19Skeld))
                            break;
                        // Fully consume, then discard every foreign value. Dead/disconnected own
                        // assignments cannot survive a later revival and never grant ghost task support.
                        if (taskInfo.ClientId != nextClient || taskInfo.Dead || taskInfo.Disconnected) break;
                        if (taskCatalogue == OfflineTaskCatalogueProfile.ImpostorPc19Skeld
                            && (!nextRoundTaskOptionsNetId.HasValue
                                || !nextLobby.TryGetValue(nextRoundTaskOptionsNetId.Value, out var taskOptions)
                                || taskOptions.Options?.Map != 0))
                            throw new PeerProtocolException("Offline Skeld catalogue requires same-round pre-start Normal MapId zero evidence.");
                        if (nextTaskAssignmentSequence == long.MaxValue)
                            throw new PeerProtocolException("Task assignment sequence exhausted; fresh epoch required.");
                        nextTaskAssignmentSequence++;
                        var taskEntries = tasks.MapTaskIndices.Select((mapIndex, index) =>
                            new OfflineOwnTaskAssignmentEntry((uint)index, mapIndex,
                                taskCatalogue == OfflineTaskCatalogueProfile.ImpostorPc19Skeld
                                    ? OfflineTaskCatalogue.ReadSkeld(mapIndex) : null));
                        nextInfos[tasks.InfoNetId] = taskInfo with
                        {
                            OwnTaskAssignment = new OfflineOwnTaskAssignmentObservation(taskEntries,
                                deliverySequence, nextTaskAssignmentSequence, taskCatalogue),
                            // A repeated assignment resets instances even when the bytes match.
                            // Do not attach previous progress to new instances. Await fresh Info data.
                            OwnTasks = null
                        };
                        break;
                    case EhrSettingsReceiptEvent chunk when localStartSettings && observationMode == OfflineObservationMode.BaseOnly:
                        // OnGameStartedPatch broadcasts settings again after the roster lists.
                        // Directed chunks are confined to the lobby countdown.
                        // A chunk confirms neither the complete settings nor readiness to play.
                        if (localProbeGame != chunk.GameCode || !nextLocalHostMarker || !lobbyCount
                            || (!localStartBroadcast && (nextPhase != PeerPhase.SceneBuffered || nextRound != 0))
                            || nextHost != hostId || nextClient != clientId || nextHost == nextClient
                            || nextHost is not int sender || !nextClients.Contains(sender) || !nextClients.Contains(nextClient.Value)
                            || FindSubjectBinding(nextComponents, nextInfos, sender) is not { } settingsHost
                            || settingsHost.PlayerNetId != chunk.ControlNetId || settingsHost.Info.Disconnected || settingsHost.Info.Dead
                            || previousOwned is null || previousOwned.Info.Disconnected || previousOwned.Info.Dead)
                            throw new PeerProtocolException("Unaccepted lobby RPC CustomSettings.");
                        sawCustomSettings = true;
                        break;
                    case EhrSettingsReceiptEvent settings:
                        RequireEhrHostReceipt(nextPhase, nextHost, nextClient, nextClients, nextComponents, settings.ControlNetId);
                        // Each source chunk can change own gameplay assumptions. This is only a
                        // revocation fence: no option values are retained, applied, or authorized.
                        ClearOwnObservationData(nextComponents, nextInfos, nextClient.Value);
                        nextPrimaryAssignment = null;
                        if (previousSubject is not null) nextSubjectGeneration = AdvanceSubjectGeneration(nextSubjectGeneration);
                        break;
                    case EhrDeathReasonReceiptEvent deathReason:
                        RequireEhrHostReceipt(nextPhase, nextHost, nextClient, nextClients, nextComponents, deathReason.ControlNetId);
                        var affectedSubject = FindSubjectBinding(nextComponents, nextInfos, nextClient);
                        // Consume all foreign fields without retaining death state or role knowledge.
                        if (affectedSubject is null || affectedSubject.Info.PlayerId != deathReason.PlayerId) break;
                        ClearOwnObservationData(nextComponents, nextInfos, nextClient.Value);
                        nextPrimaryAssignment = null;
                        nextSubjectGeneration = AdvanceSubjectGeneration(nextSubjectGeneration);
                        // Neither reason nor isDead alters PlayerInfo; await its ordinary lifecycle data.
                        break;
                    case GeneralOptionsObservationEvent options:
                        var optionsBinding = previousOwned ?? previousSubject;
                        if (observationMode != OfflineObservationMode.Ehr803OwnPrimaryRole
                            || nextPhase is not (PeerPhase.StartNotified or PeerPhase.ReadyBuffered)
                            || !nextHost.HasValue || nextHost != hostId || nextClient == nextHost
                            || !nextClients.Contains(nextHost.Value) || optionsBinding is null)
                            throw new PeerProtocolException("General options require a started nonhost own binding.");
                        if (!nextComponents.TryGetValue(options.SourceNetId, out var optionsSource)
                            || optionsSource.SpawnType != 4 || optionsSource.Index != 0 || optionsSource.Owner != nextHost)
                            throw new PeerProtocolException("General-options source is not current host Control.");
                        if (options.TargetPlayerId != optionsBinding.Info.PlayerId) break;
                        var control = nextComponents[optionsBinding.PlayerNetId];
                        var replacement = new OfflineOwnGeneralOptionsObservation(options.RoleId, options.Dead,
                            options.DeathReason, options.KillCooldown, options.RawSpeed, deliverySequence);
                        var unchanged = control.GeneralOptions is { } oldOptions
                            && oldOptions with { DeliveryOrdinal = deliverySequence } == replacement;
                        // Every own delivery revokes proposals, but an identical replay never refreshes
                        // or replaces the original motion sample. Changed options conservatively clear it.
                        if (!unchanged)
                        {
                            nextComponents[optionsBinding.PlayerNetId] = control with { GeneralOptions = replacement };
                            var transform = nextComponents[optionsBinding.TransformNetId];
                            nextComponents[optionsBinding.TransformNetId] = transform with { OwnMotion = null };
                        }
                        ClearOwnTraversal(nextComponents, nextClient.Value);
                        if (previousSubject is not null) nextSubjectGeneration = AdvanceSubjectGeneration(nextSubjectGeneration);
                        else nextOwnershipGeneration = AdvanceOwnershipGeneration(nextOwnershipGeneration);
                        nextPrimaryAssignment = null;
                        clearOutput = true;
                        break;
                    case LobbyNamesReceiptEvent names:
                        // EHR 8.0.3 OnGameStartedPatch also broadcasts 116 and 117 at round start.
                        if (!localStartBroadcast)
                            RequireLobbyPhase(nextPhase, names.ClientKeys ? "Late client names." : "Late player names.");
                        var nameHost = FindSubjectBinding(nextComponents, nextInfos, nextHost);
                        var nameSelf = FindSubjectBinding(nextComponents, nextInfos, nextClient);
                        if (!nextLocalHostMarker || !lobbyCount || nextClient == nextHost
                            || nameHost is null || nameSelf is null || nameHost.PlayerNetId != names.ControlNetId
                            || !nextClients.Contains(nameHost.Info.ClientId) || !nextClients.Contains(nameSelf.Info.ClientId)
                            || nameHost.Info.Disconnected || nameSelf.Info.Disconnected
                            || names.Keys.Any(key => names.ClientKeys ? !nextClients.Contains(key)
                                : key != nameHost.Info.PlayerId && key != nameSelf.Info.PlayerId &&
                                    !((group || assisted) && nextClients.Any(id => FindSubjectBinding(nextComponents, nextInfos, id)
                                        is { Info.Disconnected: false } member && member.Info.PlayerId == key))))
                            throw new PeerProtocolException(names.ClientKeys
                                ? "Unaccepted lobby RPC ClientNames." : "Unaccepted lobby RPC PlayerNames.");
                        // A lobby list cannot confirm our SetName or alter a binding.
                        break;
                    case LobbySettingsReceiptEvent settings:
                        RequireLobbyPhase(nextPhase, "Late legacy settings.");
                        if (!nextLocalHostMarker || !lobbyCount || nextClient == nextHost
                            || !nextHost.HasValue || !nextClients.Contains(nextHost.Value))
                            throw new PeerProtocolException(group ? "Group settings roster." : "Unaccepted lobby RPC Settings.");
                        if (!nextComponents.TryGetValue(settings.ControlNetId, out var settingsSource))
                        {
                            // A later Local join can receive legacy settings before the host Control.
                            // Retain only the previously agreed source, never its payload or authority.
                            if (group && localPriorGuests > 0 && !observePairStart && reliableGroupDelivery
                                && nextPhase == PeerPhase.SceneBuffered && nextRound == 0 && !groupIdentityConfirmed
                                && pendingSettings == null && receivedAtMilliseconds is long timestamp
                                && settingsHostHint == (nextHost.Value, settings.ControlNetId)
                                && !nextComponents.Values.Any(c => c.SpawnType == 4 && c.Owner == nextHost))
                            {
                                pendingSettings = (nextHost.Value, settings.ControlNetId, deliverySequence, timestamp);
                                break;
                            }
                            throw new PeerProtocolException(!group ? "Unaccepted lobby RPC Settings." :
                                nextComponents.Count == 0 ? "Group settings before objects." : "Group settings source absent.");
                        }
                        if (settingsSource.SpawnType != 4 || settingsSource.Index != 0 || settingsSource.Owner != nextHost)
                            throw new PeerProtocolException(group ? "Group settings source mismatch." : "Unaccepted lobby RPC Settings.");
                        // A validated legacy body is neither an options update nor permission to act.
                        sawSettings = true;
                        break;
                    case LobbyCounterReceiptEvent counter:
                        // A broadcast may precede the first spawn. Discard it without
                        // attributing an unknown source or advancing the session.
                        if (!localStartBroadcast)
                            RequireLobbyPhase(nextPhase, "Late start counter.");
                        else if (FindSubjectBinding(nextComponents, nextInfos, nextHost) is not { Info.Disconnected: false } counterHost
                            || counterHost.PlayerNetId != counter.ControlNetId)
                            throw new PeerProtocolException("Unaccepted lobby RPC StartCounter.");
                        if (nextClient == nextHost || !nextHost.HasValue || !nextClients.Contains(nextHost.Value)
                            || (nextComponents.TryGetValue(counter.ControlNetId, out var counterControl)
                                ? counterControl.SpawnType != 4 || counterControl.Index != 0 || counterControl.Owner != nextHost
                                : nextComponents.Count != 0))
                            throw new PeerProtocolException("Unaccepted lobby RPC StartCounter.");
                        sawCounter = true;
                        break;
                    case ParticipantPresentationReceiptEvent presentation:
                        if (infoBindingProfile != OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation
                            || nextPhase is not (PeerPhase.Joined or PeerPhase.SceneBuffered or PeerPhase.StartNotified)
                            || !nextComponents.TryGetValue(presentation.ControlNetId, out var presentationControl)
                            || presentationControl.SpawnType != 4 || presentationControl.Index != 0
                            || !nextClients.Contains(presentationControl.Owner))
                            throw new PeerProtocolException("Presentation receipt requires an active registered participant Control.");
                        // Exact bounded payload was consumed before this structural-only event.
                        // No foreign scanner/task/vote state or own completion/permission is inferred.
                        break;
                    case ChatReceiptEvent chat:
                        bool localChat = localProbeGame.HasValue && nextLocalHostMarker && lobbyCount
                            && nextClient != nextHost && nextPhase is (PeerPhase.Joined or PeerPhase.SceneBuffered);
                        if ((!localChat && infoBindingProfile != OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation)
                            || nextPhase is not (PeerPhase.Joined or PeerPhase.SceneBuffered or PeerPhase.StartNotified)
                            || !nextComponents.TryGetValue(chat.ControlNetId, out var chatControl)
                            || chatControl.SpawnType != 4 || chatControl.Index != 0
                            || !nextClients.Contains(chatControl.Owner))
                            throw new PeerProtocolException("Chat receipt requires an active registered participant Control.");
                        // Generic relay routing already rejects targets other than this client.
                        // Consume/discard both own and foreign chat. No text, sender projection,
                        // command, log, model input, timestamp, or output invalidation is created.
                        break;
                    case MeetingStartReceiptEvent meetingStart:
                        RequireParticipantMeetingPhase(nextPhase, nextHost, nextClient, nextClients);
                        if (!nextComponents.TryGetValue(meetingStart.ControlNetId, out var meetingControl)
                            || meetingControl.SpawnType != 4 || meetingControl.Index != 0
                            || !nextClients.Contains(meetingControl.Owner))
                            throw new PeerProtocolException("StartMeeting requires a registered participant Control.");
                        // Host sender validation upstream is NOT evidence of host object ownership.
                        // No reporter/target/owner details enter the public lifecycle observation.
                        nextLastMeetingNetId = nextComponents.Where(pair => pair.Value.SpawnType == 1)
                            .Select(pair => (uint?)pair.Key).SingleOrDefault();
                        nextMeeting = new OfflineMeetingObservation(OfflineMeetingReceiptKind.StartReceived,
                            nextLastMeetingNetId, deliverySequence, receivedAtMilliseconds);
                        ClearOwnMovementReceipts(nextComponents, nextClient.Value);
                        break;
                    case MeetingHudReceiptEvent meetingReceipt:
                        RequireParticipantMeetingPhase(nextPhase, nextHost, nextClient, nextClients);
                        if (nextLastMeetingNetId != meetingReceipt.MeetingNetId
                            || (nextComponents.TryGetValue(meetingReceipt.MeetingNetId, out var meetingObject)
                                && meetingObject.SpawnType != 1))
                            throw new PeerProtocolException("Meeting lifecycle receipt names an unknown or obsolete HUD.");
                        nextMeeting = new OfflineMeetingObservation(meetingReceipt.Kind, meetingReceipt.MeetingNetId,
                            deliverySequence, receivedAtMilliseconds);
                        ClearOwnMovementReceipts(nextComponents, nextClient.Value);
                        break;
                    case MeetingPrivateUpdateEvent privateMeetingUpdate:
                        RequireParticipantMeetingPhase(nextPhase, nextHost, nextClient, nextClients);
                        if (!nextComponents.TryGetValue(privateMeetingUpdate.MeetingNetId, out var privateMeetingObject)
                            || privateMeetingObject.SpawnType != 1)
                            throw new PeerProtocolException("Meeting private update requires a current registered HUD.");
                        // No public revision or event: do not leak private voting activity/timing.
                        break;
                    case ParticipantPetReceiptEvent pet:
                        if (infoBindingProfile != OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation
                            || nextPhase is not (PeerPhase.Joined or PeerPhase.SceneBuffered or PeerPhase.StartNotified)
                            || !nextComponents.TryGetValue(pet.SourceNetId, out var petSource)
                            || petSource.SpawnType != 4
                            || !(petSource.Index == 1 || (pet.AllowEhrControl && petSource.Index == 0))
                            || !nextClients.Contains(petSource.Owner))
                            throw new PeerProtocolException("Pet receipt requires an active registered participant component.");
                        if (petSource.Owner != nextClient) break;
                        ClearOwnMovementReceipts(nextComponents, nextClient.Value);
                        // No remote position, animation, pet ability, cooldown, completion or
                        // post-cancellation mobility is inferred from this receive-only event.
                        break;
                    case ParticipantRoleEffectReceiptEvent effect:
                        RequireParticipantMeetingPhase(nextPhase, nextHost, nextClient, nextClients);
                        if (!nextComponents.TryGetValue(effect.ControlNetId, out var effectSource)
                            || effectSource.SpawnType != 4 || effectSource.Index != 0
                            || !nextClients.Contains(effectSource.Owner))
                            throw new PeerProtocolException("Role-effect receipt requires a registered participant Control.");
                        if (effect.Target.HasValue && effect.TargetControlNetId.HasValue
                            && effectSource.Owner != nextClient)
                            throw new PeerProtocolException("Targeted EHR reset must name the assigned-self Control.");
                        Component? effectTargetControl = null;
                        if (effect.TargetControlNetId is uint effectTargetId
                            && (!nextComponents.TryGetValue(effectTargetId, out effectTargetControl)
                                || effectTargetControl.SpawnType != 4 || effectTargetControl.Index != 0
                                || !nextClients.Contains(effectTargetControl.Owner)))
                            throw new PeerProtocolException("Role-effect target requires a registered participant Control.");
                        if (effectSource.Owner != nextClient
                            && !(effect.AffectsTarget && effectTargetControl?.Owner == nextClient)) break;
                        ClearOwnObservationData(nextComponents, nextInfos, nextClient.Value);
                        nextPrimaryAssignment = null;
                        if (previousSubject is not null) nextSubjectGeneration = AdvanceSubjectGeneration(nextSubjectGeneration);
                        // Callback receipt is not a persisted shield, disguise, visibility, role,
                        // cooldown or ability acknowledgement. Foreign values are never projected.
                        break;
                    case ExileReceiptEvent exile:
                        RequireParticipantMeetingPhase(nextPhase, nextHost, nextClient, nextClients);
                        if (!nextComponents.TryGetValue(exile.ControlNetId, out var exileControl)
                            || exileControl.SpawnType != 4 || exileControl.Index != 0
                            || !nextClients.Contains(exileControl.Owner))
                            throw new PeerProtocolException("Exile receipt requires a started registered participant Control.");
                        if (exileControl.Owner != nextClient) break;
                        ClearOwnObservationData(nextComponents, nextInfos, nextClient.Value);
                        nextPrimaryAssignment = null;
                        if (previousSubject is not null) nextSubjectGeneration = AdvanceSubjectGeneration(nextSubjectGeneration);
                        // EHR also uses targeted temporary/presentation exile. Do not fabricate
                        // native death, revive, role or movement state from this callback receipt.
                        break;
                    case ParticipantTransitReceiptEvent transit:
                        RequireParticipantMeetingPhase(nextPhase, nextHost, nextClient, nextClients);
                        if (!nextComponents.TryGetValue(transit.ControlNetId, out var transitControl)
                            || transitControl.SpawnType != 4 || transitControl.Index != 0
                            || !nextClients.Contains(transitControl.Owner))
                            throw new PeerProtocolException("Transit receipt requires a started registered participant Control.");
                        // Foreign transit is legitimate room traffic, not actor-visible state.
                        if (transitControl.Owner != nextClient) break;
                        // Receipt is not proof of native transit start/end or occupancy. Revoke
                        // prior own motion, without deriving permission from the remote callback.
                        ClearOwnMovementReceipts(nextComponents, nextClient.Value);
                        break;
                    case TraversalObservationEvent traversal:
                        if (infoBindingProfile != OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation
                            || nextPhase != PeerPhase.StartNotified
                            || !nextComponents.TryGetValue(traversal.PhysicsNetId, out var physicsSource)
                            || physicsSource.SpawnType != 4 || physicsSource.Index != 1
                            || !nextClients.Contains(physicsSource.Owner))
                            throw new PeerProtocolException("Traversal requires a started registered participant Physics component.");
                        var traversalGroup = nextComponents.Where(pair => pair.Value.Group == physicsSource.Group).ToArray();
                        if (traversalGroup.Length != 3 || traversalGroup.Any(pair => pair.Value.SpawnType != 4
                                || pair.Value.Owner != physicsSource.Owner || pair.Value.PlayerId != physicsSource.PlayerId)
                            || !traversalGroup.Select(pair => pair.Value.Index).OrderBy(index => index).SequenceEqual(new[] { 0, 1, 2 }))
                            throw new PeerProtocolException("Traversal lacks a complete participant component group.");
                        // Valid foreign broadcasts are normal room traffic. Consume their checked
                        // bodies without retaining IDs, event history, occupancy, or policy data.
                        if (physicsSource.Owner != nextClient) break;
                        var traversalSubject = FindSubjectBinding(nextComponents, nextInfos, nextClient);
                        if (traversalSubject is null || traversalSubject.Info.Dead || traversalSubject.Info.Disconnected
                            || nextComponents[traversalSubject.PlayerNetId].Group != physicsSource.Group
                            || physicsSource.PlayerId != traversalSubject.Info.PlayerId)
                            throw new PeerProtocolException("Own traversal lacks an alive assigned-self subject binding.");
                        var oldTraversal = physicsSource.Traversal ?? OfflineOwnTraversalObservation.Unknown;
                        var nextTraversal = traversal switch
                        {
                            VentObservationEvent vent => new OfflineOwnTraversalObservation(
                                new OfflineOwnVentObservation(vent.Call switch
                                {
                                    19 => OfflineOwnVentEventKind.EnterReceived,
                                    20 => OfflineOwnVentEventKind.ExitReceived,
                                    34 => OfflineOwnVentEventKind.BootReceived,
                                    _ => throw new PeerProtocolException("Unsupported vent RPC.")
                                }, vent.VentId, deliverySequence, receivedAtMilliseconds), oldTraversal.Ladder),
                            LadderObservationEvent ladder => new OfflineOwnTraversalObservation(oldTraversal.Vent,
                                new OfflineOwnLadderObservation(ladder.LadderId, ladder.SequenceId, deliverySequence, receivedAtMilliseconds)),
                            _ => throw new PeerProtocolException("Unsupported traversal RPC.")
                        };
                        nextComponents[traversal.PhysicsNetId] = physicsSource with { Traversal = nextTraversal };
                        // Even a repeated receipt invalidates earlier proposals. It never proves
                        // current animation/occupancy, nor grants ordinary mobility after exit.
                        // Traversal revision/reference revokes movement without changing identity
                        // or invalidating an unrelated structural Ready attempt.
                        break;
                    case SnapToObservationEvent snap:
                        if (nextPhase is not (PeerPhase.StartNotified or PeerPhase.ReadyBuffered)
                            || !nextComponents.TryGetValue(snap.TransformNetId, out var snapComponent)
                            || snapComponent.SpawnType != 4 || snapComponent.Index != 2)
                            throw new PeerProtocolException("SnapTo requires a started registered transform.");
                        var snapSequence = snapComponent.Sequence!.Value;
                        if (PeerCodec.IsNewerSequence(snap.Sequence, snapSequence)) snapSequence = snap.Sequence;
                        var snapMotion = snapComponent.OwnMotion;
                        var snapReceived = snapComponent.OwnReceiveSequence;
                        if (snapComponent.Owner == nextClient && snapReceived.HasValue
                            && PeerCodec.IsNewerSequence(snap.Sequence, snapReceived.Value))
                        {
                            snapReceived = snap.Sequence;
                            snapMotion = new OfflineOwnMotionObservation(snap.Sequence, snap.QuantizedX, snap.QuantizedY, deliverySequence)
                                { ReceivedAtMilliseconds = receivedAtMilliseconds, Kind = OfflineMotionObservationKind.SnapTo };
                        }
                        nextComponents[snap.TransformNetId] = snapComponent with
                        {
                            Sequence = snapSequence, OwnReceiveSequence = snapReceived, OwnMotion = snapMotion,
                            LocalCursorRevision = nextLocalHostMarker && snapReceived != snapComponent.OwnReceiveSequence
                                ? deliverySequence : snapComponent.LocalCursorRevision,
                            LocalCursorSnap = nextLocalHostMarker && snapReceived != snapComponent.OwnReceiveSequence
                                || snapComponent.LocalCursorSnap
                        };
                        break;
                    case MurderReceiptEvent murder:
                        bool ownReset = assisted && murder.Target.HasValue && nextLocalHostMarker &&
                            nextParticipantReadyAttempted && nextShipNetId.HasValue && nextShipNetId == shipNetId &&
                            nextClient == clientId && murder.Target == nextClient && nextHost == privateRoom?.Host &&
                            nextClients.SetEquals(clients) && murder.ControlNetId == murder.AffectedControlNetId &&
                            previousSubject is { Info.Dead: false, Info.Disconnected: false } &&
                            murder.ControlNetId == previousSubject.PlayerNetId;
                        if ((murder.Target.HasValue ? !reliableGroupDelivery || !ownReset && (!pairIntro || !afterLocalReady)
                                : infoBindingProfile != OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation)
                            || nextPhase != PeerPhase.StartNotified
                            || !nextHost.HasValue || nextHost != hostId || !nextClients.Contains(nextHost.Value)
                            || !nextComponents.TryGetValue(murder.ControlNetId, out var murderSource)
                            || murderSource.SpawnType != 4 || murderSource.Index != 0
                            || !nextClients.Contains(murderSource.Owner)
                            || !nextComponents.TryGetValue(murder.AffectedControlNetId, out var murderTarget)
                            || murderTarget.SpawnType != 4 || murderTarget.Index != 0
                            || !nextClients.Contains(murderTarget.Owner))
                            throw new PeerProtocolException("Murder receipt requires registered participant source and target Controls.");
                        var sourceSubject = FindSubjectBinding(nextComponents, nextInfos, murderSource.Owner);
                        var targetSubject = FindSubjectBinding(nextComponents, nextInfos, murderTarget.Owner);
                        if (sourceSubject is null || sourceSubject.PlayerNetId != murder.ControlNetId
                            || targetSubject is null || targetSubject.PlayerNetId != murder.AffectedControlNetId)
                            throw new PeerProtocolException("Murder receipt lacks complete matching source/target bindings.");
                        if (murder.Target.HasValue)
                        {
                            // The decoder already checked the exact FailedProtected body.
                            // This grants no cooldown, position or role information.
                            if (ownReset && murderSource.Owner == nextClient) break;
                            // Paired Local observation only. No cooldown, task, position or
                            // action evidence follows from this protected self receipt.
                            if (!LocalIntroRestored || invalidateActor || !nextLocalHostMarker
                                || nextRoundTaskOptionsNetId != roundTaskOptionsNetId
                                || !AllOtherGuests(localOtherFlags, IntroFlag.Restored) || selfFlag != IntroFlag.Restored
                                || !AllOtherGuests(otherFlags, IntroFlag.Restored) || hostFlag != IntroFlag.Restored
                                || nextRound != 1 || nextShipNetId != shipNetId || nextClient != clientId
                                || !nextClients.SetEquals(clients) || murder.Target != nextClient
                                || murderSource.Owner != nextClient || murder.ControlNetId != murder.AffectedControlNetId
                                || sourceSubject.Info.Dead || sourceSubject.Info.Disconnected)
                                throw new PeerProtocolException("Murder receipt lacks complete matching source/target bindings.");
                            break;
                        }
                        if (murderSource.Owner != nextClient && murderTarget.Owner != nextClient) break;
                        // Affected own source/target intents are stale even for a failed/protected
                        // result. Actual death is never synthesized; wait for own Info/lifecycle.
                        ClearOwnObservationData(nextComponents, nextInfos, nextClient.Value);
                        nextPrimaryAssignment = null;
                        nextSubjectGeneration = AdvanceSubjectGeneration(nextSubjectGeneration);
                        break;
                    case TaskCompletionReceiptEvent completion:
                        if (infoBindingProfile != OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation
                            || nextPhase != PeerPhase.StartNotified
                            || !nextComponents.TryGetValue(completion.ControlNetId, out var taskControl)
                            || taskControl.SpawnType != 4 || taskControl.Index != 0
                            || !nextClients.Contains(taskControl.Owner))
                            throw new PeerProtocolException("Task completion receipt requires a started registered participant Control.");
                        var completionSubject = FindSubjectBinding(nextComponents, nextInfos, taskControl.Owner);
                        if (completionSubject is null || completionSubject.PlayerNetId != completion.ControlNetId)
                            throw new PeerProtocolException("Task completion receipt lacks matching participant Info and component group.");
                        if (taskControl.Owner != nextClient) break;
                        // Never set Complete=true from an RPC request. Clear previously cached
                        // progress and await a fresh own PlayerInfo data update instead.
                        nextInfos[completionSubject.InfoNetId] = completionSubject.Info with { OwnTasks = null, InitialTasksRevoked = true };
                        nextSubjectGeneration = AdvanceSubjectGeneration(nextSubjectGeneration);
                        break;
                    case LocalAssignmentReceiptEvent localAssignment:
                        // The host broadcasts on its own Control. A relay alone does not authenticate the sender.
                        if (!afterLocalReady || !nextLocalHostMarker || nextPhase != PeerPhase.StartNotified
                            || nextRound != 1 || nextShipNetId != shipNetId || nextRoundTaskOptionsNetId != roundTaskOptionsNetId
                            || nextClients.Count != introSize || invalidateActor || nextClient != clientId || nextHost != hostId
                            || nextHost is not int publisher || nextClient is not int recipient || publisher == recipient
                            || !nextClients.Contains(publisher) || !nextClients.Contains(recipient)
                            || previousOwned is not { Info.Dead: false, Info.Disconnected: false }
                            || FindSubjectBinding(nextComponents, nextInfos, publisher) is not { Info.Disconnected: false } authority)
                            throw new PeerProtocolException("Unbound Local assignment.");
                        if (authority.PlayerNetId != localAssignment.ControlNetId)
                            throw new PeerProtocolException("Local assignment source mismatch.");
                        if (authority.Info.PlayerId == previousOwned.Info.PlayerId
                            || (localAssignment.Subject != authority.Info.PlayerId && localAssignment.Subject != previousOwned.Info.PlayerId
                                && !(pairIntro && nextClients.Any(id => id != publisher && id != recipient
                                    && FindSubjectBinding(nextComponents, nextInfos, id) is { Info.Dead: false, Info.Disconnected: false } other
                                    && other.Info.PlayerId == localAssignment.Subject))))
                            throw new PeerProtocolException("Local assignment subject mismatch.");
                        break;
                    case VanillaRoleReceiptEvent vanillaRole:
                        // EHR sends per-recipient presentation roles on each affected Control.
                        // The Local probe validates the route and the binding, never stores a role.
                        // Trial 56 also received a broadcast. Require the reliable extended
                        // test, restored roster and the same Control checks as a targeted receipt.
                        bool restoredBroadcast = observeIntro && afterLocalReady && !vanillaRole.Target.HasValue
                            && selfFlag == IntroFlag.Restored && hostFlag == IntroFlag.Restored
                            && (!pairIntro || AllOtherGuests(otherFlags, IntroFlag.Restored));
                        bool localPresentation = (afterLocalReady || pendingSelfPresentation)
                            && (vanillaRole.Target == nextClient || restoredBroadcast)
                            && nextLocalHostMarker && nextRound == 1 && nextShipNetId == shipNetId
                            && nextRoundTaskOptionsNetId == roundTaskOptionsNetId && nextClient == clientId
                            && nextClients.Count == introSize && nextClients.Contains(nextClient.Value) && !invalidateActor
                            && previousOwned is { Info.Dead: false }
                            && FindSubjectBinding(nextComponents, nextInfos, nextHost) is { } presentationHost
                            && previousOwned.Info.Disconnected == pendingSelfPresentation
                            && presentationHost.Info.Disconnected == pendingSelfPresentation
                            && (!restoredBroadcast || !presentationHost.Info.Dead)
                            && (!pendingSelfPresentation || (selfFlag == IntroFlag.Pending && hostFlag == IntroFlag.Pending
                                && !presentationHost.Info.Dead && previousOwned.PlayerNetId == vanillaRole.ControlNetId));
                        if (!localPresentation && infoBindingProfile != OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation)
                        {
                            if (localProbeGame.HasValue && !vanillaRole.Target.HasValue)
                                throw new PeerProtocolException("Local presentation broadcast.");
                            if (pendingSelfPresentation && previousOwned is not null && previousOwned.PlayerNetId != vanillaRole.ControlNetId)
                                throw new PeerProtocolException("Pending presentation source mismatch.");
                            throw new PeerProtocolException("Presentation context mismatch.");
                        }
                        if (nextPhase != PeerPhase.StartNotified
                            || !nextHost.HasValue || nextHost != hostId || !nextClients.Contains(nextHost.Value)
                            || !nextComponents.TryGetValue(vanillaRole.ControlNetId, out var vanillaControl)
                            || vanillaControl.SpawnType != 4 || vanillaControl.Index != 0
                            || !nextClients.Contains(vanillaControl.Owner))
                            throw new PeerProtocolException("Vanilla role receipt requires a started registered participant Control.");
                        var vanillaSubject = FindSubjectBinding(nextComponents, nextInfos, vanillaControl.Owner);
                        if (vanillaSubject is null || vanillaSubject.PlayerNetId != vanillaRole.ControlNetId
                            || (localPresentation && vanillaSubject.Info.Disconnected != pendingSelfPresentation))
                            throw new PeerProtocolException("Vanilla role receipt lacks matching participant Info and component group.");
                        if (localPresentation) break;
                        // SetRole is sent by the host ON the affected player's Control object.
                        // The relay contains no authenticated sender identity. Object ownership
                        // is structural validation only, not proof that the publisher is the host.
                        if (vanillaControl.Owner != nextClient) break;
                        // All own deliveries, including repeated/override/ghost assignments,
                        // invalidate stale intents. Do not mutate Info role/dead flags or apply
                        // native effects from this receipt; await independent Info updates.
                        ClearOwnObservationData(nextComponents, nextInfos, nextClient.Value);
                        nextPrimaryAssignment = null;
                        nextSubjectGeneration = AdvanceSubjectGeneration(nextSubjectGeneration);
                        // Identity and structural bootstrap remain unchanged. Transport's subject
                        // fence revokes movement without cancelling a pending Ready lifecycle send.
                        break;
                    case RoleObservationEvent role:
                        var previousObservationBinding = previousOwned ?? previousSubject;
                        // The inspected nonhost receiver uses host-owned PlayerControl as its structural
                        // source. A relay has no authenticated original-sender field; this is not auth.
                        if (observationMode != OfflineObservationMode.Ehr803OwnPrimaryRole
                            || nextPhase is not (PeerPhase.StartNotified or PeerPhase.ReadyBuffered)
                            || !nextHost.HasValue || nextHost != hostId || nextClient == nextHost
                            || !nextClients.Contains(nextHost.Value) || previousObservationBinding is null)
                            throw new PeerProtocolException("Role observation requires a started nonhost own binding.");
                        if (!nextComponents.TryGetValue(role.SourceNetId, out var source)
                            || source.SpawnType != 4 || source.Index != 0 || source.Owner != nextHost)
                            throw new PeerProtocolException("Role source is not the current host Control component.");
                        // Consume validated foreign assignments without retaining their role values,
                        // revising own state or revoking unrelated own fixture output.
                        if (role.TargetPlayerId != previousObservationBinding.Info.PlayerId) break;
                        ClearOwnTaskAssignments(nextInfos, nextClient.Value);
                        var roleControl = nextComponents[previousObservationBinding.PlayerNetId];
                        nextComponents[previousObservationBinding.PlayerNetId] = roleControl with { GeneralOptions = null };
                        // Role observations revoke model/subject evidence, not structural lifecycle
                        // readiness. The host assigns roles after client Ready; no re-Ready is implied.
                        if (infoBindingProfile == OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation)
                        {
                            // Consume this explicit receive subset only to revoke subject data.
                            // Do not retain a primary role or mint an owned actor capability.
                            ClearOwnObservationData(nextComponents, nextInfos, nextClient.Value);
                            nextSubjectGeneration = AdvanceSubjectGeneration(nextSubjectGeneration);
                            nextPrimaryAssignment = null;
                            clearOutput = true;
                            break;
                        }
                        if (role is SetRoleObservationEvent { RoleId: < 500 } assignment)
                            nextPrimaryAssignment = new PrimaryAssignment(assignment.RoleId, deliverySequence);
                        // Each own delivery may trigger real side effects, including repeats/add-ons.
                        // Preserve primary across subrole sentinel 500, replacement and removal calls.
                        nextOwnershipGeneration = AdvanceOwnershipGeneration(nextOwnershipGeneration);
                        clearOutput = true;
                        break;
                    case SpawnEvent spawn:
                        if (spawn.SpawnType is 2 or 10 or 12)
                            RequireLobbyPhase(nextPhase, spawn.SpawnType switch
                            {
                                2 => "Late lobby behaviour spawn.",
                                10 => "Late manager spawn.",
                                _ => "Late VoteBan spawn."
                            });
                        if (spawn.SpawnType == 1)
                        {
                            RequireParticipantMeetingPhase(nextPhase, nextHost, nextClient, nextClients);
                            if (spawn.Target.HasValue) throw new PeerProtocolException("MeetingHud spawn requires broadcast route.");
                        }
                        bool localShip = spawn.SpawnType == 0 && observeLocalShip && localStartSettings && localProbeGame == spawn.GameCode
                            && nextLocalHostMarker && nextClients.Count == introSize && nextHost != nextClient
                            && nextHost is int shipHost && nextClients.Contains(shipHost) && nextClients.Contains(nextClient.Value)
                            && nextRound == 1 && previousOwned is not null && !previousOwned.Info.Dead && !previousOwned.Info.Disconnected
                            && FindSubjectBinding(nextComponents, nextInfos, shipHost) is { Info.Disconnected: false };
                        if (spawn.SpawnType == 0 && ((bootstrapProfile != ParticipantBootstrapProfile.Pc19SkeldStrict && !localShip)
                            || spawn.Target.HasValue || nextPhase != PeerPhase.StartNotified || nextShipNetId.HasValue
                            || !nextRoundTaskOptionsNetId.HasValue
                            || !nextLobby.TryGetValue(nextRoundTaskOptionsNetId.Value, out var shipOptions)
                            || shipOptions.Options?.Map != 0))
                            throw new PeerProtocolException("ShipStatus requires same-round started Normal Skeld evidence.");
                        ApplySpawn(spawn, nextComponents, nextInfos, nextClients, nextLobby, nextClient.Value,
                            deliverySequence, receivedAtMilliseconds, localProbeGame == spawn.GameCode ? nextHost : null,
                            nextLocalHostMarker, nextPhase, localShip, lobbyLimit);
                        if (spawn.SpawnType != 1 && spawn.Components.Any(part => part.NetId == nextLastMeetingNetId))
                        {
                            // A different object consumed the former HUD ID. Forget the tombstone
                            // permanently even if that replacement also despawns in this batch.
                            nextLastMeetingNetId = null;
                            nextMeeting = OfflineMeetingObservation.Unknown;
                        }
                        if (spawn.SpawnType == 0) { nextShipNetId = spawn.Components[0].NetId; invalidateBootstrap = true; }
                        if (spawn.SpawnType == 1)
                        {
                            nextLastMeetingNetId = spawn.Components[0].NetId;
                            nextMeeting = new OfflineMeetingObservation(OfflineMeetingReceiptKind.SpawnReceived,
                                nextLastMeetingNetId, deliverySequence, receivedAtMilliseconds);
                            ClearOwnMovementReceipts(nextComponents, nextClient.Value);
                        }
                        break;
                    case DataEvent data:
                        // After EHR restores all three actors the existing manager may
                        // refresh this guest's options. Parse independently so an empty
                        // update cannot borrow prior settings. Never publish role data
                        // or replace the lobby evidence used by the movement check.
                        if (pairIntro && afterLocalReady && reliableGroupDelivery && nextPhase == PeerPhase.StartNotified
                            && selfFlag == IntroFlag.Restored && AllOtherGuests(otherFlags, IntroFlag.Restored) && hostFlag == IntroFlag.Restored
                            && nextRound == 1 && nextShipNetId == shipNetId && nextHost == hostId && nextClient == clientId
                            && nextClients.SetEquals(clients) && data.NetId == roundTaskOptionsNetId
                            && nextRoundTaskOptionsNetId == roundTaskOptionsNetId
                            && nextComponents.TryGetValue(data.NetId, out var managerComponent)
                            && managerComponent is { SpawnType: 10, Owner: -2 }
                            && nextLobby.TryGetValue(data.NetId, out var managerState)
                            && managerState.Options is { Map: 0 } previousOptions)
                        {
                            var update = LobbyPayloads.Read(10, data.Data, false, new LobbyComponentState(),
                                nextClients, localRoster: true);
                            if (update.Options is not { Map: 0 } refreshed || refreshed.MaxPlayers != previousOptions.MaxPlayers
                                || refreshed.Speed != previousOptions.Speed)
                                throw new PeerProtocolException("Local manager movement settings changed.");
                            break;
                        }
                        if (nextLobby.ContainsKey(data.NetId)) RequireLobbyPhase(nextPhase,
                            nextComponents[data.NetId].SpawnType switch
                            {
                                10 => "Normal manager data after start.",
                                2 => "Lobby behaviour data after start.",
                                _ => "Other lobby data after start."
                            });
                        if (nextComponents.TryGetValue(data.NetId, out var meetingDataObject) && meetingDataObject.SpawnType == 1)
                            RequireParticipantMeetingPhase(nextPhase, nextHost, nextClient, nextClients);
                        var beforeInfo = observeIntro ? nextInfos.GetValueOrDefault(data.NetId) : null;
                        ApplyData(data, nextComponents, nextInfos, nextClients, nextLobby, nextClient.Value,
                            deliverySequence, receivedAtMilliseconds, nextLocalHostMarker && localProbeGame == data.GameCode
                                && lobbyCount && nextHost != nextClient);
                        if (beforeInfo is not null)
                        {
                            // The standard SameActor check still revokes output on each own transition.
                            var afterInfo = nextInfos[data.NetId];
                            if (beforeInfo.Dead != afterInfo.Dead)
                                throw new PeerProtocolException("Local intro state changed.");
                            // AssignRoles sends full Info when marking each player temporarily
                            // disconnected. A first own vanilla assignment may accompany that
                            // transition. This never supplies an EHR role or action lease.
                            if (beforeInfo.Role != afterInfo.Role
                                && !(pairIntro && localStartSettings && !data.Target.HasValue
                                    && afterInfo.ClientId == nextClient && selfFlag == IntroFlag.Initial
                                    && !beforeInfo.Dead && !beforeInfo.Disconnected && afterInfo.Disconnected
                                    && beforeInfo.Role == 0 && PeerCodec.DeclaredVanillaRole(afterInfo.Role)))
                                throw new PeerProtocolException(pairIntro
                                    ? "Local pair Info presentation changed." : "Local intro state changed.");
                            if (beforeInfo.Disconnected != afterInfo.Disconnected)
                            {
                                if (!localStartSettings || data.Target.HasValue || nextClients.Count != introSize
                                    || !nextClients.Contains(afterInfo.ClientId)
                                    || (afterInfo.ClientId != nextClient && afterInfo.ClientId != nextHost && !pairIntro))
                                    throw new PeerProtocolException("Invalid Local intro flag context.");
                                bool ownFlag = afterInfo.ClientId == nextClient;
                                int subjectId = afterInfo.ClientId;
                                var flag = ownFlag ? selfFlag : subjectId == nextHost ? hostFlag :
                                    otherFlags.GetValueOrDefault(subjectId);
                                var changed = (flag, afterInfo.Disconnected) switch
                                {
                                    (IntroFlag.Initial, true) => IntroFlag.Pending,
                                    (IntroFlag.Pending, false) => IntroFlag.Restored,
                                    _ => throw new PeerProtocolException("Invalid Local intro flag order.")
                                };
                                if (ownFlag) selfFlag = changed;
                                else if (subjectId == nextHost) hostFlag = changed;
                                else
                                {
                                    // Copy on first write so a rejected suffix cannot commit a partial roster.
                                    if (ReferenceEquals(otherFlags, localOtherFlags)) otherFlags = new(localOtherFlags);
                                    otherFlags[subjectId] = changed;
                                }
                                ownFlagChanged |= ownFlag;
                            }
                        }
                        break;
                    case DespawnEvent despawn:
                        if (observeIntro && nextComponents.TryGetValue(despawn.NetId, out var departing)
                            && (departing.SpawnType is 4 or 11 || despawn.NetId == nextShipNetId || despawn.NetId == nextRoundTaskOptionsNetId))
                            throw new PeerProtocolException("Local intro component removed.");
                        if (nextComponents.TryGetValue(despawn.NetId, out var despawnedMeeting) && despawnedMeeting.SpawnType == 1)
                        {
                            RequireParticipantMeetingPhase(nextPhase, nextHost, nextClient, nextClients);
                            if (despawn.Target.HasValue) throw new PeerProtocolException("MeetingHud despawn requires broadcast route.");
                            nextLastMeetingNetId = despawn.NetId;
                            nextMeeting = new OfflineMeetingObservation(OfflineMeetingReceiptKind.DespawnReceived,
                                despawn.NetId, deliverySequence, receivedAtMilliseconds);
                            ClearOwnMovementReceipts(nextComponents, nextClient.Value);
                        }
                        // Wire despawns are component-scoped. Unknown/repeated IDs are harmless.
                        // Revoke staged own content even if no complete subject was exposed yet.
                        if (infoBindingProfile == OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation
                            && nextComponents.TryGetValue(despawn.NetId, out var lost)
                            && ((lost.SpawnType == 4 && lost.Owner == nextClient)
                                || (nextInfos.TryGetValue(despawn.NetId, out var lostInfo) && lostInfo.ClientId == nextClient)))
                        {
                            ClearOwnObservationData(nextComponents, nextInfos, nextClient.Value);
                            invalidateSubject = true;
                            invalidateBootstrap = bootstrapProfile != ParticipantBootstrapProfile.None;
                            clearOutput = true;
                        }
                        if (despawn.NetId == nextShipNetId)
                        {
                            nextShipNetId = null;
                            invalidateBootstrap = true;
                        }
                        nextComponents.Remove(despawn.NetId);
                        nextInfos.Remove(despawn.NetId);
                        nextLobby.Remove(despawn.NetId);
                        if (despawn.NetId == nextRoundTaskOptionsNetId)
                        {
                            nextRoundTaskOptionsNetId = null;
                            nextShipNetId = null;
                            invalidateBootstrap = bootstrapProfile != ParticipantBootstrapProfile.None;
                            if (taskCatalogue != OfflineTaskCatalogueProfile.None)
                                ClearOwnTaskAssignments(nextInfos, nextClient.Value);
                        }
                        break;
                    default:
                        throw new PeerProtocolException("Unsupported state transition.");
                }
                if (pendingSettings is { } deferred)
                {
                    if (nextPhase != PeerPhase.SceneBuffered || nextHost != deferred.Host ||
                        nextComponents.TryGetValue(deferred.Control, out var source) &&
                            (source.SpawnType != 4 || source.Index != 0 || source.Owner != deferred.Host) ||
                        nextComponents.Any(kv => kv.Value.SpawnType == 4 && kv.Value.Index == 0
                            && kv.Value.Owner == deferred.Host && kv.Key != deferred.Control))
                        throw new PeerProtocolException("Group settings source mismatch.");
                    if (nextComponents.ContainsKey(deferred.Control))
                    {
                        if (!reliableGroupDelivery) throw new PeerProtocolException("Group settings source mismatch.");
                        pendingSettings = null;
                        sawSettings = true;
                    }
                }
                ValidateBindings(nextComponents, nextInfos);
                // Already-buffered actor output must not survive despawn, identity loss or role/death
                // updates, even if a later event in the same accepted batch recreates the binding.
                if (previousOwned is not null && !SameActor(previousOwned, FindOwned(nextComponents, nextInfos, nextClient)))
                {
                    clearOutput = true;
                    invalidateActor = true;
                    nextPrimaryAssignment = null;
                    ClearOwnObservationData(nextComponents, nextInfos, previousOwned.Info.ClientId);
                }
                if (previousSubject is not null && !SameActor(previousSubject, FindSubjectBinding(nextComponents, nextInfos, nextClient)))
                {
                    clearOutput = true;
                    invalidateSubject = true;
                    if (!SameBootstrapBinding(previousSubject, FindSubjectBinding(nextComponents, nextInfos, nextClient)))
                        invalidateBootstrap = bootstrapProfile != ParticipantBootstrapProfile.None;
                    nextPrimaryAssignment = null;
                    ClearOwnObservationData(nextComponents, nextInfos, previousSubject.Info.ClientId);
                }
            }
            // A whole-batch monotonic fence remembers transient revocation even when a later
            // event restores identical IDs/flags. Never reset it on rebind, return or alive state.
            if (invalidateActor) nextOwnershipGeneration = AdvanceOwnershipGeneration(nextOwnershipGeneration);
            if (invalidateSubject) nextSubjectGeneration = AdvanceSubjectGeneration(nextSubjectGeneration);
            if (bootstrapProfile != ParticipantBootstrapProfile.None)
            {
                var subject = FindSubjectBinding(nextComponents, nextInfos, nextClient);
                var eligible = nextPhase == PeerPhase.StartNotified && nextShipNetId.HasValue
                    && nextRoundTaskOptionsNetId.HasValue && nextHost.HasValue && nextHost != nextClient
                    && nextClients.Contains(nextHost.Value) && subject is not null
                    && !subject.Info.Dead && !subject.Info.Disconnected;
                if (invalidateBootstrap || (!eligible && nextBootstrapEpoch is not null))
                {
                    nextBootstrapGeneration = AdvanceBootstrapGeneration(nextBootstrapGeneration);
                    nextBootstrapEpoch = null;
                }
                if (eligible && nextBootstrapEpoch is null)
                {
                    nextBootstrapGeneration = AdvanceBootstrapGeneration(nextBootstrapGeneration);
                    nextBootstrapEpoch = new BootstrapEpoch(new RoundEpoch(new SessionEpoch(generation), nextRound), nextBootstrapGeneration);
                }
                if (!eligible) nextBootstrapEpoch = null;
            }
            shipNetId = nextShipNetId;
            meetingObservation = nextPhase == PeerPhase.StartNotified ? nextMeeting : OfflineMeetingObservation.Unknown;
            lastMeetingNetId = nextPhase == PeerPhase.StartNotified ? nextLastMeetingNetId : null;
            bootstrapGeneration = nextBootstrapGeneration;
            bootstrapEpoch = nextBootstrapEpoch;
            participantReadyAttempted = nextParticipantReadyAttempted;
            if (!participantReadyAttempted) participantReadyLease = null;
            ownershipGeneration = nextOwnershipGeneration;
            subjectGeneration = nextSubjectGeneration;
            taskAssignmentSequence = nextTaskAssignmentSequence;
            roundTaskOptionsNetId = nextRoundTaskOptionsNetId;
            primaryAssignment = nextPrimaryAssignment;
            components = nextComponents;
            playerInfos = nextInfos;
            clients = nextClients;
            lobby = nextLobby;
            departed = nextDeparted;
            pendingKicks = nextKicks;
            returningClients = nextReturning;
            roundSequence = nextRound;
            lastEndReason = nextEndReason;
            lastEndShowAd = nextEndShowAd;
            removedClientId = nextRemoved;
            removalHostId = nextRemovalHost;
            removedByBan = nextRemovedByBan;
            removalHostCandidates = nextRemovalCandidates;
            clientId = nextClient;
            hostId = nextHost;
            localHostMarker = nextLocalHostMarker;
            pendingLocalSettings = pendingSettings;
            localSelfFlag = selfFlag;
            localHostFlag = hostFlag;
            localOtherFlags = otherFlags;
            if (ownFlagChanged && invalidateActor) localFlagRevocations++;
            phase = nextPhase;
            lastDeliverySequence = deliverySequence;
            if (phase == PeerPhase.Removed) buffer.Clear();
            else if (clearOutput) buffer.Clear();
            acceptedLobby = (sawCounter, sawSettings, nextLocalHostMarker
                && nextLobby.Values.Any(state => state.Options is not null), sawOwnLabel, ownColorMatch, sawCustomSettings);
            return true;
        }
        catch (PeerProtocolException error)
        {
            faulted = true;
            primaryAssignment = null;
            buffer.Clear(); // Do not retain commands after uncertain protocol state.
            rejection = error.Message;
            return false;
        }
    }

    /// <summary>Buffers the same source-confirmed JoinGame body; does not reconnect or restore admission.</summary>
    public void BufferReturnToLobby()
    {
        if (faulted || !clientId.HasValue || !gameCode.HasValue || phase != PeerPhase.Ended)
            throw new PeerProtocolException("Return requires a valid end notification in this session.");
        Enqueue(PeerCodec.JoinGame(gameCode.Value), DeliveryKind.Reliable);
        phase = PeerPhase.AwaitingReturn;
    }

    public void BufferSceneChange()
    {
        RequireActive();
        if (phase != PeerPhase.Joined) throw new PeerProtocolException("Scene change requires joined state.");
        Enqueue(PeerCodec.SceneChange(gameCode!.Value, clientId!.Value), DeliveryKind.Reliable);
        phase = PeerPhase.SceneBuffered;
    }

    public void BufferHostStart()
    {
        RequireActive();
        if (clientId != hostId || phase != PeerPhase.SceneBuffered)
            throw new PeerProtocolException("Only the assigned host may buffer a start request in the scene.");
        Enqueue(PeerCodec.StartGame(gameCode!.Value), DeliveryKind.Reliable);
        // A local request does not advance the incoming start-notification state.
    }

    public void BufferReady()
    {
        RequireActive();
        if (!CanBufferReadyFixture(Snapshot.Actor))
            throw new PeerProtocolException("Readiness requires a start notification and consistent own component/info binding.");
        Enqueue(PeerCodec.Ready(gameCode!.Value, clientId!.Value), DeliveryKind.Reliable);
        readyActor = Snapshot.Actor;
        phase = PeerPhase.ReadyBuffered;
    }

    /// <summary>Nonmutating admission for an explicitly retained offline actor token.</summary>
    public bool CanBufferReadyFixture(ActorEpoch expectedActor) =>
        !faulted && expectedActor == new ActorEpoch(new RoundEpoch(new SessionEpoch(generation), roundSequence), ownershipGeneration)
        && phase == PeerPhase.StartNotified && FindOwned(components, playerInfos, clientId) is not null;

    /// <summary>Structural fixture checks only. This is not lawful movement or policy admission.</summary>
    public bool CanBufferOwnedTransformFixture(ActorEpoch expectedActor, uint transformNetId, float x, float y)
    {
        if (faulted || expectedActor != new ActorEpoch(new RoundEpoch(new SessionEpoch(generation), roundSequence), ownershipGeneration)
            || phase != PeerPhase.ReadyBuffered || readyActor != expectedActor || !float.IsFinite(x) || !float.IsFinite(y)
            || x < -50f || x > 50f || y < -50f || y > 50f) return false;
        var owned = FindOwned(components, playerInfos, clientId);
        return owned is not null && owned.TransformNetId == transformNetId
            && !owned.Info.Dead && !owned.Info.Disconnected && owned.Info.Role <= 1;
    }

    /// <summary>
    /// Offline owner-bound packet exercise only. Never use this as gameplay action admission:
    /// role rules, legal speed, map collision, meetings, permissions and actual game phase are absent.
    /// </summary>
    public void BufferOwnedTransformFixture(RoundEpoch expectedRound, uint transformNetId, float x, float y)
    {
        RequireActive();
        if (expectedRound != new RoundEpoch(new SessionEpoch(generation), roundSequence))
            throw new PeerProtocolException("Stale offline round ownership.");
        if (!CanBufferOwnedTransformFixture(new ActorEpoch(expectedRound, ownershipGeneration), transformNetId, x, y))
            throw new PeerProtocolException("Transform requires the ready fixture's supported, alive owned actor and bounded coordinates.");
        var component = components[transformNetId];
        var sequence = unchecked((ushort)(component.Sequence!.Value + 1));
        Enqueue(PeerCodec.TransformData(gameCode!.Value, transformNetId, sequence, x, y), DeliveryKind.Unreliable);
        components[transformNetId] = component with { Sequence = sequence };
    }

    private static long AdvanceBootstrapGeneration(long value)
    {
        if (value == long.MaxValue) throw new PeerProtocolException("Bootstrap generation exhausted; fresh epoch required.");
        return value + 1;
    }

    private static long AdvanceOwnershipGeneration(long value)
    {
        if (value == long.MaxValue) throw new PeerProtocolException("Actor generation exhausted; fresh epoch required.");
        return value + 1;
    }

    private static long AdvanceSubjectGeneration(long value)
    {
        if (value == long.MaxValue) throw new PeerProtocolException("Subject observation generation exhausted; fresh epoch required.");
        return value + 1;
    }

    private void RequireActive()
    {
        if (faulted || !clientId.HasValue || !gameCode.HasValue ||
            phase is not (PeerPhase.Joined or PeerPhase.SceneBuffered or PeerPhase.StartNotified or PeerPhase.ReadyBuffered))
            throw new PeerProtocolException("Offline session is unavailable.");
    }

    private void Enqueue(byte[] payload, DeliveryKind delivery)
    {
        if (!buffer.TryEnqueue(new BufferedPeerMessage(new SessionEpoch(generation), delivery, payload)))
            throw new PeerProtocolException("Offline outbound buffer is full.");
    }

    private static void RequireLobbyPhase(PeerPhase value, string reason = "Unsupported lobby transition after start.")
    {
        if (value is not (PeerPhase.Joined or PeerPhase.SceneBuffered))
            throw new PeerProtocolException(reason);
    }

    private static void PurgeClient(int client, Dictionary<uint, Component> objects, Dictionary<uint, PlayerInfo> infos, Dictionary<uint, LobbyComponentState> lobby)
    {
        foreach (var id in objects.Where(pair => infos.TryGetValue(pair.Key, out var info)
                     ? info.ClientId == client : pair.Value.Owner == client).Select(pair => pair.Key).ToArray())
        {
            objects.Remove(id);
            infos.Remove(id);
        }
        // Source vote updates are patches. Membership removal invalidates any affected record;
        // retaining an old voter as a new member would invent a semantic association.
        foreach (var id in lobby.Keys.ToArray())
        {
            var value = lobby[id];
            if (value.Votes is not null)
                lobby[id] = value with { Votes = value.Votes.Where(vote => vote.Client != client && vote.First != client && vote.Second != client && vote.Third != client).ToArray() };
        }
    }

    private void ApplySpawn(SpawnEvent spawn, Dictionary<uint, Component> objects, Dictionary<uint, PlayerInfo> infos, HashSet<int> clients, Dictionary<uint, LobbyComponentState> lobby, int ownClientId, long deliveryOrdinal, long? receivedAtMilliseconds, int? probeHost, bool localRoster, PeerPhase lobbyPhase, bool localShip, int lobbyLimit)
    {
        // Only Info in the explicit subject profile has an uninterpreted owner scalar.
        // Control and global-object ownership validation is unchanged.
        if (!(spawn.SpawnType == 11 && infoBindingProfile == OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation)
            && spawn.Owner >= 0 && !clients.Contains(spawn.Owner)) throw new PeerProtocolException("Object owner is not an admitted client.");
        if (objects.Count + spawn.Components.Length > ProtocolProfile.MaxObjects) throw new PeerProtocolException("Object registry limit.");
        if (spawn.Components.Any(part => objects.ContainsKey(part.NetId) || part.Tag != 1))
            throw new PeerProtocolException("Duplicate network ID or unsupported component frame tag.");
        var group = spawn.Components[0].NetId;
        if (objects.Values.Any(part => part.Group == group))
            throw new PeerProtocolException("Spawn root reused while an earlier component group remains.");
        if (spawn.SpawnType == 4)
        {
            if (spawn.Owner < 0 || spawn.Components.Length != 3 || spawn.Flags != 1)
                throw new PeerProtocolException("Unsupported Player spawn structure or owner.");
            var control = new WireReader(spawn.Components[0].InitialData);
            _ = ReadBool(control);
            var playerId = control.Byte();
            if (playerId >= 254) throw new PeerProtocolException("Nonparticipant player ID.");
            control.End();
            if (spawn.Components[1].InitialData.Length != 0) throw new PeerProtocolException("Nonempty physics initialization is unsupported.");
            var transform = new WireReader(spawn.Components[2].InitialData);
            var sequence = transform.UInt16();
            var x = transform.UInt16();
            var y = transform.UInt16();
            transform.End();
            for (var index = 0; index < 3; index++)
                objects.Add(spawn.Components[index].NetId, new Component(4, spawn.Owner, group, index, playerId, index == 2 ? sequence : null)
                {
                    OwnMotion = index == 2 && spawn.Owner == ownClientId
                        ? new OfflineOwnMotionObservation(sequence, x, y, deliveryOrdinal) { ReceivedAtMilliseconds = receivedAtMilliseconds } : null,
                    OwnReceiveSequence = index == 2 && spawn.Owner == ownClientId ? sequence : null
                });
        }
        else if (spawn.SpawnType == 11)
        {
            if (spawn.Components.Length != 1 || spawn.Flags != 0)
                throw new PeerProtocolException("Unsupported PlayerInfo structure.");
            // The copied Local host sent -2 on the PlayerInfo envelope. Preserve it.
            // Never use this scalar to identify the subject or to claim Control.
            if (localRoster)
            {
                RequireLobbyPhase(lobbyPhase, "Local Info spawn after start.");
                if (probeHost is not int host || host == ownClientId || clients.Count < 2 || clients.Count > lobbyLimit
                    || !clients.Contains(host) || !clients.Contains(ownClientId) || spawn.Owner != -2)
                    throw new PeerProtocolException("Unsupported PlayerInfo owner profile.");
            }
            else if (infoBindingProfile == OfflineInfoBindingProfile.StrictImpostorServerManaged && spawn.Owner != -4)
            {
                if (probeHost.HasValue)
                {
                    if (spawn.Owner == probeHost.Value) throw new PeerProtocolException("Info envelope assigned to host.");
                    if (spawn.Owner == ownClientId) throw new PeerProtocolException("Info envelope assigned to self.");
                    if (spawn.Owner == -2) throw new PeerProtocolException("Info envelope uses minus two.");
                    if (spawn.Owner == -3) throw new PeerProtocolException("Info envelope uses minus three.");
                }
                throw new PeerProtocolException("Unsupported PlayerInfo owner profile.");
            }
            var info = ReadPlayerInfo(spawn.Components[0].InitialData, ownClientId, deliveryOrdinal, localRoster);
            if (!clients.Contains(info.ClientId)) throw new PeerProtocolException("PlayerInfo names an unadmitted client.");
            objects.Add(group, new Component(11, spawn.Owner, group, 0, info.PlayerId, null));
            infos.Add(group, info);
        }
        else if (spawn.SpawnType == 1)
        {
            if (infoBindingProfile != OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation
                || spawn.Components.Length != 1 || spawn.Owner != -2 || spawn.Flags != 0
                || objects.Values.Any(value => value.SpawnType == 1))
                throw new PeerProtocolException("Unsupported or repeated MeetingHud structure.");
            ParticipantMeetingPayloads.ConsumeData(spawn.Components[0].InitialData, initial: true);
            objects.Add(group, new Component(1, spawn.Owner, group, 0, null, null));
        }
        else if (spawn.SpawnType == 0)
        {
            if ((!localShip && bootstrapProfile != ParticipantBootstrapProfile.Pc19SkeldStrict) || spawn.Components.Length != 1
                || spawn.Owner != -2 || spawn.Flags != 0 || objects.Values.Any(value => value.SpawnType == 0))
                throw new PeerProtocolException("Unsupported or repeated Skeld ShipStatus structure.");
            ParticipantBootstrapPayloads.Validate(spawn.Components[0].InitialData, initial: true);
            objects.Add(group, new Component(0, spawn.Owner, group, 0, null, null));
        }
        else if (spawn.SpawnType is 2 or 10 or 12)
        {
            if (spawn.Components.Length != 1 || spawn.Flags != 0)
                throw new PeerProtocolException("Unsupported global lobby structure.");
            if (spawn.Owner != -2)
                throw new PeerProtocolException("Unsupported global lobby owner.");
            if (objects.Values.Any(value => value.SpawnType == spawn.SpawnType))
                throw new PeerProtocolException("Repeated singleton lobby prefab.");
            var state = LobbyPayloads.Read(spawn.SpawnType, spawn.Components[0].InitialData, true,
                new LobbyComponentState(), clients, localRoster && probeHost.HasValue
                    && probeHost != ownClientId && clients.Count >= 2 && clients.Count <= lobbyLimit);
            objects.Add(group, new Component(spawn.SpawnType, spawn.Owner, group, 0, null, null));
            lobby.Add(group, state);
        }
        else throw new PeerProtocolException("Unsupported prefab; current gameplay compatibility remains unavailable.");
    }

    private void ApplyData(DataEvent data, Dictionary<uint, Component> objects, Dictionary<uint, PlayerInfo> infos, HashSet<int> clients, Dictionary<uint, LobbyComponentState> lobby, int ownClientId, long deliveryOrdinal, long? receivedAtMilliseconds, bool localRoster)
    {
        if (!objects.TryGetValue(data.NetId, out var component)) throw new PeerProtocolException("Data references an unknown network ID.");
        if (component.SpawnType == 1)
        {
            if (data.Target.HasValue) throw new PeerProtocolException("MeetingHud Data requires broadcast route.");
            ParticipantMeetingPayloads.ConsumeData(data.Data);
            return; // Never cache/publish votes, reports, overrules or private update timing.
        }
        if (component.SpawnType == 0)
        {
            ParticipantBootstrapPayloads.Validate(data.Data, initial: false, targeted: data.Target.HasValue);
            return;
        }
        if (component.SpawnType is 2 or 10 or 12)
        {
            lobby[data.NetId] = LobbyPayloads.Read(component.SpawnType, data.Data, false, lobby[data.NetId], clients, localRoster);
            return;
        }
        if (component.SpawnType == 11)
        {
            var info = ReadPlayerInfo(data.Data, ownClientId, deliveryOrdinal, component.Owner == -2);
            var old = infos[data.NetId];
            if (info.PlayerId != old.PlayerId || info.ClientId != old.ClientId)
                throw new PeerProtocolException("PlayerInfo identity changed.");
            // Types cannot be recovered from arbitrary TaskInfo IDs alone. Keep a prior
            // assignment only for its exact ordered instance list; mismatch permanently
            // revokes that association until another accepted SetTasks.
            infos[data.NetId] = info with
            {
                OwnTaskAssignment = old.OwnTaskAssignment?.Matches(info.OwnTasks) == true
                    ? old.OwnTaskAssignment : null,
                InitialTasksRevoked = old.InitialTasksRevoked || old.OwnTaskAssignment != null
                    && info.OwnTasks?.Entries.Any(t => t.Complete) == true
            };
            return;
        }
        var reader = new WireReader(data.Data);
        if (component.Index == 0)
        {
            if (reader.Byte() != component.PlayerId) throw new PeerProtocolException("PlayerControl identity changed.");
        }
        else if (component.Index == 2)
        {
            var sequence = reader.UInt16();
            var count = reader.PackedInt32();
            if (count < 1 || count > 32) throw new PeerProtocolException("Invalid transform sample count.");
            var previous = component.Sequence!.Value;
            var motion = component.OwnMotion;
            var received = component.OwnReceiveSequence;
            for (var index = 0; index < count; index++)
            {
                var current = unchecked((ushort)(sequence + index));
                var x = reader.UInt16();
                var y = reader.UInt16();
                // Unreliable updates may overlap or arrive out of order. Consume all samples,
                // applying only forward modulo distances 1..32767, as the pinned server does.
                if (PeerCodec.IsNewerSequence(current, previous)) previous = current;
                // Observation freshness depends on received evidence, never a local fixture write.
                // This cursor survives observation revocation so a stale sample cannot restore it.
                if (component.Owner == ownClientId && received.HasValue && PeerCodec.IsNewerSequence(current, received.Value))
                {
                    received = current;
                    motion = new OfflineOwnMotionObservation(current, x, y, deliveryOrdinal) { ReceivedAtMilliseconds = receivedAtMilliseconds };
                }
            }
            bool advanced = localRoster && received != component.OwnReceiveSequence;
            objects[data.NetId] = component with
            {
                Sequence = previous, OwnMotion = motion, OwnReceiveSequence = received,
                LocalCursorRevision = advanced ? deliveryOrdinal : component.LocalCursorRevision,
                LocalCursorSnap = !advanced && component.LocalCursorSnap
            };
        }
        else throw new PeerProtocolException("Physics updates are unsupported.");
        reader.End();
    }

    private static bool ReadBool(WireReader reader)
    {
        var value = reader.Byte();
        if (value > 1) throw new PeerProtocolException("Noncanonical boolean.");
        return value == 1;
    }

    private PlayerInfo ReadPlayerInfo(byte[] bytes, int ownClientId, long deliveryOrdinal, bool localRoster)
    {
        var reader = new WireReader(bytes);
        var playerId = reader.Byte();
        var clientId = reader.PackedInt32();
        if (playerId >= 254 || clientId < 0) throw new PeerProtocolException("Invalid participant identity.");
        var outfitCount = reader.Byte();
        if (outfitCount > 8) throw new PeerProtocolException("Too many outfits for bounded profile.");
        var outfits = new HashSet<byte>();
        for (var index = 0; index < outfitCount; index++)
        {
            if (!outfits.Add(reader.Byte())) throw new PeerProtocolException("Duplicate outfit type.");
            reader.DiscardString(128);
            _ = reader.PackedInt32();
            for (var cosmetic = 0; cosmetic < 5; cosmetic++) reader.DiscardString(128);
            for (var sequence = 0; sequence < 5; sequence++) _ = reader.Byte();
        }
        _ = reader.PackedUInt32();
        var flags = reader.Byte();
        if ((flags & ~5) != 0) throw new PeerProtocolException("Unknown PlayerInfo flags.");
        var role = reader.UInt16();
        if (ReadBool(reader)) _ = reader.UInt16();
        var taskCount = reader.Byte();
        if (taskCount > 64) throw new PeerProtocolException("Too many tasks for bounded profile.");
        var ownTasks = clientId == ownClientId ? new List<OfflineOwnTaskEntry>(taskCount) : null;
        for (var task = 0; task < taskCount; task++)
        {
            var taskId = reader.PackedUInt32();
            var complete = ReadBool(reader);
            ownTasks?.Add(new OfflineOwnTaskEntry(taskId, complete));
        }
        reader.DiscardString(128);
        reader.DiscardString(256);
        reader.End();
        // No outfits/friend codes/PUIDs or foreign tasks are retained or exposed. Own task IDs
        // and completion bits are observation only, not task types, locations or action admission.
        // The subject profile retains no foreign role values, only identity/liveness needed
        // to validate the structural receive subset and reject collisions.
        if ((localRoster || infoBindingProfile == OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation) && clientId != ownClientId)
            role = 0;
        return new PlayerInfo(playerId, clientId, (flags & 1) != 0, (flags & 4) != 0, role)
        { OwnTasks = ownTasks is null ? null : new OfflineOwnTasksObservation(ownTasks, deliveryOrdinal) };
    }

    private static void ValidateBindings(Dictionary<uint, Component> objects, Dictionary<uint, PlayerInfo> infos)
    {
        var players = objects.Where(pair => pair.Value.SpawnType == 4 && pair.Value.Index == 0).ToArray();
        if (players.GroupBy(pair => pair.Value.Owner).Any(group => group.Count() > 1) ||
            players.GroupBy(pair => pair.Value.PlayerId).Any(group => group.Count() > 1) ||
            infos.Values.GroupBy(info => info.PlayerId).Any(group => group.Count() > 1) ||
            infos.Values.GroupBy(info => info.ClientId).Any(group => group.Count() > 1))
            throw new PeerProtocolException("Ambiguous participant binding.");
        foreach (var player in players)
            foreach (var info in infos.Values.Where(info => info.PlayerId == player.Value.PlayerId || info.ClientId == player.Value.Owner))
                if (info.PlayerId != player.Value.PlayerId || info.ClientId != player.Value.Owner)
                    throw new PeerProtocolException("PlayerControl and PlayerInfo ownership disagree.");
    }

    private sealed record SubjectBinding(uint PlayerNetId, uint TransformNetId, uint InfoNetId, PlayerInfo Info);

    // Content/receive-ordinal changes are observations, not actor replacement. Critical identity,
    // base role and liveness changes retain the existing stricter actor/output revocation policy.
    private static bool SameActor(SubjectBinding first, SubjectBinding? second) => second is not null
        && first.PlayerNetId == second.PlayerNetId && first.TransformNetId == second.TransformNetId
        && first.InfoNetId == second.InfoNetId && first.Info.PlayerId == second.Info.PlayerId
        && first.Info.ClientId == second.Info.ClientId && first.Info.Dead == second.Info.Dead
        && first.Info.Disconnected == second.Info.Disconnected && first.Info.Role == second.Info.Role;

    // Bootstrap is structural identity/liveness, independent of subject role/task semantics.
    // In particular, post-Ready role assignment must not demand an impossible second Ready.
    private static bool SameBootstrapBinding(SubjectBinding first, SubjectBinding? second) => second is not null
        && first.PlayerNetId == second.PlayerNetId && first.TransformNetId == second.TransformNetId
        && first.InfoNetId == second.InfoNetId && first.Info.PlayerId == second.Info.PlayerId
        && first.Info.ClientId == second.Info.ClientId && first.Info.Dead == second.Info.Dead
        && first.Info.Disconnected == second.Info.Disconnected;

    private static void ClearOwnObservationData(Dictionary<uint, Component> objects, Dictionary<uint, PlayerInfo> infos, int owner)
    {
        foreach (var id in objects.Where(pair => pair.Value.Owner == owner && (pair.Value.OwnMotion is not null || pair.Value.GeneralOptions is not null || pair.Value.Traversal is not null)).Select(pair => pair.Key).ToArray())
            objects[id] = objects[id] with { OwnMotion = null, GeneralOptions = null, Traversal = null };
        foreach (var id in infos.Where(pair => pair.Value.ClientId == owner).Select(pair => pair.Key).ToArray())
            infos[id] = infos[id] with { OwnTasks = null, OwnTaskAssignment = null };
    }

    private void RequireEhrHostReceipt(PeerPhase currentPhase, int? currentHost, int? self,
        HashSet<int> admitted, Dictionary<uint, Component> objects, uint sourceNetId)
    {
        if (observationMode != OfflineObservationMode.Ehr803OwnPrimaryRole
            || infoBindingProfile != OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation
            || currentPhase is not (PeerPhase.Joined or PeerPhase.SceneBuffered or PeerPhase.StartNotified)
            || !currentHost.HasValue || currentHost != hostId || currentHost == self
            || !self.HasValue || !admitted.Contains(self.Value) || !admitted.Contains(currentHost.Value)
            || !objects.TryGetValue(sourceNetId, out var source) || source.SpawnType != 4
            || source.Index != 0 || source.Owner != currentHost)
            throw new PeerProtocolException("EHR receipt requires the unchanged admitted host Control and active participant session.");
    }

    private void RequireParticipantMeetingPhase(PeerPhase currentPhase, int? currentHost, int? self, HashSet<int> admitted)
    {
        if (infoBindingProfile != OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation
            || currentPhase != PeerPhase.StartNotified || !currentHost.HasValue || currentHost != hostId
            || currentHost == self || !admitted.Contains(currentHost.Value) || !self.HasValue || !admitted.Contains(self.Value))
            throw new PeerProtocolException("Meeting receive requires a started nonhost participant and unchanged admitted host.");
    }

    private static void ClearOwnMovementReceipts(Dictionary<uint, Component> objects, int owner)
    {
        foreach (var id in objects.Where(pair => pair.Value.Owner == owner
            && (pair.Value.OwnMotion is not null || pair.Value.Traversal is not null)).Select(pair => pair.Key).ToArray())
            objects[id] = objects[id] with { OwnMotion = null, Traversal = null };
    }

    private static void ClearOwnTraversal(Dictionary<uint, Component> objects, int owner)
    {
        foreach (var id in objects.Where(pair => pair.Value.Owner == owner && pair.Value.Traversal is not null).Select(pair => pair.Key).ToArray())
            objects[id] = objects[id] with { Traversal = null };
    }

    private static void ClearOwnTaskAssignments(Dictionary<uint, PlayerInfo> infos, int owner)
    {
        foreach (var id in infos.Where(pair => pair.Value.ClientId == owner && pair.Value.OwnTaskAssignment is not null).Select(pair => pair.Key).ToArray())
            infos[id] = infos[id] with { OwnTaskAssignment = null };
    }

    // This explicit capability boundary applies even when subject Info happens to use -4.
    private SubjectBinding? FindOwned(Dictionary<uint, Component> objects, Dictionary<uint, PlayerInfo> infos, int? ownId) =>
        infoBindingProfile == OfflineInfoBindingProfile.StrictImpostorServerManaged
            ? FindSubjectBinding(objects, infos, ownId) : null;

    private static SubjectBinding? FindSubjectBinding(Dictionary<uint, Component> objects, Dictionary<uint, PlayerInfo> infos, int? ownId)
    {
        if (!ownId.HasValue) return null;
        var player = objects.SingleOrDefault(pair => pair.Value.SpawnType == 4 && pair.Value.Index == 0 && pair.Value.Owner == ownId);
        if (player.Value is null) return null;
        var info = infos.SingleOrDefault(pair => pair.Value.ClientId == ownId && pair.Value.PlayerId == player.Value.PlayerId);
        if (info.Value is null) return null;
        var group = objects.Where(pair => pair.Value.Group == player.Value.Group).ToArray();
        if (group.Length != 3 || !group.Any(pair => pair.Value.Index == 1) || !group.Any(pair => pair.Value.Index == 2)) return null;
        var transform = group.Single(pair => pair.Value.Index == 2);
        return new SubjectBinding(player.Key, transform.Key, info.Key, info.Value);
    }
}
