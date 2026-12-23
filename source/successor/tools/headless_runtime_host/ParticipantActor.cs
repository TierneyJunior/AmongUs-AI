using System.Diagnostics;
using System.Net;
using System.Text.Json;
using EHR.LightweightPeer;
using EHR.LightweightTransport;
using EHR.LightweightTransport.Hazel;
using Impostor.Hazel.Udp;

namespace EHR.HeadlessRuntime;

internal sealed record ProposalContext(string run_id, string slot, string sidecar_instance_id,
    string controller_instance_id, long transport_epoch, long session_epoch, long round_sequence,
    long subject_generation, long ship_generation, long observation_revision, int policy_revision);
internal sealed record SubjectDto(byte player_id, int client_id, uint control_net_id, uint transform_net_id, uint info_net_id);
internal sealed record MotionDto(ushort sequence, ushort quantized_x, ushort quantized_y,
    float x, float y, long revision, long received_at_ms, long sample_age_ms, string kind);
internal sealed record GeneralOptionsDto(int role_id, bool dead, int death_reason,
    float kill_cooldown, float raw_speed, long revision);
internal sealed record Observation(ProposalContext Context, string Reference, SubjectDto Subject, long? MotionRevision, long? OptionsRevision, TimeSpan At, long WallAt);

/// <summary>One actual source/controller/reducer owner. No model waits, sockets or arbitrary wire output.</summary>
internal sealed class ParticipantActor
{
    private readonly object sync = new();
    private readonly string run, process, slot;
    private readonly string controllerInstance = Guid.NewGuid().ToString("D");
    private readonly CancellationTokenSource stop = new();
    private readonly ReplayClock clock = new();
    private readonly ReplayDatagrams datagrams;
    private readonly UdpClientConnection source;
    private readonly TransportController controller;
    private readonly Action<string,int,Dictionary<string,object?>> emit;
    private readonly Task pump;
    private Task? capturedCompletion;
    private long epoch, revision;
    private bool initialJoinQueued, stopped, readyReturned, available;
    private BootstrapEpoch? readyReturnedEpoch, queuedReadyEpoch;
    private Observation? current;
    private bool holdReplayPublication;
    internal long? ReceivedMotionRevision => controller.ParticipantContext?.Subject?.Motion?.Revision;
    internal void HoldReplayPublication(bool hold) { lock(sync) holdReplayPublication=hold; }
    public string Slot => slot;
    public bool DrainSucceeded { get; private set; }
    public int SendCount => datagrams.ApplicationSends;
    public int ReadyCount => datagrams.ReadySends;
    public bool SourceTasksCompleted => source.OwnedTasksCompleted;
    public bool PostReadyAssignmentObserved => controller.ParticipantContext?.Subject is { Subject.Generation: >0, TaskAssignment: not null };
    public long TransportEpoch => controller.Snapshot.Epoch;
    public long RoundSequence => controller.Snapshot.Protocol?.RoundSequence ?? 0;
    public bool Terminal => controller.Snapshot.Terminal;
    public bool OwnedProjectionAbsent => controller.Snapshot.Protocol is not { OwnedPlayerNetId: not null };

    public ParticipantActor(string run, string process, string slot, int self, byte player,
        string scenario, Action<string,int,Dictionary<string,object?>> emit)
    {
        this.run=run; this.process=process; this.slot=slot; this.emit=emit;
        datagrams = new ReplayDatagrams(self,player,scenario);
        source = new UdpClientConnection(new IPEndPoint(IPAddress.Loopback,1),new ReplayReaders(),datagrams,clock,
            new ClientIngressLimits(64,1206));
        source.KeepAliveInterval=Timeout.Infinite;
        controller = new TransportController(clock,()=>DisabledHazelTransport.CreateForOfflineTests(source),
            observationMode:OfflineObservationMode.Ehr803OwnPrimaryRole,
            infoBindingProfile:OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation,
            bootstrapProfile:ParticipantBootstrapProfile.Pc19SkeldStrict,
            operationPolicy:TransportOperationPolicy.ParticipantRuntime);
        pump = Pump();
    }

