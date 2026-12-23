using EHR.LightweightPeer;

namespace EHR.LightweightTransport;

/// <summary>Atomic offline observation plus its controller connection fence; never action admission.</summary>
internal sealed record OfflineTransportOwnPrimaryRoleObservation(
    long TransportEpoch, OfflineOwnPrimaryRoleObservation OwnPrimaryRole);

/// <summary>Atomic allowlisted own state plus the controller connection fence; never action admission.</summary>
internal sealed record OfflineTransportOwnActorObservation(long TransportEpoch, OfflineOwnActorObservation OwnActor);

/// <summary>Separate synthetic subject projection; no owned/action capability.</summary>
internal sealed record OfflineTransportOwnSubjectObservation(long TransportEpoch, OfflineOwnSubjectObservation OwnSubject);

/// <summary>
/// Internal controller for socket-free tests and the bounded admission-only probe facade.
/// There is no public live controller constructor or general runtime hook.
/// One epoch, one serialized application consumer, one serialized send attempt. All driver callbacks
/// only copy/enqueue or latch terminal state. No raw remote strings or identity data are logged.
/// </summary>
internal sealed partial class TransportController : IDisposable, IAsyncDisposable
{
    private enum AdmissionKind { Join, Scene, Return, ReadyFixture, TransformFixture, ParticipantReady, ParticipantMovement, LocalName, LocalWalk, LocalColor, LocalReady, SkeldStep }
    private sealed record TransformIntent(uint NetId, float X, float Y);
    private sealed record PendingWrite(byte[] Body, DeliveryKind Delivery, AdmissionKind Kind,
        RoundEpoch Round, Task Invalidated, ActorEpoch? Actor = null, TransformIntent? Transform = null,
        bool RequireNoPendingInbound = false, BootstrapEpoch? Bootstrap = null, ParticipantMovementPlan? Movement = null,
        LobbyStepSample? Walk = null, SkeldStepSample? Step = null, ActorEpoch? ReadyActor = null,
        PairLease? Pair = null, PrivateStep? Assisted = null);
    private sealed record PendingRead(OwnedInbound Message, long ArrivalOrdinal, long ReceivedAtMilliseconds);
    private sealed class Attempt
    {
        public readonly long Epoch;
        public readonly ITransportDriver Driver;
        public readonly TaskCompletionSource<ConnectReceipt> ConnectResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> Ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // A round transition revokes local output, but never releases an admitted send observer.
        public TaskCompletionSource<bool> OutputInvalidated = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // Subject/motion updates revoke movement without invalidating a legitimate Ready
        // send-return when post-Ready role/options arrive before that send finishes.
        public TaskCompletionSource<bool> MovementOutputInvalidated = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> ObserversDrained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> DriverDisposeCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly Queue<PendingWrite> Outbound = new();
        public readonly Queue<PendingRead> Inbound = new();
        public readonly MemoryPeerBuffer OfflineBuffer = new();
        public readonly OfflinePeerSession Protocol;
        public readonly SessionEpoch ProtocolEpoch;
        public readonly CancellationToken Cancellation;
        public readonly int GameCode;
        public readonly TransportOperationPolicy OperationPolicy;
        public IDisposable? ConnectDeadline, Lifetime, Health;
        public CancellationTokenRegistration CancellationRegistration;
        public bool Connected, Terminal, Sending, NormalDisconnect, AbortRequested, ParticipantJoinAttempted;
        public int InvocationThreadId;
        public readonly TimeSpan ConnectExpiresAt, LifetimeExpiresAt;
        public int Cleaned, SendAttempts, DisposeRequested, ObserverFaulted;
        // The connect observer is reserved before callbacks/registration can terminate this attempt.
        public int ActiveObservers = 1;
        public Exception? CleanupError;
        public long ArrivalOrdinal;
        public TimeSpan? LastSend;
        public TransportOutcome? TerminalReason;
        public LanProtocolIssue ProbeIssue;
        public bool CounterObserved;
        public bool SettingsObserved;
        public bool CustomSettingsObserved;
        public bool OptionsObserved;
        public bool LocalNameAttempted, PreexistingLabel, OwnLabelReply;
        public bool LocalColorAttempted, ColorRevoked, OwnColorReply;
        public bool ObservePairStart;
        public bool LocalReadyAttempted;
        public long? LocalReadyBaseline;
        public long? LocalPoseRevision;
        public LobbyStepSample? WalkStart;
        public SkeldStepSample? StepOrigin;
        public int StepCommands;
        public bool ChangedAxis;
        public SkeldStepSample? StationaryStart;
        public ActorEpoch? StepActor;
        public int WalkAttempts;
        public long LastWalkTick;
        public TimeSpan LastWalkTime;
        public LanPoseEvidence PoseEvidence;
        public byte? AdvertisedSeats;
        public Attempt(long epoch, ITransportDriver driver, int gameCode, CancellationToken cancellation, TimeSpan now,
            OfflineObservationMode observationMode, OfflineTaskCatalogueProfile taskCatalogue, OfflineInfoBindingProfile infoBindingProfile,
            ParticipantBootstrapProfile bootstrapProfile, TransportOperationPolicy operationPolicy)
        {
            Epoch = epoch;
            Driver = driver;
            GameCode = gameCode;
            Cancellation = cancellation;
            ConnectExpiresAt = now + TransportLimits.ConnectTimeout;
            OperationPolicy = operationPolicy;
            LifetimeExpiresAt = now + operationPolicy.MaxLifetime;
            Protocol = new OfflinePeerSession(OfflineBuffer, observationMode, taskCatalogue, infoBindingProfile, bootstrapProfile);
            ProtocolEpoch = Protocol.BeginOfflineJoin(gameCode);
            OfflineBuffer.Clear(); // Joining is an explicit bounded write; offline buffering is never I/O.
        }
    }

    private readonly object sync = new();
    private readonly ITransportClock clock;
    private readonly Func<ITransportDriver> factory;
    private readonly OfflineObservationMode observationMode;
    private readonly OfflineTaskCatalogueProfile taskCatalogue;
    private readonly OfflineInfoBindingProfile infoBindingProfile;
    private readonly ParticipantBootstrapProfile bootstrapProfile;
    private readonly TransportOperationPolicy operationPolicy;
    private Attempt? current;
    private long nextEpoch;
    private bool disposed;

    public TransportController(ITransportClock clock, Func<ITransportDriver> factory,
        OfflineObservationMode observationMode = OfflineObservationMode.BaseOnly,
        OfflineTaskCatalogueProfile taskCatalogue = OfflineTaskCatalogueProfile.None,
        OfflineInfoBindingProfile infoBindingProfile = OfflineInfoBindingProfile.StrictImpostorServerManaged,
        ParticipantBootstrapProfile bootstrapProfile = ParticipantBootstrapProfile.None,
        TransportOperationPolicy? operationPolicy = null)
    {
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.factory = factory ?? throw new ArgumentNullException(nameof(factory));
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
        this.operationPolicy = operationPolicy ?? TransportOperationPolicy.Probe;
        if (this.operationPolicy.ParticipantLifecycle && bootstrapProfile != ParticipantBootstrapProfile.Pc19SkeldStrict)
            throw new ArgumentException("Participant runtime policy requires the strict bootstrap profile.", nameof(operationPolicy));
        this.infoBindingProfile = infoBindingProfile;
        this.observationMode = observationMode;
        this.taskCatalogue = taskCatalogue;
    }

    /// <summary>Capture the epoch-bound task before reusing the controller. A terminal epoch may still be draining.</summary>
    public Task Completion { get { lock (sync) return current?.Completion.Task ?? Task.CompletedTask; } }

    public Task GetCompletion(long epoch)
    {
        lock (sync)
        {
            if (current is not { } a || a.Epoch != epoch) throw new ArgumentException("Unknown current epoch.", nameof(epoch));
            return a.Completion.Task;
        }
    }

    public TransportCleanupSnapshot CleanupSnapshot
    {
        get
        {
            lock (sync)
            {
                var a = current;
                return a is null
                    ? new(0, false, true, false, FarewellOutcome.NotRequested, false)
                    : new(a.Epoch, a.Driver.CloseRequested.IsCompleted, a.Completion.Task.IsCompletedSuccessfully,
                        a.Completion.Task.IsFaulted, a.Driver.Farewell,
                        a.Driver.HasTerminalError || a.CleanupError is not null || Volatile.Read(ref a.ObserverFaulted) != 0);
            }
        }
    }

