using System.Diagnostics;
using EHR.LightweightPeer;
using EHR.LightweightTransport;
using EHR.LightweightTransport.Hazel;

namespace EHR.HeadlessRuntime;

/// <summary>
/// One independent transport lifetime, driven exclusively by received protocol messages.
/// Native and offline-injected composition share this state machine. No synthetic responses,
/// guessed client IDs, action ownership, host controls, or native compatibility claims.
/// </summary>
internal sealed partial class IndependentParticipant
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan BootstrapTimeout = TimeSpan.FromSeconds(10);
    private readonly object sync = new();
    private readonly SemaphoreSlim io = new(1, 1);
    private readonly string run, process, slot;
    private readonly string controllerInstance = Guid.NewGuid().ToString("D");
    private readonly ITransportClock clock;
    private readonly TransportController controller;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;
    private readonly Action<string, int, Dictionary<string, object?>> emit;
    private readonly CancellationTokenSource stop = new();
    private readonly int gameCode;
    private readonly Task pump;
    private readonly string helloLabel = "EHRParticipant";
    private readonly bool assisted;
    private BootstrapEpoch? readyReturnedEpoch;
    private Lifecycle? published;
    private string? localFailure;
    private bool stopped, finished, cleanupCompleted, cleanupFaulted;
    private long epoch, observationRevision;
    private ObservationKey? observationKey;
    private sealed record ObservationKey(bool Available, long Epoch, long Session, long Round,
        long SubjectGeneration, long ShipGeneration, long? Motion, long? Options, long? Tasks, long? Assignment, long? Traversal, long? Meeting);

    private sealed record Lifecycle(string State, long TransportEpoch, long SessionEpoch,
        long RoundSequence, bool Joined, bool SubjectBound, bool ReadyReturned, SubjectDto? Subject,
        string? Reason, bool CleanupCompleted, bool CleanupFaulted);

    internal static bool ValidateRequest(LanAdmissionRequest? request) => request is not null
        && request.EnableExperimental && request.PrivateTestConfirmed
        && LanAdmissionProbeRunner.TryCreateEndpoint(request, out _);

    // This constructor is the only native composition. Validation precedes driver/socket allocation.
    internal IndependentParticipant(string run, string process, string slot, LanAdmissionRequest request,
        Action<string, int, Dictionary<string, object?>> emit, int? privateHostPid = null, int privateSlot = 0)
        : this(run, process, slot, new ParticipantClock(), NativeFactory(request),
            LanAdmissionProfile.GameCode, emit, privateRequest: privateHostPid.HasValue ? request : null,
            privateHostPid: privateHostPid, privateSlot: privateSlot) { }

    private static Func<ITransportDriver> NativeFactory(LanAdmissionRequest request)
    {
        if (!ValidateRequest(request)) throw new ArgumentException("Independent participant request refused.");
        return () => DisabledHazelTransport.CreateForIndependentParticipant(request);
    }

    // An explicit dependency-injection seam, not the replay runtime or a source of admission proof.
    internal IndependentParticipant(string run, string process, string slot, ITransportClock clock,
        Func<ITransportDriver> factory, int gameCode, Action<string, int, Dictionary<string, object?>> emit,
        Func<TimeSpan, CancellationToken, Task>? delay = null, LanAdmissionRequest? privateRequest = null,
        int? privateHostPid = null, int privateSlot = 0)
    {
        if (!Guid.TryParseExact(run, "D", out _) || !Guid.TryParseExact(process, "D", out _)
            || string.IsNullOrEmpty(slot) || slot.Length > 32
            || slot.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_' && c != '-'))
            throw new ArgumentException("Invalid participant identity envelope.");
        this.run = run; this.process = process; this.slot = slot;
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.gameCode = gameCode;
        this.emit = emit ?? throw new ArgumentNullException(nameof(emit));
        this.delay = delay ?? Task.Delay;
        controller = new TransportController(clock, factory,
            observationMode: OfflineObservationMode.Ehr803OwnPrimaryRole,
            taskCatalogue: privateHostPid.HasValue ? OfflineTaskCatalogueProfile.ImpostorPc19Skeld
                : OfflineTaskCatalogueProfile.None,
            infoBindingProfile: OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation,
            bootstrapProfile: ParticipantBootstrapProfile.Pc19SkeldStrict,
            operationPolicy: TransportOperationPolicy.ParticipantRuntime);
        if (privateHostPid is int pid)
        {
            helloLabel = controller.EnablePrivateRoom(privateRequest ?? throw new ArgumentException(),
                Guid.Parse(run), pid, privateSlot);
            assisted = true;
        }
        pump = RunAsync();
    }

    internal Task Completion => pump;
    internal OfflineOwnSubjectObservation? Subject => controller.ParticipantContext?.Subject;

    private async Task RunAsync()
    {
        BootstrapEpoch? queuedReady = null;
        try
        {
            Publish(0, "connecting");
            // Fixed non-personal labels. No account credentials, native-client identity or files.
            var hello = HazelEnvelopeCodec.HelloBody(new(helloLabel, "EHRHeadless", 0, 1, 0));
            var connected = await controller.ConnectAsync(gameCode, hello, stop.Token).ConfigureAwait(false);
            epoch = connected.Epoch;
            if (connected.Outcome != TransportOutcome.TransportConnected) return;
            Publish(0, "transport_connected");
            PeerPhase? lastPhase = null;
            var phaseExpires = clock.Now + BootstrapTimeout;
            while (!stop.IsCancellationRequested)
            {
                await io.WaitAsync(stop.Token).ConfigureAwait(false);
                try
                {
                // Consume bounded whole transactional messages before any identity/Ready/send decision.
                for (int i = 0; i < TransportLimits.MaxInboundMessages && controller.ProcessOneInbound(epoch); i++) { }
                var snapshot = controller.Snapshot;
                if (snapshot.Terminal) break;
                var context = controller.ParticipantContext;
                if (context is null)
                {
                    Publish(0); // Pending earlier input hides identity and all milestones.
                    await delay(PollInterval, stop.Token).ConfigureAwait(false);
                    continue;
                }
                // A drained/invalidation-cleared queue cannot transfer a Ready receipt to a
                // later Join/Scene/Return send, even if a structurally similar lease reappears.
                if (queuedReady is not null && (snapshot.OutboundCount == 0
                    || !ReferenceEquals(queuedReady, context.BootstrapEpoch))) queuedReady = null;
                var peer = context.Snapshot;
                if (peer.Phase != lastPhase)
                {
                    lastPhase = peer.Phase;
                    phaseExpires = clock.Now + BootstrapTimeout;
                }
                // A host assignment cannot turn this independent participant into a virtual host.
                if (peer.ClientId is not null && peer.ClientId == peer.HostId)
                { Fail("host_assignment_unsupported"); break; }
                lock (sync)
                {
                    if (readyReturnedEpoch is not null && (peer.Round != readyReturnedEpoch.Round
                        || peer.Phase is PeerPhase.Ended or PeerPhase.AwaitingReturn or PeerPhase.WaitingForHost))
                        readyReturnedEpoch = null;
                    // Ready is single-attempt per round; a new lease is not permission to retry it.
                    if (peer.Phase == PeerPhase.StartNotified && context.ReadyAttempted && readyReturnedEpoch is not null
                        && !ReferenceEquals(context.BootstrapEpoch, readyReturnedEpoch))
                        localFailure = "bootstrap_rebound_after_ready";
                }
                if (localFailure is not null) { controller.Dispose(); break; }
                bool incomplete = peer.Phase is PeerPhase.AwaitingJoinedGame or PeerPhase.Joined or PeerPhase.AwaitingReturn
                    || (peer.Phase == PeerPhase.StartNotified && !ReadyReturned(context));
                // SceneBuffered/WaitingForHost are legitimate lobby waits, not missing bootstrap.
                if (incomplete && clock.Now >= phaseExpires)
                { Fail("lifecycle_timeout"); break; }
                if (assisted) controller.RefreshPrivateRoom(epoch);
                Publish(0);

                if (peer.Phase == PeerPhase.AwaitingJoinedGame)
                    controller.TryQueueParticipantJoin(epoch);
                else if (peer.Phase == PeerPhase.Joined)
                    controller.TryQueueParticipantScene(epoch, peer.Round);
                else if (peer.Phase == PeerPhase.Ended)
                    controller.TryQueueReturnToLobby(epoch, peer.Round);

                context = controller.ParticipantContext;
                if (context?.BootstrapEpoch is { } lease && !context.ReadyAttempted
                    && controller.TryQueueParticipantReady(epoch, lease)) queuedReady = lease;
                var receipt = await controller.FlushOneAsync(epoch).ConfigureAwait(false);
                if (assisted && peer.Phase == PeerPhase.AwaitingJoinedGame &&
                    receipt.Outcome == WriteOutcome.RejectedState)
                { Fail("private_join_revoked"); break; }
                // This receipt belongs to the queued original lease. It is NOT an ACK, Ready state,
                // authenticated host permission, native actor binding, or successful game admission.
                if (receipt.Outcome == WriteOutcome.AttemptReturned && queuedReady is not null)
                {
                    lock (sync) readyReturnedEpoch = queuedReady;
                }
                if (receipt.Outcome is not (WriteOutcome.RateLimited or WriteOutcome.Busy)) queuedReady = null;
                Publish(0);
                }
                finally { io.Release(); }
                await delay(PollInterval, stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception) { lock (sync) localFailure ??= "runtime_failure"; }
        finally
        {
            lock (sync) finished = true;
            try { controller.ReleasePrivateRoom(); }
            catch { lock (sync) localFailure ??= "runtime_failure"; }
            controller.Dispose();
            PublishSafely();
            try
            {
                // Do not use cancellation/deadline as proof that a source operation has drained.
                await controller.Completion.ConfigureAwait(false);
                lock (sync)
                {
                    cleanupCompleted = controller.CleanupSnapshot.CompletionSucceeded;
                    cleanupFaulted = controller.CleanupSnapshot.CompletionFaulted;
                }
            }
            catch (Exception) { lock (sync) cleanupFaulted = true; }
            PublishSafely();
        }
    }

    private void Fail(string reason)
    {
        lock (sync) localFailure = reason;
        controller.Dispose();
    }

    private bool ReadyReturned(AtomicParticipantContext context)
    {
        lock (sync) return readyReturnedEpoch is not null
            && ReferenceEquals(readyReturnedEpoch, context.BootstrapEpoch) && context.ReadyAttempted;
    }

    private void PublishSafely()
    {
        try { Publish(0); }
        catch (Exception) { /* A broken IPC sink cannot bypass source drain. */ }
    }

    private void Publish(int request, string? initialState = null)
    {
        lock (sync)
        {
            var context = controller.ParticipantContext;
            var snapshot = controller.Snapshot;
            // A later controller read may already see a pending callback/terminal fence.
            // Never combine the older atomic subject with that newer transport state.
            if (context is not null && (snapshot.Terminal || snapshot.InboundCount != 0
                || snapshot.Epoch != context.TransportEpoch)) context = null;
            var peer = context?.Snapshot;
            var subject = context?.Subject;
            bool terminal = stopped || finished || localFailure is not null || snapshot.Terminal && epoch != 0;
            bool ready = !terminal && context is not null && ReadyReturned(context);
            string state = terminal ? "terminal" : initialState ?? (peer?.Phase switch
            {
                PeerPhase.AwaitingJoinedGame => "transport_connected",
                PeerPhase.Joined => "joined",
                PeerPhase.SceneBuffered => "lobby_waiting",
                PeerPhase.StartNotified when ready => "ready_attempt_returned",
                PeerPhase.StartNotified when subject is not null => "subject_bound",
                PeerPhase.StartNotified => "awaiting_bootstrap",
                PeerPhase.Ended => "ended",
                PeerPhase.AwaitingReturn => "returning",
                PeerPhase.WaitingForHost => "waiting_for_host",
                _ => "unavailable"
            });
            // Only the atomic context may expose current identity; historical terminal snapshots do not.
            var dto = !terminal && subject is not null
                ? new SubjectDto(subject.PlayerId, subject.ClientId, subject.ControlNetId,
                    subject.TransformNetId, subject.InfoNetId) : null;
            var status = new Lifecycle(state, snapshot.Epoch, peer?.Epoch.Value ?? 0,
                peer?.RoundSequence ?? 0, !terminal && peer?.AdmissionAvailable == true,
                dto is not null, ready, dto, localFailure ?? (terminal ? snapshot.TerminalReason?.ToString() : null),
                cleanupCompleted, cleanupFaulted);
            if (request != 0 || status != published)
            {
                published = status;
                emit("participant_lifecycle", request, new()
            {
                ["run_id"] = run, ["sidecar_instance_id"] = process, ["controller_instance_id"] = controllerInstance,
                ["slot"] = slot, ["state"] = status.State, ["transport_epoch"] = status.TransportEpoch,
                ["session_epoch"] = status.SessionEpoch, ["round_sequence"] = status.RoundSequence,
                ["joined_observed"] = status.Joined, ["subject_bound"] = status.SubjectBound,
                ["subject"] = status.Subject, ["ready_attempt_returned"] = status.ReadyReturned,
                ["gameplay_enabled"] = false, ["live_compatibility_verified"] = false,
                ["action_ownership_available"] = false, ["reason"] = status.Reason,
                ["cleanup_completed"] = status.CleanupCompleted, ["cleanup_faulted"] = status.CleanupFaulted
                });
            }
            PublishObservation(request, !terminal && ready ? context : null, snapshot.Epoch);
        }
    }

    // Same current atomic context as lifecycle publication. Receive evidence remains strictly
    // separate from gameplay ownership, policy permissions, native HUD or task puzzle authority.
    private void PublishObservation(int request, AtomicParticipantContext? context, long transportEpoch)
    {
        var subject = context?.Subject;
        var ship = context?.BootstrapReceipt;
        bool available = subject is not null && ship is not null;
        if (!available) { subject = null; ship = null; }
        var key = new ObservationKey(available, transportEpoch, subject?.Subject.Round.Session.Value ?? 0,
            subject?.Subject.Round.Sequence ?? 0, subject?.Subject.Generation ?? 0, ship?.Generation ?? 0,
            subject?.Motion?.Revision, subject?.GeneralOptions?.DeliveryOrdinal,
            subject?.Tasks?.DeliveryOrdinal, subject?.TaskAssignment?.AssignmentSequence, subject?.Traversal.Revision, subject?.Meeting.Revision);
        if (request == 0 && key == observationKey) return;
        observationKey = key;
        var dto = subject is null ? null : new SubjectDto(subject.PlayerId, subject.ClientId,
            subject.ControlNetId, subject.TransformNetId, subject.InfoNetId);
        var motion = subject?.Motion is { ReceivedAtMilliseconds: long receivedAt } sample
            ? new MotionDto(sample.Sequence, sample.QuantizedX, sample.QuantizedY, sample.X, sample.Y,
                sample.Revision, receivedAt, Math.Max(0, checked((long)clock.Now.TotalMilliseconds) - receivedAt),
                sample.Kind == OfflineMotionObservationKind.SnapTo ? "snap_to" : "transform_data") : null;
        var options = subject?.GeneralOptions is { } general
            ? new GeneralOptionsDto(general.RoleId, general.Dead, general.DeathReason,
                general.KillCooldown, general.RawSpeed, general.DeliveryOrdinal) : null;
        object? assignment = subject?.TaskAssignment is { } tasks ? new
        {
            assignment_sequence = tasks.AssignmentSequence, delivery_ordinal = tasks.DeliveryOrdinal,
            entries = tasks.Entries.Select(t => new { task_id = t.TaskId, map_task_index = t.MapTaskIndex }).ToArray()
        } : null;
        object? progress = subject?.Tasks is { } receivedTasks ? new
        {
            entries = receivedTasks.Entries.Select(t => new { task_id = t.TaskId, complete = t.Complete }).ToArray()
        } : null;
        object? traversal = subject is null ? null : new
        {
            revision = subject.Traversal.Revision, in_vent = (bool?)null, on_ladder = (bool?)null,
            vent = subject.Traversal.Vent is { } vent ? new
            {
                kind = vent.Kind switch
                {
                    OfflineOwnVentEventKind.EnterReceived => "enter_received",
                    OfflineOwnVentEventKind.ExitReceived => "exit_received",
                    _ => "boot_received"
                },
                vent_id = vent.VentId, delivery_ordinal = vent.DeliveryOrdinal,
                received_at_ms = vent.ReceivedAtMilliseconds
            } : null,
            ladder = subject.Traversal.Ladder is { } ladder ? new
            {
                ladder_id = ladder.LadderId, sequence_id = ladder.SequenceId,
                delivery_ordinal = ladder.DeliveryOrdinal, received_at_ms = ladder.ReceivedAtMilliseconds
            } : null,
            observation_only = true, ordinary_mobility_available = false
        };
        object? meeting = subject is null ? null : new
        {
            kind = subject.Meeting.Kind switch
            {
                OfflineMeetingReceiptKind.Unknown => "unknown", OfflineMeetingReceiptKind.StartReceived => "start_received",
                OfflineMeetingReceiptKind.SpawnReceived => "spawn_received", OfflineMeetingReceiptKind.VotingCompleteReceived => "voting_complete_received",
                OfflineMeetingReceiptKind.CloseReceived => "close_received", OfflineMeetingReceiptKind.DespawnReceived => "despawn_received",
                _ => throw new InvalidOperationException("Unsupported meeting receipt kind.")
            },
            meeting_net_id = subject.Meeting.MeetingNetId, revision = subject.Meeting.Revision,
            received_at_ms = subject.Meeting.ReceivedAtMilliseconds, in_meeting = (bool?)null,
            observation_only = true, ordinary_mobility_available = false
        };
        emit("participant_observation", 0, new()
        {
            ["run_id"] = run, ["sidecar_instance_id"] = process, ["controller_instance_id"] = controllerInstance,
            ["slot"] = slot, ["transport_epoch"] = transportEpoch, ["session_epoch"] = key.Session,
            ["round_sequence"] = key.Round, ["subject_generation"] = key.SubjectGeneration,
            ["ship_generation"] = key.ShipGeneration, ["observation_revision"] = checked(++observationRevision),
            ["available"] = available, ["subject"] = dto, ["motion"] = motion, ["general_options"] = options,
            ["task_assignment"] = assignment, ["task_progress"] = progress, ["traversal"] = traversal, ["meeting"] = meeting,
            ["observation_only"] = true, ["action_ownership_available"] = false
        });
    }

    internal void Snapshot(int request) => Publish(request);

    internal async Task<bool> StopAsync()
    {
        lock (sync)
        {
            if (!stopped)
            {
                stopped = true;
                var current = controller.Snapshot;
                if (!current.Terminal) controller.Disconnect(current.Epoch);
                stop.Cancel();
            }
        }
        await pump.ConfigureAwait(false);
        lock (sync) return cleanupCompleted && !cleanupFaulted;
    }
}

/// <summary>Real monotonic time for production lifecycle deadlines; never advanced by the pump.</summary>
internal sealed class ParticipantClock : ITransportClock
{
    private readonly long origin = Stopwatch.GetTimestamp();
    public TimeSpan Now => Stopwatch.GetElapsedTime(origin);
    public IDisposable Schedule(TimeSpan delay, Action callback) => new Alarm(delay, callback);

    private sealed class Alarm : IDisposable
    {
        private Action? callback;
        private readonly Timer timer;
        internal Alarm(TimeSpan delay, Action callback)
        {
            if (delay < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(delay));
            this.callback = callback ?? throw new ArgumentNullException(nameof(callback));
            timer = new Timer(_ => Fire(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            timer.Change(delay, Timeout.InfiniteTimeSpan);
        }
        private void Fire()
        {
            var action = Interlocked.Exchange(ref callback, null);
            try { action?.Invoke(); }
            finally { timer.Dispose(); }
        }
        public void Dispose() { Interlocked.Exchange(ref callback, null); timer.Dispose(); }
    }
}
