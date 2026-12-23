using EHR.LightweightPeer;
using EHR.LightweightTransport;

namespace EHR.HeadlessRuntime;

internal sealed record ParticipantMovementRequest(string ControllerInstance, long TransportEpoch,
    long SessionEpoch, long RoundSequence, long SubjectGeneration, long ShipGeneration,
    long ObservationRevision, string? PermissionEpoch, ParticipantMovementInput Input);

internal sealed partial class IndependentParticipant
{
    private static readonly ParticipantMovementMissingPredicate[] NativeMovementUnknowns =
    [ParticipantMovementMissingPredicate.native_initialization, ParticipantMovementMissingPredicate.ordinary_mobility,
     ParticipantMovementMissingPredicate.meeting_inactive, ParticipantMovementMissingPredicate.vent_inactive,
     ParticipantMovementMissingPredicate.physics_speed, ParticipantMovementMissingPredicate.collision_geometry];

    internal void MovementCapability(int request)
    {
        lock (sync)
        {
            Publish(0);
            var assessment = controller.AssessParticipantMovement(epoch, new ParticipantMovementInput(0f, 0f, 1));
            var context = controller.ParticipantContext;
            var missing = assessment?.MissingPredicates.ToHashSet() ?? NativeMovementUnknowns.ToHashSet();
            if (assessment?.Binding is null) missing.Add(ParticipantMovementMissingPredicate.own_control_binding);
            if (context is null || !ReadyReturned(context)) missing.Add(ParticipantMovementMissingPredicate.original_bootstrap);
            if (assessment?.Binding is null) missing.Add(ParticipantMovementMissingPredicate.fresh_motion);
            var key = observationKey;
            var fields = new Dictionary<string, object?>
            {
                ["slot"] = slot, ["controller_instance_id"] = controllerInstance,
                ["transport_epoch"] = controller.Snapshot.Epoch, ["session_epoch"] = key?.Session ?? 0,
                ["round_sequence"] = key?.Round ?? 0, ["subject_generation"] = key?.SubjectGeneration ?? 0,
                ["ship_generation"] = key?.ShipGeneration ?? 0, ["observation_revision"] = observationRevision,
                ["control_binding_observed"] = assessment?.Binding is not null,
                // Default v2 has no native motion permission.
                ["available"] = false, ["permission_epoch"] = null, ["valid_for_ms"] = 0,
                ["missing_predicates"] = missing.OrderBy(x => (int)x).Select(x => x.ToString()).ToArray()
            };
            if (assisted && !finished && !stopped && localFailure == null &&
                key is { Available: true } && context?.Subject is { } self &&
                MatchesMovementObservation(new(controllerInstance, key.Epoch, key.Session, key.Round,
                    key.SubjectGeneration, key.ShipGeneration, observationRevision, null, new(0, 0, 1)), context)
                && controller.OfferPrivateMovement(epoch, readyReturnedEpoch!, self.Subject) is { } offer)
            {
                var pose = offer.Origin;
                long remaining = 150 - (Environment.TickCount64 - pose.Tick);
                if (remaining is > 0 and <= 150)
                {
                    fields["available"] = fields["control_binding_observed"] = true;
                    fields["missing_predicates"] = Array.Empty<string>();
                    fields["permission_epoch"] = offer.Permission;
                    fields["valid_for_ms"] = remaining;
                    fields["speed"] = pose.Speed;
                    fields["x"] = pose.X;
                    fields["y"] = pose.Y;
                    fields["sequence"] = pose.Sequence;
                    fields["clear_axes"] = pose.ClearAxes;
                    fields["routes"] = LocalSkeldRoute.ForGuest(pose, self.TaskAssignment);
                }
            }
            emit("movement_capability", request, fields);
        }
    }

    private bool MatchesMovementObservation(ParticipantMovementRequest request, AtomicParticipantContext? context)
    {
        if (context?.Subject is not { } subject || context.BootstrapReceipt is not { } ship
            || observationKey is not { Available: true } key || !ReadyReturned(context)
            || request.ControllerInstance != controllerInstance || request.ObservationRevision != observationRevision
            || request.TransportEpoch != context.TransportEpoch
            || request.SessionEpoch != subject.Subject.Round.Session.Value
            || request.RoundSequence != subject.Subject.Round.Sequence
            || request.SubjectGeneration != subject.Subject.Generation || request.ShipGeneration != ship.Generation)
            return false;
        var currentKey = new ObservationKey(true, context.TransportEpoch, subject.Subject.Round.Session.Value,
            subject.Subject.Round.Sequence, subject.Subject.Generation, ship.Generation,
            subject.Motion?.Revision, subject.GeneralOptions?.DeliveryOrdinal,
            subject.Tasks?.DeliveryOrdinal, subject.TaskAssignment?.AssignmentSequence, subject.Traversal.Revision, subject.Meeting.Revision);
        return key == currentKey;
    }

    internal async Task<Dictionary<string, object?>> ProposeMovementAsync(ParticipantMovementRequest request)
    {
        string action = Guid.NewGuid().ToString("D");
        Dictionary<string, object?> Result(string status, string reason) => new()
        {
            ["slot"] = slot, ["status"] = status, ["reason"] = reason, ["action_id"] = action,
            ["delivery_confirmed"] = false, ["acknowledged"] = false, ["gameplay_effect_confirmed"] = false
        };
        // No unbounded command queue or interference with lifecycle sends. Busy is not admission.
        // The assisted pump may still be finishing its read. One pending command per
        // guest can wait briefly, with all proof checked again after taking the lock.
        if (!(assisted ? await io.WaitAsync(25).ConfigureAwait(false) : io.Wait(0)))
            return Result("refused", "runtime_unavailable");
        try
        {
            ParticipantMovementQueueReceipt queued;
            lock (sync)
            {
                if (stopped || finished || localFailure is not null || controller.Snapshot.Terminal)
                    return Result("refused", "runtime_unavailable");
                var context = controller.ParticipantContext;
                if (!MatchesMovementObservation(request, context)) return Result("stale", "stale_observation");
                // The typed controller evaluates genuine source-derived control binding and all
                // missing predicates. A null/fabricated permission string never grants authority.
                queued = controller.TryQueueParticipantMovement(epoch, readyReturnedEpoch!, request.Input, request.PermissionEpoch);
                if (queued.Outcome == ParticipantMovementQueueOutcome.Unavailable)
                    return Result("refused", "movement_permission_unavailable");
                if (queued.Outcome != ParticipantMovementQueueOutcome.Queued)
                    return Result("stale", "stale_observation");
            }
            // The controller rechecks identity, original lease, motion age, sequence and deadline at
            // invocation. No arbitrary packet/destination or fixture-output method is called here.
            var receipt = await controller.FlushOneAsync(epoch).ConfigureAwait(false);
            if (receipt.Outcome == WriteOutcome.AttemptReturned) return Result("attempt_returned", "attempt_returned");
            if (receipt.Outcome == WriteOutcome.Failed) return Result("refused", "send_failed");
            // Rate limit/busy cannot leave a delayed movement intent available to the pump.
            // Conservative source abort also owns and drains an uncertain admitted operation.
            Fail("movement_send_incomplete");
            return Result("unknown", "send_outcome_unknown");
        }
        catch (Exception)
        {
            Fail("movement_send_failed");
            return Result("unknown", "send_outcome_unknown");
        }
        finally { io.Release(); }
    }
}