    // The generic controller also defaults to Probe operation limits. Native
    // Local decoding additionally requires this admission-runner opt-in.
    internal bool LocalAdmissionProbe { get; init; }
    internal int LocalGuestLimit { get; init; }
    internal int LocalPriorGuests { get; init; }
    internal (int Client, uint Control)? LocalSettingsHost { get; init; }
    internal bool LocalNameProbe { get; init; }
    internal bool LocalColorProbe { get; init; }
    internal bool LocalShipProbe { get; init; }
    internal bool LocalReadyProbe { get; init; }
    internal bool LocalReadyAttempted
    {
        get { lock (sync) return current?.LocalReadyAttempted == true; }
    }
    internal bool LocalIntroMatches(ActorEpoch ready)
    {
        lock (sync) return LocalReadyProbe && LocalShipProbe && current is { } a && IsCurrentActive(a)
            && a.OperationPolicy == TransportOperationPolicy.LocalIntro && InLocalCountdown(a)
            && a.LocalReadyAttempted && a.Protocol.LocalIntroMatches(ready, completing: false);
    }

    internal bool LocalShipObserved
    {
        get { lock (sync) return LocalShipProbe && current is { } a && IsCurrentActive(a)
            && InLocalCountdown(a) && a.Protocol.LocalShipObserved; }
    }
    internal bool OwnColorReplyObserved
    {
        get { lock (sync) return current is { OwnColorReply: true, ColorRevoked: false }; }
    }

    internal LanPoseEvidence CompletedPoseEvidence
    {
        get { lock (sync) return current?.PoseEvidence ?? LanPoseEvidence.None; }
    }

    internal byte? CompletedAdvertisedSeats
    {
        get { lock (sync) return current?.AdvertisedSeats; }
    }

    internal bool OwnLabelReplyObserved
    {
        get { lock (sync) return current?.OwnLabelReply == true; }
    }

    internal (bool Settings, bool Options, bool Custom) ProbeSettingsObserved
    {
        get { lock (sync) return (current?.SettingsObserved == true, current?.OptionsObserved == true,
            current?.CustomSettingsObserved == true); }
    }

    internal bool ProbeCounterObserved
    {
        get { lock (sync) return current?.CounterObserved == true; }
    }

    internal LanProtocolIssue ProbeProtocolIssue
    {
        get { lock (sync) return current?.ProbeIssue ?? LanProtocolIssue.None; }
    }

    public TransportSnapshot Snapshot
    {
        get
        {
            lock (sync)
            {
                var a = current;
                return a is null
                    ? new(0, false, true, null, 0, 0, 0, 0, null)
                    : new(a.Epoch, a.Connected, a.Terminal, a.TerminalReason, a.Inbound.Count,
                        a.Outbound.Count, a.SendAttempts, a.ArrivalOrdinal, a.Protocol.Snapshot);
            }
        }
    }

    /// <summary>Atomic lifecycle context; pending inbound or transport uncertainty hides all evidence.</summary>
    internal AtomicParticipantContext? ParticipantContext
    {
        get
        {
            lock (sync)
            {
                var a = current;
                if (a is null || !IsCurrentActive(a) || !a.Connected || a.Inbound.Count != 0
                    || TemporalFailure(a) is not null || ReadState(a) != DriverState.Connected) return null;
                // State is an external call and may synchronously enqueue/terminate/cancel.
                if (!IsCurrentActive(a) || !a.Connected || a.Inbound.Count != 0 || TemporalFailure(a) is not null)
                    return null;
                return new(a.Epoch, a.Protocol.Snapshot, a.Protocol.OwnSubjectObservation,
                    a.Protocol.BootstrapReceipt, a.Protocol.ParticipantBootstrapEpoch, a.Protocol.ParticipantReadyAttempted);
            }
        }
    }

    /// <summary>Receive-only own actor view, atomically fenced and hidden while an inbound body is pending.</summary>
    public OfflineTransportOwnActorObservation? OwnActorObservation
    {
        get
        {
            lock (sync)
            {
                var a = current;
                if (a is null || !IsCurrentActive(a) || !a.Connected || a.Inbound.Count != 0
                    || TemporalFailure(a) is not null || ReadState(a) != DriverState.Connected) return null;
                var observation = a.Protocol.OwnActorObservation;
                return observation is null ? null : new OfflineTransportOwnActorObservation(a.Epoch, observation);
            }
        }
    }

    /// <summary>Offline-only subject evidence, fenced independently from owned/action projections.</summary>
    public OfflineTransportOwnSubjectObservation? OwnSubjectObservation
    {
        get
        {
            lock (sync)
            {
                var a = current;
                if (a is null || !IsCurrentActive(a) || !a.Connected || a.Inbound.Count != 0
                    || TemporalFailure(a) is not null || ReadState(a) != DriverState.Connected) return null;
                // An injected state callback may queue input or terminate the attempt.
                if (!IsCurrentActive(a) || a.Inbound.Count != 0 || TemporalFailure(a) is not null) return null;
                var observation = a.Protocol.OwnSubjectObservation;
                return observation is null ? null : new OfflineTransportOwnSubjectObservation(a.Epoch, observation);
            }
        }
    }

    /// <summary>Fenced own-only offline observation, unavailable while a queued body may revoke it.</summary>
    public OfflineTransportOwnPrimaryRoleObservation? OwnPrimaryRoleObservation
    {
        get
        {
            lock (sync)
            {
                var a = current;
                if (a is null || !IsCurrentActive(a) || !a.Connected || a.Inbound.Count != 0
                    || TemporalFailure(a) is not null || ReadState(a) != DriverState.Connected) return null;
                // Each Attempt owns a new peer whose local counters can repeat. Return the transport
                // fence atomically with its observation so retained copies cannot alias reconnects.
                var observation = a.Protocol.OwnPrimaryRoleObservation;
                return observation is null ? null : new OfflineTransportOwnPrimaryRoleObservation(a.Epoch, observation);
            }
        }
    }