    private async Task Pump()
    {
        try
        {
            var hello=HazelEnvelopeCodec.HelloBody(new("EHRReplay","EHRHeadless",0,1,0));
            var connected=await controller.ConnectAsync(ReplayWire.Code,hello,stop.Token);
            epoch=connected.Epoch;
            if(epoch == 0 || connected.Outcome!=TransportOutcome.TransportConnected) return;
            capturedCompletion=controller.GetCompletion(epoch);
            var lastPhase=PeerPhase.AwaitingJoinedGame;
            var bootstrapExpires=clock.Now+TimeSpan.FromSeconds(10);
            while(!stop.IsCancellationRequested)
            {
                clock.Advance(5);
                for(int i=0;i<8 && controller.ProcessOneInbound(epoch);i++) {}
                var snapshot=controller.Snapshot;
                if(snapshot.Terminal) break;
                var peer=snapshot.Protocol!;
                if(peer.Phase!=lastPhase)
                { lastPhase=peer.Phase; bootstrapExpires=clock.Now+TimeSpan.FromSeconds(10); }
                var deadlineContext=controller.ParticipantContext;
                if(clock.Now>=bootstrapExpires && deadlineContext is not null
                    && (deadlineContext.BootstrapEpoch is null || !ReferenceEquals(deadlineContext.BootstrapEpoch,readyReturnedEpoch)))
                { controller.Dispose(); break; }
                if(!initialJoinQueued)
                    initialJoinQueued=controller.TryQueueParticipantJoin(epoch);
                else if(peer.Phase==PeerPhase.Joined)
                    controller.TryQueueParticipantScene(epoch,peer.Round);
                else if(peer.Phase==PeerPhase.Ended)
                {
                    Invalidate();
                    controller.TryQueueReturnToLobby(epoch,peer.Round);
                }
                var bootstrap=controller.ParticipantContext;
                if(bootstrap?.BootstrapEpoch is { } lease && !bootstrap.ReadyAttempted
                    && controller.TryQueueParticipantReady(epoch,lease)) queuedReadyEpoch=lease;
                var receipt=await controller.FlushOneAsync(epoch);
                // This is a local send-return milestone. Never expose ACK/gameplay readiness.
                if(receipt.Outcome==WriteOutcome.AttemptReturned && queuedReadyEpoch is not null)
                { readyReturned=true; readyReturnedEpoch=queuedReadyEpoch; }
                if(receipt.Outcome is not (WriteOutcome.RateLimited or WriteOutcome.Busy)) queuedReadyEpoch=null;
                var candidate=controller.ParticipantContext;
                if(candidate?.Subject is { } subject && candidate.BootstrapReceipt is { } ship
                    && readyReturned && ReferenceEquals(readyReturnedEpoch,candidate.BootstrapEpoch))
                {
                    lock(sync)
                    {
                        if(!holdReplayPublication && (current is null || !SameIdentity(current.Context,candidate)
                            || current.MotionRevision!=subject.Motion?.Revision
                            || current.OptionsRevision!=subject.GeneralOptions?.DeliveryOrdinal)) Publish(candidate,0);
                    }
                }
                else Invalidate();
                await Task.Delay(5,stop.Token);
            }
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested) {}
        catch(Exception) { emit("error",0,new(){{"code","runtime-error"}}); }
        finally { controller.Dispose(); Invalidate(); }
    }
    private bool SameIdentity(ProposalContext context, AtomicParticipantContext value) =>
        value.Subject is { } subject && value.BootstrapReceipt is { } ship
        && context.transport_epoch==value.TransportEpoch && context.session_epoch==subject.Subject.Round.Session.Value
        && context.round_sequence==subject.Subject.Round.Sequence && context.subject_generation==subject.Subject.Generation
        && context.ship_generation==ship.Generation;
    private void Publish(AtomicParticipantContext value,int request)
    {
        var subject=value.Subject!;
        var ship=value.BootstrapReceipt!;
        var context=new ProposalContext(run,slot,process,controllerInstance,value.TransportEpoch,
            subject.Subject.Round.Session.Value,subject.Subject.Round.Sequence,subject.Subject.Generation,ship.Generation,checked(++revision),1);
        var dto=new SubjectDto(subject.PlayerId,subject.ClientId,subject.ControlNetId,subject.TransformNetId,subject.InfoNetId);
        var motion=subject.Motion is { ReceivedAtMilliseconds: long receivedAt } sample
            ? new MotionDto(sample.Sequence,sample.QuantizedX,sample.QuantizedY,sample.X,sample.Y,
                sample.Revision,receivedAt,Math.Max(0,checked((long)clock.Now.TotalMilliseconds)-receivedAt),
                sample.Kind==OfflineMotionObservationKind.SnapTo ? "snap_to" : "transform_data") : null;
        var options=subject.GeneralOptions is { } general
            ? new GeneralOptionsDto(general.RoleId,general.Dead,general.DeathReason,
                general.KillCooldown,general.RawSpeed,general.DeliveryOrdinal) : null;
        current=new(context,Guid.NewGuid().ToString("D"),dto,subject.Motion?.Revision,
            subject.GeneralOptions?.DeliveryOrdinal,clock.Now,Stopwatch.GetTimestamp()); available=true;
        emit("observation",request,new(){{"context",context},{"observation_ref",current.Reference},
            {"subject",dto},{"motion",motion},{"general_options",options},{"allowed_choices",new[]{"wait"}}});
    }
    private void Invalidate()
    {
        lock(sync)
        {
            current=null;
            if(!available)return;
            available=false;
            emit("unavailable",0,new(){{"slot",slot}});
        }
    }
    public void Snapshot(int request)
    {
        lock(sync)
        {
            var value=controller.ParticipantContext;
            if(!stopped && current is not null && value is not null && SameIdentity(current.Context,value)) Publish(value,request);
            else emit("unavailable",request,new(){{"slot",slot}});
        }
    }
    public string Propose(ProposalContext context,string reference,string choice)
    {
        lock(sync)
        {
            var value=controller.ParticipantContext;
            if(stopped || current is null || value is null || !SameIdentity(context,value)
                || current.Context!=context || current.Reference!=reference || choice!="wait"
                || current.MotionRevision!=value.Subject?.Motion?.Revision
                || current.OptionsRevision!=value.Subject?.GeneralOptions?.DeliveryOrdinal
                || clock.Now-current.At>=TimeSpan.FromSeconds(2)
                || Stopwatch.GetElapsedTime(current.WallAt)>=TimeSpan.FromSeconds(2)) return "stale";
            // Wait consumes the exact original proposal without touching a transport method.
            current=null; available=false;
            return "accepted";
        }
    }
    public void ReplayRound()
    {
        lock(sync)
        {
            if(stopped || controller.Snapshot.Protocol?.Phase!=PeerPhase.StartNotified) throw new InvalidOperationException("Round unavailable.");
            Invalidate(); datagrams.EndRound();
        }
    }
    public void Advance(int delta) { if(!stopped) clock.Advance(delta); }
    internal void ReceiveReplay(byte[] body) => datagrams.OfferBody(body);
    internal Task HoldReceiveAsync() => datagrams.HoldReceiveAsync();
    internal void ReleaseReceive() => datagrams.ReleaseReceive.TrySetResult(true);
    public async Task<bool> StopAsync()
    {
        lock(sync)
        {
            stopped=true; Invalidate(); stop.Cancel();
            controller.Dispose();
            capturedCompletion ??= controller.Completion;
        }
        try
        {
            await pump;
            await capturedCompletion;
            await source.Completion;
            DrainSucceeded=source.OwnedTasksCompleted && controller.CleanupSnapshot.CompletionSucceeded
                && !controller.CleanupSnapshot.CompletionFaulted;
            return DrainSucceeded;
        }
        catch(Exception) { return false; }
    }
}