    public Task<ConnectReceipt> ConnectAsync(int gameCode, ReadOnlyMemory<byte> helloBody,
        CancellationToken cancellation = default)
    {
        // Internal controller entry for socket-free tests and the explicit admission-only probe.
        // The general LiveTransportGate still rejects before factory creation; only the separate
        // probe facade validates its bounded private-test request before supplying a live driver.
        if (helloBody.Length is < 1 or > TransportLimits.MaxApplicationBytes)
            throw new ArgumentException("Invalid Hello body size.");
        var ownedHello = helloBody.ToArray();
        Attempt a;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (current is { Terminal: false }) throw new InvalidOperationException("An epoch is already active.");
            if (current is { } previous && !previous.Completion.Task.IsCompletedSuccessfully)
                throw new InvalidOperationException("The previous epoch has not completed successful owned cleanup.");
            if (cancellation.IsCancellationRequested)
                return Task.FromResult(new ConnectReceipt(0, TransportOutcome.Cancelled));
            var epoch = checked(++nextEpoch);
            var driver = factory();
            a = new Attempt(epoch, driver, gameCode, cancellation, clock.Now, observationMode, taskCatalogue,
                infoBindingProfile, bootstrapProfile, operationPolicy);
            current = a;
            driver.OnData = message => Receive(a, message);
            driver.OnTerminal = reason => Terminate(a, reason);
        }
        // Registration can run synchronously if cancellation races creation; keep it outside sync.
        var registration = cancellation.Register(() => Terminate(a, TransportOutcome.Cancelled));
        bool alreadyTerminal = false;
        try
        {
            lock (sync)
            {
                alreadyTerminal = a.Terminal;
                if (!alreadyTerminal)
                {
                    a.CancellationRegistration = registration;
                    a.ConnectDeadline = clock.Schedule(TransportLimits.ConnectTimeout,
                        () => ConnectDeadlineTick(a));
                    a.Lifetime = clock.Schedule(a.OperationPolicy.MaxLifetime,
                        () => Terminate(a, TransportOutcome.LifetimeExpired));
                    a.Health = clock.Schedule(TransportLimits.HealthInterval, () => HealthTick(a));
                }
            }
        }
        catch (Exception) { Terminate(a, TransportOutcome.ConnectFailed); }
        if (alreadyTerminal) registration.Dispose();
        // This is the sole observer, even if cancellation/deadline/disconnect wins first.
        _ = ObserveConnectAsync(a, ownedHello);
        return a.ConnectResult.Task;
    }

    private async Task ObserveConnectAsync(Attempt a, byte[] hello)
    {
        bool cleanup = false;
        try
        {
            ValueTask operation;
            lock (sync)
            {
                if (!IsCurrentActive(a)) return;
                if (TemporalFailure(a) is { } expiry)
                {
                    cleanup = LatchTerminalLocked(a, expiry);
                    return;
                }
                Volatile.Write(ref a.InvocationThreadId, Environment.CurrentManagedThreadId);
            }
            // Ownership was reserved before unlocking. External stop can revoke and close while
            // the synchronous driver prefix blocks; same-thread callback cleanup is deferred.
            try { operation = a.Driver.ConnectAsync(hello); }
            finally
            {
                lock (sync)
                {
                    Volatile.Write(ref a.InvocationThreadId, 0);
                    cleanup |= a.Terminal;
                }
            }
            if (cleanup) Cleanup(a);
            await operation.ConfigureAwait(false);
            IDisposable? deadline = null;
            lock (sync)
            {
                if (!IsCurrentActive(a)) return;
                if (a.Cancellation.IsCancellationRequested)
                    cleanup = LatchTerminalLocked(a, TransportOutcome.Cancelled);
                else if (clock.Now >= a.ConnectExpiresAt)
                    cleanup = LatchTerminalLocked(a, TransportOutcome.ConnectDeadline);
                else if (ReadState(a) != DriverState.Connected)
                    cleanup = LatchTerminalLocked(a, TransportOutcome.ConnectReturnedNotConnected);
                else
                {
                    a.Connected = true;
                    deadline = a.ConnectDeadline;
                    a.ConnectDeadline = null;
                    a.ConnectResult.TrySetResult(new(a.Epoch, TransportOutcome.TransportConnected));
                }
            }
            DisposeOwned(a, deadline);
        }
        catch (Exception)
        {
            Interlocked.Exchange(ref a.ObserverFaulted, 1);
            lock (sync) { cleanup |= LatchTerminalLocked(a, TransportOutcome.ConnectFailed); }
        }
        finally
        {
            if (cleanup) Cleanup(a);
            EndObserver(a);
        }
    }

    // The legacy seam is initial-lobby-only. Returned-lobby commands must retain their intended
    // round token; fetching a new token for stale work would defeat this local caller fence.
    public bool TryQueueAdmissionBody(long epoch, ReadOnlySpan<byte> body, DeliveryKind delivery)
        => TryQueueAdmissionCore(epoch, null, body, delivery);

    public bool TryQueueAdmissionBody(long epoch, RoundEpoch expectedRound, ReadOnlySpan<byte> body,
        DeliveryKind delivery) => TryQueueAdmissionCore(epoch, expectedRound, body, delivery);

    // The experimental runner has no raw public send seam. Refuse its bounded admission writes
    // while earlier callback input remains unconsumed, both here and at actual send admission.
    internal bool TryQueueProbeAdmissionBody(long epoch, ReadOnlySpan<byte> body) =>
        TryQueueAdmissionCore(epoch, null, body, DeliveryKind.Reliable, requireNoPendingInbound: true);

    internal bool TryQueueLocalReady(long epoch, ActorEpoch actor)
    {
        lock (sync)
        {
            var a = current;
            if (!LocalReadyProbe || !LocalShipProbe || a is null || a.Epoch != epoch
                || !IsCurrentActive(a) || !a.Connected || !InLocalCountdown(a)
                || !a.LocalNameAttempted || !a.OwnLabelReply || !a.LocalColorAttempted || a.LocalReadyAttempted
                || a.GameCode != LanAdmissionProfile.GameCode || a.Sending || a.Inbound.Count != 0
                || a.Outbound.Count != 0 || TemporalFailure(a) is not null
                || a.SendAttempts >= a.OperationPolicy.MaxSendAttempts
                || a.Protocol.LocalReadyRequest(actor) is not { } body) return false;
            a.Outbound.Enqueue(new(body, DeliveryKind.Reliable, AdmissionKind.LocalReady, actor.Round,
                a.OutputInvalidated.Task, Actor: actor, RequireNoPendingInbound: true));
            return true;
        }
    }

    internal bool TryQueueLocalColor(long epoch, ActorEpoch actor)
    {
        lock (sync)
        {
            var a = current;
            if (!LocalAdmissionProbe || !LocalNameProbe || !LocalColorProbe || LocalWalkProbe
                || a is null || a.Epoch != epoch || !IsCurrentActive(a) || !a.Connected
                || !a.OperationPolicy.IsAdmissionProbe || a.GameCode != LanAdmissionProfile.GameCode
                || !a.LocalNameAttempted || !a.OwnLabelReply || a.LocalColorAttempted || a.ColorRevoked
                || a.Inbound.Count != 0 || a.Outbound.Count != 0 || a.Sending || TemporalFailure(a) is not null
                || a.SendAttempts >= a.OperationPolicy.MaxSendAttempts
                || a.Protocol.LocalColorRequest(actor, LocalPriorGuests) is not { } body) return false;
            a.Outbound.Enqueue(new(body, DeliveryKind.Reliable, AdmissionKind.LocalColor, actor.Round,
                a.OutputInvalidated.Task, Actor: actor, RequireNoPendingInbound: true));
            return true;
        }
    }

    internal bool TryQueueLocalName(long epoch, ActorEpoch actor)
    {
        lock (sync)
        {
            var a = current;
            if (!LocalAdmissionProbe || !LocalNameProbe || a is null || a.Epoch != epoch
                || !IsCurrentActive(a) || !a.Connected || !a.OperationPolicy.IsAdmissionProbe
                || a.GameCode != LanAdmissionProfile.GameCode || a.LocalNameAttempted || a.PreexistingLabel
                || a.Inbound.Count != 0 || a.Outbound.Count != 0 || a.Sending || TemporalFailure(a) is not null
                || a.SendAttempts >= a.OperationPolicy.MaxSendAttempts
                || a.Protocol.LocalNameRequest(actor, LocalPriorGuests) is not { } body) return false;
            a.Outbound.Enqueue(new(body, DeliveryKind.Reliable, AdmissionKind.LocalName, actor.Round,
                a.OutputInvalidated.Task, Actor: actor, RequireNoPendingInbound: true));
            return true;
        }
    }

    // Only canonical initial join / assigned-self scene bodies. Return and actor fixtures use the
    // explicit typed operations below. This raw-body seam never accepts Ready, movement or RPCs.
    private bool TryQueueAdmissionCore(long epoch, RoundEpoch? expectedRound, ReadOnlySpan<byte> body,
        DeliveryKind delivery, bool requireNoPendingInbound = false)
    {
        Attempt? cleanup = null;
        bool accepted = false;
        lock (sync)
        {
            var a = current;
            if (a is null || a.Epoch != epoch || !IsCurrentActive(a) || !a.Connected
                || !TransportLimits.ValidDelivery(delivery) || body.Length is < 1 or > TransportLimits.MaxApplicationBytes)
                return false;
            if (TemporalFailure(a) is { } expiry)
            {
                if (LatchTerminalLocked(a, expiry)) cleanup = a;
            }
            else if (ReadState(a) != DriverState.Connected)
            {
                if (LatchTerminalLocked(a, TransportOutcome.SendStateLost)) cleanup = a;
            }
            else if ((!requireNoPendingInbound || a.Inbound.Count == 0)
                && (!a.OperationPolicy.ParticipantLifecycle || (IsCurrentActive(a) && TemporalFailure(a) is null
                    && a.Inbound.Count == 0 && a.Outbound.Count == 0 && delivery == DeliveryKind.Reliable
                    && !(a.Protocol.Snapshot.Phase == PeerPhase.AwaitingJoinedGame && a.ParticipantJoinAttempted)))
                && a.Outbound.Count < TransportLimits.MaxOutboundMessages
                && a.SendAttempts + a.Outbound.Count < a.OperationPolicy.MaxSendAttempts)
            {
                var peer = a.Protocol.Snapshot;
                var roundMatches = expectedRound.HasValue ? expectedRound.Value == peer.Round : peer.RoundSequence == 0;
                if (roundMatches && (peer.RoundSequence == 0 || delivery == DeliveryKind.Reliable)
                    && IsCanonicalAdmission(a, body))
                {
                    a.Outbound.Enqueue(new(body.ToArray(), delivery,
                        peer.Phase == PeerPhase.Joined ? AdmissionKind.Scene : AdmissionKind.Join,
                        peer.Round, a.OutputInvalidated.Task, RequireNoPendingInbound: requireNoPendingInbound));
                    accepted = true;
                }
            }
        }
        if (cleanup is not null) Cleanup(cleanup);
        return accepted;
    }

    /// <summary>
    /// Explicit local operator intent only. Queueing does not reopen the peer or reconnect.
    /// A bounded reliable JoinGame attempt calls the reviewed reducer immediately before sending.
    /// </summary>
    public bool TryQueueReturnToLobby(long epoch, RoundEpoch expectedRound)
    {
        Attempt? cleanup = null;
        bool accepted = false;
        lock (sync)
        {
            var a = current;
            if (a is null || a.Epoch != epoch || !IsCurrentActive(a) || !a.Connected) return false;
            if (TemporalFailure(a) is { } expiry)
            {
                if (LatchTerminalLocked(a, expiry)) cleanup = a;
            }
            else if (ReadState(a) != DriverState.Connected)
            {
                if (LatchTerminalLocked(a, TransportOutcome.SendStateLost)) cleanup = a;
            }
            else
            {
                var peer = a.Protocol.Snapshot;
                if (!peer.Faulted && peer.Phase == PeerPhase.Ended && peer.Round == expectedRound
                    && a.Inbound.Count == 0 && a.Outbound.Count == 0
                    && a.SendAttempts < a.OperationPolicy.MaxSendAttempts)
                {
                    a.Outbound.Enqueue(new(PeerCodec.JoinGame(a.GameCode), DeliveryKind.Reliable,
                        AdmissionKind.Return, peer.Round, a.OutputInvalidated.Task));
                    accepted = true;
                }
            }
        }
        if (cleanup is not null) Cleanup(cleanup);
        return accepted;
    }

    internal bool TryQueueParticipantJoin(long epoch)
    {
        lock (sync)
        {
            var a = current;
            return a is not null && a.Epoch == epoch && a.OperationPolicy.ParticipantLifecycle
                && a.Protocol.Snapshot.Phase == PeerPhase.AwaitingJoinedGame
                && TryQueueAdmissionCore(epoch, null, PeerCodec.JoinGame(a.GameCode), DeliveryKind.Reliable, true);
        }
    }

    internal bool TryQueueParticipantScene(long epoch, RoundEpoch expectedRound)
    {
        lock (sync)
        {
            var a = current;
            return a is not null && a.Epoch == epoch && a.OperationPolicy.ParticipantLifecycle
                && a.Protocol.Snapshot is { Phase: PeerPhase.Joined, ClientId: int self }
                && TryQueueAdmissionCore(epoch, expectedRound, PeerCodec.SceneChange(a.GameCode, self), DeliveryKind.Reliable, true);
        }
    }

    /// <summary>Only the original reducer-created bootstrap lease admits one lifecycle Ready attempt.</summary>
    internal bool TryQueueParticipantReady(long epoch, BootstrapEpoch expected)
    {
        lock (sync)
        {
            var a = current;
            if (a is null || a.Epoch != epoch || !a.OperationPolicy.ParticipantLifecycle
                || !IsCurrentActive(a) || !a.Connected || a.Inbound.Count != 0 || a.Outbound.Count != 0
                || a.Sending || a.SendAttempts >= a.OperationPolicy.MaxSendAttempts
                || TemporalFailure(a) is not null || ReadState(a) != DriverState.Connected) return false;
            if (!IsCurrentActive(a) || !a.Connected || a.Inbound.Count != 0 || a.Outbound.Count != 0
                || a.Sending || TemporalFailure(a) is not null || !a.Protocol.CanBufferParticipantReady(expected)) return false;
            if (roomMap != null && !PrivateReady(a)) return false;
            a.Outbound.Enqueue(new(PeerCodec.Ready(a.GameCode, a.Protocol.Snapshot.ClientId!.Value),
                DeliveryKind.Reliable, AdmissionKind.ParticipantReady, expected.Round,
                a.OutputInvalidated.Task, RequireNoPendingInbound: true, Bootstrap: expected));
            return true;
        }
    }

    /// <summary>Explicit offline Ready fixture. Retain both transport and actor tokens with intent.</summary>
    public bool TryQueueReadyFixture(long epoch, ActorEpoch expectedActor) =>
        TryQueueActorFixture(epoch, expectedActor, null);

    /// <summary>
    /// Offline owned-transform serialization only, not gameplay/action-policy admission. No live
    /// constructor reaches this seam. The sequence and bytes are derived only at the admitted send.
    /// </summary>
    public bool TryQueueOwnedTransformFixture(long epoch, ActorEpoch expectedActor, uint transformNetId,
        float x, float y) => TryQueueActorFixture(epoch, expectedActor, new(transformNetId, x, y));

    private bool TryQueueActorFixture(long epoch, ActorEpoch expectedActor, TransformIntent? transform)
    {
        Attempt? cleanup = null;
        bool accepted = false;
        lock (sync)
        {
            var a = current;
            if (a is null || a.Epoch != epoch || !IsCurrentActive(a) || !a.Connected) return false;
            if (TemporalFailure(a) is { } expiry)
            {
                if (LatchTerminalLocked(a, expiry)) cleanup = a;
            }
            else if (ReadState(a) != DriverState.Connected)
            {
                if (LatchTerminalLocked(a, TransportOutcome.SendStateLost)) cleanup = a;
            }
            else if (a.Inbound.Count == 0 && a.Outbound.Count < TransportLimits.MaxOutboundMessages
                && a.SendAttempts + a.Outbound.Count < a.OperationPolicy.MaxSendAttempts)
            {
                // Queueing is nonmutating. Pending inbound may revoke binding/phase, and must be
                // consumed before new actor intent. Ready cannot be duplicated ahead of its attempt.
                if (transform is null && a.Outbound.Count == 0 && a.Protocol.CanBufferReadyFixture(expectedActor))
                {
                    a.Outbound.Enqueue(new(PeerCodec.Ready(a.GameCode, a.Protocol.Snapshot.ClientId!.Value),
                        DeliveryKind.Reliable, AdmissionKind.ReadyFixture, expectedActor.Round,
                        a.OutputInvalidated.Task, expectedActor));
                    accepted = true;
                }
                else if (transform is not null && a.Protocol.CanBufferOwnedTransformFixture(expectedActor,
                    transform.NetId, transform.X, transform.Y))
                {
                    a.Outbound.Enqueue(new(Array.Empty<byte>(), DeliveryKind.Unreliable,
                        AdmissionKind.TransformFixture, expectedActor.Round, a.OutputInvalidated.Task,
                        expectedActor, transform));
                    accepted = true;
                }
            }
        }
        if (cleanup is not null) Cleanup(cleanup);
        return accepted;
    }

    public async Task<WriteReceipt> FlushOneAsync(long epoch)
    {
        Attempt a;
        PendingWrite write;
        int attempt;
        bool cleanup = false;
        lock (sync)
        {
            if (current is not { } active || active.Epoch != epoch || !IsCurrentActive(active) || !active.Connected)
                return new(epoch, 0, WriteOutcome.StaleOrTerminal);
            a = active;
            var expiry = TemporalFailure(a);
            if (expiry is not null || ReadState(a) != DriverState.Connected)
            {
                cleanup = LatchTerminalLocked(a, expiry ?? TransportOutcome.SendStateLost);
                write = null!;
                attempt = 0;
            }
            else
            {
                if (a.Sending) return new(epoch, a.SendAttempts, WriteOutcome.Busy);
                if (a.Outbound.Count == 0) return new(epoch, a.SendAttempts, WriteOutcome.Empty);
                if (a.Outbound.Peek().RequireNoPendingInbound && a.Inbound.Count != 0)
                    return new(epoch, a.SendAttempts, WriteOutcome.Busy);
                if (a.LastSend is TimeSpan previous && clock.Now - previous < TransportLimits.MinSendInterval)
                    return new(epoch, a.SendAttempts, WriteOutcome.RateLimited);
                write = a.Outbound.Dequeue();
                if (!IsCanonicalWrite(a, write, clock.Now))
                    return new(epoch, a.SendAttempts, WriteOutcome.RejectedState);
                a.Sending = true;
                a.ActiveObservers++;
                attempt = ++a.SendAttempts;
                a.LastSend = clock.Now;
            }
        }
        // ReadState can synchronously report termination before this invocation wins the latch.
        // In that case no write/observer was admitted even though cleanup is already underway.
        if (write is null)
        {
            if (cleanup) Cleanup(a);
            return new(epoch, 0, WriteOutcome.StaleOrTerminal);
        }
        // ObserveSendAsync catches every outcome even when the terminal signal wins this race.
        var send = ObserveSendAsync(a, write, attempt);
        var winner = await Task.WhenAny(send, a.Ended.Task, write.Invalidated).ConfigureAwait(false);
        if (winner != send) return new(epoch, attempt, WriteOutcome.StaleOrTerminal);
        return await send.ConfigureAwait(false);
    }

    private async Task<WriteReceipt> ObserveSendAsync(Attempt a, PendingWrite write, int attempt)
    {
        bool cleanup = false;
        try
        {
            ValueTask operation;
            byte[] body = write.Body;
            lock (sync)
            {
                if (!IsCurrentActive(a) || write.Invalidated.IsCompleted)
                    return new(a.Epoch, attempt, WriteOutcome.StaleOrTerminal);
                var expiry = TemporalFailure(a);
                if (expiry is not null || ReadState(a) != DriverState.Connected)
                {
                    cleanup = LatchTerminalLocked(a, expiry ?? TransportOutcome.SendStateLost);
                    return new(a.Epoch, attempt, WriteOutcome.Failed);
                }
                // An injected driver-state read can advance the monotonic clock or cancel.
                // Recheck after that external call at the participant's actual invocation fence.
                if ((a.OperationPolicy.ParticipantLifecycle || write.Kind is AdmissionKind.LocalName or AdmissionKind.LocalWalk or AdmissionKind.LocalColor or AdmissionKind.LocalReady or AdmissionKind.SkeldStep)
                    && TemporalFailure(a) is { } postStateExpiry)
                {
                    cleanup = LatchTerminalLocked(a, postStateExpiry);
                    return new(a.Epoch, attempt, WriteOutcome.Failed);
                }
                if (!IsCanonicalWrite(a, write, clock.Now)) return new(a.Epoch, attempt, WriteOutcome.RejectedState);
                if (write.Kind == AdmissionKind.LocalColor) a.LocalColorAttempted = true;
                if (write.Kind == AdmissionKind.LocalReady)
                {
                    a.LocalReadyAttempted = true;
                    a.LocalReadyBaseline = a.Protocol.Snapshot.LastDeliverySequence;
                }
                if (write.Kind == AdmissionKind.SkeldStep)
                {
                    if (write.Step is { FollowCourse: true } next && a.StepOrigin is { Course: not null } previous)
                    {
                        // MayStartPairStep just verified the previous stop. A change
                        // of axis only counts once the new endpoint is verified too.
                        a.ChangedAxis |= (previous.Heading.Unit().X == 0) != (next.Heading.Unit().X == 0);
                    }
                    ++a.StepCommands;
                    a.StepOrigin = write.Step;
                    a.StepActor = write.Actor;
                }
                if (write.Kind == AdmissionKind.LocalWalk)
                {
                    a.WalkStart ??= write.Walk!;
                    a.WalkAttempts++;
                    a.LastWalkTime = clock.Now;
                    a.LastWalkTick = write.Walk!.Tick;
                }
                if (write.Kind == AdmissionKind.LocalName)
                {
                    a.LocalNameAttempted = true;
                    a.LocalPoseRevision = a.Protocol.LocalPoseCategory()?.Revision;
                }
                if (write.Kind == AdmissionKind.Join && a.OperationPolicy.ParticipantLifecycle)
                    a.ParticipantJoinAttempted = true;
                if (write.Kind == AdmissionKind.Scene)
                {
                    // Record only that the scene body is buffered/being attempted, never ACKed.
                    // A dependent inbound Start may arrive while the send ValueTask is pending.
                    a.Protocol.BufferSceneChange();
                    a.OfflineBuffer.Clear();
                }
                else if (write.Kind == AdmissionKind.Return)
                {
                    // Empty inbound is rechecked under the same lock as the phase transition.
                    // Earlier callbacks cannot be reinterpreted as responses to this new request.
                    a.Protocol.BufferReturnToLobby();
                    a.OfflineBuffer.Clear();
                }
                else if (write.Kind == AdmissionKind.ParticipantReady)
                {
                    a.Protocol.BufferParticipantReady(write.Bootstrap!);
                    body = TakeBufferedBody(a, write.Delivery);
                }
                else if (write.Assisted is { } assisted)
                {
                    // Mark it spent before handing off to the driver. An uncertain send
                    // cannot be retried using the last settled position.
                    privateFlight = assisted;
                    privateOffer = null;
                }
                else if (write.Kind == AdmissionKind.ParticipantMovement)
                {
                    a.Protocol.BufferParticipantMovement(write.Movement!);
                    body = TakeBufferedBody(a, write.Delivery);
                }
                else if (write.Kind == AdmissionKind.ReadyFixture)
                {
                    a.Protocol.BufferReady();
                    body = TakeActorFixtureBody(a, write.Delivery);
                }
                else if (write.Kind == AdmissionKind.TransformFixture)
                {
                    var transform = write.Transform!;
                    a.Protocol.BufferOwnedTransformFixture(write.Round, transform.NetId, transform.X, transform.Y);
                    body = TakeActorFixtureBody(a, write.Delivery);
                }
                Volatile.Write(ref a.InvocationThreadId, Environment.CurrentManagedThreadId);
            }
            try { operation = a.Driver.SendBodyAsync(body, write.Delivery); }
            finally
            {
                lock (sync)
                {
                    Volatile.Write(ref a.InvocationThreadId, 0);
                    cleanup |= a.Terminal;
                }
            }
            if (cleanup) Cleanup(a);
            await operation.ConfigureAwait(false);
            lock (sync)
            {
                if (!IsCurrentActive(a) || write.Invalidated.IsCompleted)
                    return new(a.Epoch, attempt, WriteOutcome.StaleOrTerminal);
                var expiry = TemporalFailure(a);
                if (expiry is not null || ReadState(a) != DriverState.Connected)
                {
                    cleanup = LatchTerminalLocked(a, expiry ?? TransportOutcome.SendStateLost);
                    return new(a.Epoch, attempt, WriteOutcome.Failed);
                }
                // This is deliberately only a local attempt completion, never an ACK or delivery.
                return new(a.Epoch, attempt, WriteOutcome.AttemptReturned);
            }
        }
        catch (Exception)
        {
            Interlocked.Exchange(ref a.ObserverFaulted, 1);
            lock (sync) { cleanup |= LatchTerminalLocked(a, TransportOutcome.SendFailed); }
            return new(a.Epoch, attempt, WriteOutcome.Failed);
        }
        finally
        {
            lock (sync) { a.Sending = false; }
            if (cleanup) Cleanup(a);
            EndObserver(a);
        }
    }

    private static byte[] TakeActorFixtureBody(Attempt a, DeliveryKind delivery) => TakeBufferedBody(a, delivery);

    private static byte[] TakeBufferedBody(Attempt a, DeliveryKind delivery)
    {
        var message = a.OfflineBuffer.Dequeue();
        if (message is null || a.OfflineBuffer.Count != 0 || message.Epoch != a.ProtocolEpoch || message.Delivery != delivery)
            throw new InvalidOperationException("Typed reducer output invariant failed.");
        var body = message.CopyPayload();
        if (body.Length is < 1 or > TransportLimits.MaxApplicationBytes)
            throw new InvalidOperationException("Typed reducer body exceeds transport bounds.");
        return body;
    }

    // The Local host may send a burst at countdown. Allow at most 35,200 bytes
    // of queued application bodies, only after the bound color reply commits.
    private bool InLocalCountdown(Attempt a) =>
        LocalAdmissionProbe && (LocalGuestLimit == 0 || a.ObservePairStart) && LocalNameProbe && LocalColorProbe && !LocalWalkProbe
        && a.OperationPolicy.IsAdmissionProbe && a.OwnColorReply && !a.ColorRevoked;

    private int InboundLimit(Attempt a) => InLocalCountdown(a) ? 32 : TransportLimits.MaxInboundMessages;

    private void Receive(Attempt a, OwnedInbound message)
    {
        bool cleanup = false;
        lock (sync)
        {
            if (!IsCurrentActive(a)) return;
            if (TemporalFailure(a) is { } expiry)
                cleanup = LatchTerminalLocked(a, expiry);
            else if (message is null || message.Length is < 1 or > TransportLimits.MaxApplicationBytes
                || !TransportLimits.ValidDelivery(message.Delivery))
                cleanup = LatchTerminalLocked(a, TransportOutcome.MalformedInbound);
            else if (a.Inbound.Count >= InboundLimit(a))
                cleanup = LatchTerminalLocked(a, TransportOutcome.InboundOverflow);
            else
            {
                // Serialized callback arrival only. Reliable packets can arrive out of wire order.
                var owned = new OwnedInbound(message.CopyBody(), message.Delivery);
                a.Inbound.Enqueue(new(owned, checked(++a.ArrivalOrdinal), checked((long)clock.Now.TotalMilliseconds)));
            }
        }
        if (cleanup && !IsCurrentInvocationThread(a)) Cleanup(a);
    }

    public bool ProcessOneInbound(long epoch)
    {
        Attempt? cleanup = null;
        bool accepted = false;
        lock (sync)
        {
            var a = current;
            if (a is null || a.Epoch != epoch || !IsCurrentActive(a) || !a.Connected || a.Inbound.Count == 0)
                return false;
            if (TemporalFailure(a) is { } expiry)
            {
                if (LatchTerminalLocked(a, expiry)) cleanup = a;
            }
            else if (ReadState(a) != DriverState.Connected)
            {
                if (LatchTerminalLocked(a, TransportOutcome.HealthStateLost)) cleanup = a;
            }
            else
            {
                var inbound = a.Inbound.Dequeue();
                var previous = a.Protocol.Snapshot;
                var previousBootstrap = a.Protocol.ParticipantBootstrapEpoch;
                var previousSubject = a.Protocol.OwnSubjectObservation;
                accepted = a.Protocol.TryReceiveOffline(a.ProtocolEpoch, inbound.ArrivalOrdinal,
                    inbound.Message.CopyBody(), out var rejection, inbound.ReceivedAtMilliseconds,
                    roomMap != null || LocalAdmissionProbe && a.OperationPolicy.IsAdmissionProbe
                        ? LanAdmissionProfile.GameCode : null, out var lobby,
                    localStartSettings: InLocalCountdown(a) && inbound.Message.Delivery == DeliveryKind.Reliable,
                    observeLocalShip: LocalShipProbe || a.ObservePairStart,
                    localReady: (LocalReadyProbe || a.ObservePairStart) && a.LocalReadyAttempted,
                    localIntro: a.OperationPolicy == PairIntroPolicy && InLocalCountdown(a)
                        && (LocalGuestLimit == 0 || (a.ObservePairStart && a.LocalReadyAttempted)),
                    localPriorGuests: LocalPriorGuests, localGuestLimit: LocalGuestLimit,
                    reliableGroupDelivery: inbound.Message.Delivery == DeliveryKind.Reliable,
                    groupIdentityConfirmed: LocalGuestLimit >= 1 && LocalNameProbe && LocalColorProbe &&
                        a.LocalNameAttempted && a.OwnLabelReply && a.LocalColorAttempted && a.OwnColorReply && !a.ColorRevoked,
                    observePairStart: a.ObservePairStart,
                    settingsHostHint: a.OperationPolicy == TransportOperationPolicy.LocalGroupStep
                        || a.OperationPolicy == TransportOperationPolicy.LocalGroupCourse ? LocalSettingsHost : null,
                    privateRoom: roomMap == null ? null : (roomHost, roomSlot + 1));
                if (accepted)
                {
                    a.CounterObserved |= lobby.Counter;
                    a.SettingsObserved |= lobby.Settings;
                    a.CustomSettingsObserved |= lobby.CustomSettings;
                    a.OptionsObserved |= lobby.Options;
                    if (LocalColorProbe && lobby.OwnColorMatch is bool matches)
                    {
                        if (!a.LocalColorAttempted || !matches) a.ColorRevoked = true;
                        else a.OwnColorReply = true;
                    }
                    if ((LocalNameProbe || roomMap != null && inbound.Message.Delivery == DeliveryKind.Reliable) && lobby.OwnLabel)
                    {
                        if (a.LocalNameAttempted) a.OwnLabelReply = true;
                        else a.PreexistingLabel = true;
                    }
                }
                if (!accepted && a.OperationPolicy.IsAdmissionProbe)
                    a.ProbeIssue = LanAdmissionProbeRunner.ClassifyRejection(rejection);
                if (!accepted && LatchTerminalLocked(a, TransportOutcome.ProtocolRejected)) cleanup = a;
                else if (accepted && a.Protocol.Snapshot.Phase == PeerPhase.Removed
                    && LatchTerminalLocked(a, TransportOutcome.ProtocolRemoved)) cleanup = a;
                else if (accepted && ((previous.Phase != PeerPhase.Ended && a.Protocol.Snapshot.Phase == PeerPhase.Ended)
                    || previous.OwnershipGeneration != a.Protocol.Snapshot.OwnershipGeneration
                    || !ReferenceEquals(previousBootstrap, a.Protocol.ParticipantBootstrapEpoch)))
                {
                    // The reducer commits a whole batch first. A malformed suffix cannot partially
                    // end/reopen/rebind an actor. The generation also remembers transient loss and
                    // changed info restored in the same batch. Preserve queued inbound/removals.
                    a.Outbound.Clear();
                    a.OutputInvalidated.TrySetResult(true);
                    a.OutputInvalidated = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    a.MovementOutputInvalidated.TrySetResult(true);
                    a.MovementOutputInvalidated = new(TaskCreationOptions.RunContinuationsAsynchronously);
                }
                else if (accepted && previousSubject is not null
                    && (a.Protocol.OwnSubjectObservation is not { } currentSubject
                        || previousSubject.Subject != currentSubject.Subject
                        || !ReferenceEquals(previousSubject.Motion, currentSubject.Motion)
                        || !ReferenceEquals(previousSubject.Traversal, currentSubject.Traversal)
                        || !ReferenceEquals(previousSubject.Meeting, currentSubject.Meeting)))
                {
                    // A transient/recreated subject, received pose, or traversal receipt invalidates movement
                    // intent and its admitted observer, not unrelated lifecycle Ready output.
                    var retained = a.Outbound.Where(write => write.Kind != AdmissionKind.ParticipantMovement).ToArray();
                    a.Outbound.Clear();
                    foreach (var write in retained) a.Outbound.Enqueue(write);
                    a.MovementOutputInvalidated.TrySetResult(true);
                    a.MovementOutputInvalidated = new(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }
        }
        if (cleanup is not null) Cleanup(cleanup);
        return accepted;
    }

    public void Disconnect(long epoch)
    {
        Attempt? a;
        lock (sync)
        {
            a = current;
            if (a is null || a.Epoch != epoch || !IsCurrentActive(a)) return;
            var reason = TemporalFailure(a) ?? TransportOutcome.LocalDisconnected;
            a.NormalDisconnect = reason == TransportOutcome.LocalDisconnected && a.Connected &&
                ReadState(a) == DriverState.Connected;
            if (a.NormalDisconnect) a.ActiveObservers++; // Reserve before terminal can drain.
            if (!LatchTerminalLocked(a, reason)) return;
        }
        // Logical revocation is synchronous. Only normal operator disconnect gets a source-owned
        // courtesy budget; it must not race an unconditional immediate driver.Dispose here.
        Cleanup(a);
    }

    /// <summary>
    /// Atomically fence a probe's structural result against queued input and revoke admission.
    /// This does not authenticate ownership or grant gameplay; later callbacks cannot change it.
    /// </summary>
    internal bool TryCompleteLocalIntro(long epoch, ActorEpoch actor, SkeldCursorSample? cursor,
        out LanCursorComparison comparison, SkeldStepSample? finalStep, out bool stopped)
    {
        stopped = false;
        comparison = LanCursorComparison.Unavailable;
        Attempt? a;
        lock (sync)
        {
            a = current;
            if (!LocalReadyProbe || !LocalShipProbe || a is null || a.Epoch != epoch
                || a.OperationPolicy != TransportOperationPolicy.LocalIntro || !IsCurrentActive(a)
                || !a.Connected || !a.LocalReadyAttempted || ReadState(a) != DriverState.Connected
                || !IsCurrentActive(a) || TemporalFailure(a) is not null || !InLocalCountdown(a)
                || a.Sending || a.Inbound.Count != 0 || a.Outbound.Count != 0 || !a.OwnLabelReply
                || !a.Protocol.LocalIntroMatches(actor, completing: true)) return false;
            stopped = SkeldStepProbe && StepConfirmed(a, actor, finalStep);
            // Read only the assigned transform at the completion fence. A later delivery
            // is evidence of a sample, never acknowledgement or permission to move.
            if (a.LocalReadyBaseline is long baseline && a.Protocol.LocalPoseCategory(afterIntro: true) is { } sample)
                a.PoseEvidence = sample.Revision <= baseline ? LanPoseEvidence.PreReadyOnly
                    : sample.Edge ? LanPoseEvidence.PostReadyWireEdge
                    : sample.NearZero ? LanPoseEvidence.PostReadyNearOrigin
                    : sample.Kind == OfflineMotionObservationKind.SnapTo ? LanPoseEvidence.PostReadySnap
                    : LanPoseEvidence.PostReadyTransform;
            if (cursor is { } s && s.Tick > 0 && Environment.TickCount64 - s.Tick is >= 0 and <= 150)
            {
                var peer = a.Protocol;
                if (!peer.MatchesLocalSubject(s.Client, s.Player, s.Control, s.Transform))
                    comparison = LanCursorComparison.SubjectMismatch;
                else if (peer.LocalIntroCursor() is { } received)
                {
                    comparison = s.Compare(received.Sequence);
                    if (a.PoseEvidence == LanPoseEvidence.None && a.LocalReadyBaseline is long fence
                        && received.Revision > fence)
                        a.PoseEvidence = received.Snap ? LanPoseEvidence.RevokedPostReadySnap
                            : LanPoseEvidence.RevokedPostReadyTransform;
                }
            }
            a.NormalDisconnect = true;
            a.ActiveObservers++;
            LatchTerminalLocked(a, TransportOutcome.LocalDisconnected);
        }
        Cleanup(a);
        return true;
    }

    internal bool TryCompleteAdmissionProbe(long epoch)
    {
        Attempt? a;
        lock (sync)
        {
            a = current;
            if (a is null || a.Epoch != epoch || !IsCurrentActive(a) || !a.Connected
                || a.Sending || a.Inbound.Count != 0 || a.Outbound.Count != 0
                || TemporalFailure(a) is not null || ReadState(a) != DriverState.Connected) return false;
            // ReadState can invoke an injected callback. Recheck the whole local fence afterward.
            if (TemporalFailure(a) is not null || !IsCurrentActive(a) || a.Inbound.Count != 0 || a.Outbound.Count != 0
                || a.Protocol.Snapshot is not { Faulted: false, Phase: PeerPhase.SceneBuffered,
                    RoundSequence: 0, OwnedPlayerNetId: not null, OwnedTransformNetId: not null } peer
                || peer.ClientId == peer.HostId) return false;
            if (LocalAdmissionProbe) a.AdvertisedSeats = a.Protocol.LocalAdvertisedSeats();
            if (LocalNameProbe && a.OwnLabelReply && a.LocalPoseRevision is long revision
                && a.Protocol.LocalPoseCategory() is { } finalPose)
            {
                a.PoseEvidence = finalPose.Revision != revision ? LanPoseEvidence.Refreshed
                    : finalPose.Edge ? LanPoseEvidence.UnchangedWireEdge
                    : finalPose.NearZero ? LanPoseEvidence.UnchangedNearOrigin : LanPoseEvidence.UnchangedInterior;
            }
            a.NormalDisconnect = true;
            a.ActiveObservers++;
            LatchTerminalLocked(a, TransportOutcome.LocalDisconnected);
        }
        Cleanup(a);
        return true;
    }

    private async Task ObserveDisconnectAsync(Attempt a)
    {
        try
        {
            // A cancellation/Dispose may have won before the courtesy invocation was admitted.
            bool invoke;
            lock (sync) { invoke = !a.AbortRequested && Volatile.Read(ref a.DisposeRequested) == 0; }
            if (invoke) await a.Driver.DisconnectAsync().ConfigureAwait(false);
        }
        catch (Exception error) { RecordCleanupError(a, error); }
        finally
        {
            RequestDriverDispose(a);
            DisposeRegistration(a);
            EndObserver(a);
        }
    }

    private void ConnectDeadlineTick(Attempt a)
    {
        bool admitted = false;
        bool cleanup = false;
        try
        {
            lock (sync)
            {
                if (!IsCurrentActive(a) || a.Connected) return;
                a.ActiveObservers++;
                admitted = true;
                cleanup = LatchTerminalLocked(a, TransportOutcome.ConnectDeadline);
            }
            if (cleanup) Cleanup(a);
        }
        finally { if (admitted) EndObserver(a); }
    }

    private void HealthTick(Attempt a)
    {
        bool admitted = false;
        bool cleanup = false;
        IDisposable? elapsed = null;
        try
        {
            lock (sync)
            {
                if (!IsCurrentActive(a)) return;
                // This callback owns the detached elapsed alarm until its actual Dispose returns.
                // Concurrent shutdown must not complete while that release is still in flight.
                a.ActiveObservers++;
                admitted = true;
                elapsed = a.Health;
                a.Health = null;
                if (TemporalFailure(a) is { } expiry)
                    cleanup = LatchTerminalLocked(a, expiry);
                else if (a.Connected && ReadState(a) != DriverState.Connected)
                    cleanup = LatchTerminalLocked(a, TransportOutcome.HealthStateLost);
                else
                {
                    try { a.Health = clock.Schedule(TransportLimits.HealthInterval, () => HealthTick(a)); }
                    catch (Exception) { cleanup = LatchTerminalLocked(a, TransportOutcome.HealthStateLost); }
                }
            }
            if (cleanup) Cleanup(a);
            DisposeOwned(a, elapsed);
        }
        finally { if (admitted) EndObserver(a); }
    }

    private TransportOutcome? TemporalFailure(Attempt a)
    {
        if (a.Cancellation.IsCancellationRequested) return TransportOutcome.Cancelled;
        if (clock.Now >= a.LifetimeExpiresAt) return TransportOutcome.LifetimeExpired;
        if (!a.Connected && clock.Now >= a.ConnectExpiresAt) return TransportOutcome.ConnectDeadline;
        return null;
    }

    private static DriverState ReadState(Attempt a)
    {
        try { return a.Driver.State; }
        catch (Exception) { return DriverState.NotConnected; }
    }

    private static bool IsCanonicalAdmission(Attempt a, ReadOnlySpan<byte> body)
    {
        var peer = a.Protocol.Snapshot;
        if (peer.Phase == PeerPhase.AwaitingJoinedGame)
            return body.SequenceEqual(PeerCodec.JoinGame(a.GameCode));
        return peer.Phase == PeerPhase.Joined && peer.ClientId is int self
            && body.SequenceEqual(PeerCodec.SceneChange(a.GameCode, self));
    }

    private bool IsCanonicalWrite(Attempt a, PendingWrite write, TimeSpan now)
    {
        var peer = a.Protocol.Snapshot;
        if (write.Invalidated.IsCompleted || write.Round != peer.Round) return false;
        if (write.RequireNoPendingInbound && a.Inbound.Count != 0) return false;
        if (roomMap != null && write.Kind == AdmissionKind.Join && !PrivateLobbyOpen(true)) return false;
        if (roomMap != null && write.Kind is AdmissionKind.LocalName or AdmissionKind.LocalColor)
            return write.RequireNoPendingInbound && write.Delivery == DeliveryKind.Reliable &&
                PrivateCosmetic(a, write.Kind) is { } canonical && write.Body.AsSpan().SequenceEqual(canonical);
        if (write.Kind == AdmissionKind.SkeldStep)
            return IsCurrentActiveForWrite(a) && write.RequireNoPendingInbound
                && write.Delivery == DeliveryKind.Unreliable && write.Actor is ActorEpoch currentActor
                && write.Step is { } s
                && (write.Pair is { } stepPair
                    ? now < stepPair.Deadline && PairStepSubject(a, stepPair.View, stepPair.Ship, currentActor, s)
                        && MayStartPairStep(a, s) && PairHeading(a, s) == s.Heading
                    : a.StepOrigin == null && a.StepCommands == 0 && !s.Stopped && s.SettledSteps == null
                        && s.Heading == StepHeading.Left && s.ClearMask == 0 && s.InitialTasks == null
                        && write.ReadyActor is ActorEpoch beforeIntro && StepSubject(a, beforeIntro, currentActor, s))
                && write.Body.AsSpan().SequenceEqual(StepBody(a, s));
        if (write.Kind == AdmissionKind.LocalWalk)
            return IsCurrentActiveForWrite(a) && a.OperationPolicy == TransportOperationPolicy.Probe
                && a.WalkAttempts < 4 && write.RequireNoPendingInbound && write.Delivery == DeliveryKind.Unreliable
                && write.Actor is ActorEpoch walker && write.Walk is { } step && WalkMatches(a, walker, step, now)
                && write.Body.AsSpan().SequenceEqual(WalkBody(a, step));
        if (write.Kind == AdmissionKind.LocalReady)
            return IsCurrentActiveForWrite(a) && a.OperationPolicy.IsAdmissionProbe
                && a.GameCode == LanAdmissionProfile.GameCode && !a.LocalReadyAttempted
                && a.LocalNameAttempted && a.OwnLabelReply && a.LocalColorAttempted && a.OwnColorReply && !a.ColorRevoked
                && write.RequireNoPendingInbound && write.Delivery == DeliveryKind.Reliable
                && write.Actor is ActorEpoch ready && peer.Actor == ready
                && (write.Pair is { } pair ? PairReadyBody(a, pair, now) : a.Protocol.LocalReadyRequest(ready)) is { } readyBody
                && write.Body.AsSpan().SequenceEqual(readyBody);
        if (write.Kind == AdmissionKind.LocalColor)
            return IsCurrentActiveForWrite(a) && a.OperationPolicy.IsAdmissionProbe
                && a.LocalNameAttempted && a.OwnLabelReply && !a.LocalColorAttempted && !a.ColorRevoked
                && write.RequireNoPendingInbound && write.Delivery == DeliveryKind.Reliable
                && write.Actor is ActorEpoch colorActor && a.Protocol.LocalColorRequest(colorActor, LocalPriorGuests) is { } colorBody
                && write.Body.AsSpan().SequenceEqual(colorBody);
        if (write.Kind == AdmissionKind.LocalName)
            return IsCurrentActiveForWrite(a) && a.OperationPolicy.IsAdmissionProbe
                && !a.LocalNameAttempted && !a.PreexistingLabel && write.RequireNoPendingInbound
                && write.Delivery == DeliveryKind.Reliable && write.Actor is ActorEpoch nameActor
                && a.Protocol.LocalNameRequest(nameActor, LocalPriorGuests) is { } nameBody && write.Body.AsSpan().SequenceEqual(nameBody);
        if (a.OperationPolicy.ParticipantLifecycle && (!IsCurrentActiveForWrite(a)
            || a.Inbound.Count != 0
            || (write.Kind != AdmissionKind.ParticipantMovement && write.Delivery != DeliveryKind.Reliable)
            || (write.Kind == AdmissionKind.Join && a.ParticipantJoinAttempted))) return false;
        if (write.Assisted is { } assisted)
            return write.Kind == AdmissionKind.ParticipantMovement && write.RequireNoPendingInbound
                && write.Delivery == DeliveryKind.Unreliable && IsCurrentActiveForWrite(a)
                && ReferenceEquals(write.Bootstrap, assisted.Offer.Lease)
                && CanSendPrivate(a, assisted)
                && write.Body.AsSpan().SequenceEqual(PrivateBody(a, assisted));
        if (write.Kind == AdmissionKind.ParticipantMovement)
            return a.OperationPolicy.ParticipantLifecycle && write.Delivery == DeliveryKind.Unreliable
                && write.Movement is { } movement && MovementSampleFresh(movement.Binding, now)
                && write.Bootstrap is { } movementBootstrap
                && ReferenceEquals(movementBootstrap, movement.Binding.BootstrapLease)
                && ReferenceEquals(movementBootstrap, a.Protocol.ParticipantBootstrapEpoch)
                && a.Protocol.CanBufferParticipantMovement(movement);
        if (write.Kind == AdmissionKind.ParticipantReady)
            return (roomMap == null || PrivateReady(a)) &&
                write.Bootstrap is { } bootstrap && a.Protocol.CanBufferParticipantReady(bootstrap)
                && write.Body.AsSpan().SequenceEqual(PeerCodec.Ready(a.GameCode, peer.ClientId!.Value));
        if (write.Kind == AdmissionKind.Return)
            return !peer.Faulted && peer.Phase == PeerPhase.Ended && a.Inbound.Count == 0
                && write.Delivery == DeliveryKind.Reliable
                && write.Body.AsSpan().SequenceEqual(PeerCodec.JoinGame(a.GameCode));
        if (write.Kind == AdmissionKind.ReadyFixture)
            return a.Inbound.Count == 0 && write.Actor is ActorEpoch readyActor
                && write.Delivery == DeliveryKind.Reliable && a.Protocol.CanBufferReadyFixture(readyActor)
                && write.Body.AsSpan().SequenceEqual(PeerCodec.Ready(a.GameCode, peer.ClientId!.Value));
        if (write.Kind == AdmissionKind.TransformFixture)
            return a.Inbound.Count == 0 && write.Actor is ActorEpoch transformActor
                && write.Delivery == DeliveryKind.Unreliable && write.Transform is { } transform
                && a.Protocol.CanBufferOwnedTransformFixture(transformActor, transform.NetId, transform.X, transform.Y);
        return IsCanonicalAdmission(a, write.Body);
    }

    private static bool IsCurrentActiveForWrite(Attempt a) => !a.Terminal && a.Connected;

    private bool IsCurrentActive(Attempt a) => ReferenceEquals(current, a) && !a.Terminal;

    // Only connect or one send can be in its synchronous invocation prefix for this epoch.
    // The marker is cleared before awaiting and never flows into later asynchronous callbacks.
    private static bool IsCurrentInvocationThread(Attempt a) =>
        Volatile.Read(ref a.InvocationThreadId) == Environment.CurrentManagedThreadId;

    private bool LatchTerminalLocked(Attempt a, TransportOutcome reason)
    {
        if (!IsCurrentActive(a)) return false;
        a.Terminal = true;
        a.Connected = false;
        a.TerminalReason = reason;
        a.Inbound.Clear();
        a.Outbound.Clear();
        // A validated self removal already revoked IDs, bindings and protocol output. Preserve its
        // terminal diagnostics, while every other terminal path explicitly revokes the protocol.
        if (reason != TransportOutcome.ProtocolRemoved || a.Protocol.Snapshot.Phase != PeerPhase.Removed)
            a.Protocol.Disconnect();
        a.Driver.OnData = null;
        a.Driver.OnTerminal = null;
        a.ConnectResult.TrySetResult(new(a.Epoch, reason));
        a.Ended.TrySetResult(true);
        a.MovementOutputInvalidated.TrySetResult(true);
        if (a.ActiveObservers == 0) a.ObserversDrained.TrySetResult(true);
        return true;
    }

    private void Terminate(Attempt a, TransportOutcome reason)
    {
        bool admitted = false;
        bool cleanup = false;
        bool abortGrace = false;
        try
        {
            lock (sync)
            {
                if (!ReferenceEquals(current, a)) return;
                // Legitimate terminal callbacks are admitted before revocation, or while the
                // normal disconnect observer still owns the cancellation registration.
                if (!a.Terminal || (a.NormalDisconnect && !a.ObserversDrained.Task.IsCompleted))
                {
                    a.ActiveObservers++;
                    admitted = true;
                }
                abortGrace = a.Terminal && a.NormalDisconnect &&
                    reason != TransportOutcome.LocalDisconnected;
                if (abortGrace) a.AbortRequested = true;
                cleanup = LatchTerminalLocked(a, reason) && !IsCurrentInvocationThread(a);
            }
            // First logical reason remains final, but an abort must still interrupt pending courtesy.
            if (abortGrace && !IsCurrentInvocationThread(a)) RequestDriverDispose(a);
            if (cleanup) Cleanup(a);
        }
        finally { if (admitted) EndObserver(a); }
    }

    private void EndObserver(Attempt a)
    {
        lock (sync)
        {
            a.ActiveObservers--;
            if (a.Terminal && a.ActiveObservers == 0) a.ObserversDrained.TrySetResult(true);
        }
    }

    private void Cleanup(Attempt a)
    {
        // Defer only same-thread synchronous reentry; an external stop must not wait for the
        // admitted driver prefix. Its reserved observer still prevents premature completion.
        if (IsCurrentInvocationThread(a) || Interlocked.Exchange(ref a.Cleaned, 1) != 0) return;
        // Start the actual source stop policy before any scheduler/registration disposal can
        // block. Normal courtesy's finite source clock begins here; failures close first.
        if (a.NormalDisconnect)
        {
            if (a.AbortRequested) RequestDriverDispose(a);
            // Keep caller cancellation observable throughout courtesy. This operation owns the
            // pre-reserved observer slot even if an abort already suppressed its invocation.
            _ = ObserveDisconnectAsync(a);
        }
        else
        {
            RequestDriverDispose(a);
        }
        DisposeOwned(a, a.ConnectDeadline);
        DisposeOwned(a, a.Lifetime);
        DisposeOwned(a, a.Health);
        if (!a.NormalDisconnect) DisposeRegistration(a);
        _ = FinishCleanupAsync(a);
    }

    private static async Task FinishCleanupAsync(Attempt a)
    {
        try
        {
            // The source owns actual native/worker continuations. The controller additionally
            // owns its connect/send/disconnect observers, including their finally blocks.
            try { await a.Driver.Completion.ConfigureAwait(false); }
            catch (Exception error) { RecordCleanupError(a, error); }
            await a.DriverDisposeCompleted.Task.ConfigureAwait(false);
            await a.ObserversDrained.Task.ConfigureAwait(false);
            if (a.CleanupError is { } failure) a.Completion.TrySetException(failure);
            else a.Completion.TrySetResult(true);
        }
        catch (Exception error)
        {
            RecordCleanupError(a, error);
            a.Completion.TrySetException(error);
        }
    }

    private static void RecordCleanupError(Attempt a, Exception error) =>
        Interlocked.CompareExchange(ref a.CleanupError, error, null);

    private static void RequestDriverDispose(Attempt a)
    {
        if (Interlocked.Exchange(ref a.DisposeRequested, 1) != 0) return;
        try { a.Driver.Dispose(); }
        catch (Exception error) { RecordCleanupError(a, error); }
        finally { a.DriverDisposeCompleted.TrySetResult(true); }
    }

    private static void DisposeRegistration(Attempt a)
    {
        try { a.CancellationRegistration.Dispose(); }
        catch (Exception error) { RecordCleanupError(a, error); }
    }

    private static void DisposeOwned(Attempt a, IDisposable? resource)
    {
        try { resource?.Dispose(); }
        catch (Exception error) { RecordCleanupError(a, error); }
    }

    public void Dispose()
    {
        Attempt? a;
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            a = current;
            if (a is not null)
            {
                a.AbortRequested = true;
                LatchTerminalLocked(a, TransportOutcome.Disposed);
            }
        }
        if (a is not null)
        {
            // Explicit Dispose aborts even if normal Disconnect already revoked the epoch.
            if (!IsCurrentInvocationThread(a)) RequestDriverDispose(a);
            Cleanup(a);
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        Attempt? a;
        lock (sync) a = current;
        if (a is null) return ValueTask.CompletedTask;
        // Deliberately call in the owner's execution context: actual Hazel rejects callback
        // self-join after requesting stop. Internal callback cleanup never awaits this method.
        _ = a.Driver.StopAsync();
        return new ValueTask(a.Completion.Task);
    }
}
