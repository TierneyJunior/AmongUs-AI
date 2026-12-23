using EHR.LightweightPeer;

namespace EHR.LightweightTransport;

internal enum ParticipantMovementQueueOutcome { Unavailable, RejectedState, Queued }
internal sealed record ParticipantMovementQueueReceipt(ParticipantMovementQueueOutcome Outcome,
    ParticipantMovementAssessment? Assessment);

/// <summary>Production typed movement seam, separate from offline actor fixtures.</summary>
internal sealed partial class TransportController
{
    private static readonly TimeSpan MovementSampleMaximumAge = TimeSpan.FromMilliseconds(250);

    internal ParticipantMovementAssessment? AssessParticipantMovement(long epoch, ParticipantMovementInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        lock (sync)
        {
            var a = current;
            if (a is null || a.Epoch != epoch || !a.OperationPolicy.ParticipantLifecycle
                || !IsCurrentActive(a) || !a.Connected || a.Inbound.Count != 0
                || TemporalFailure(a) is not null || ReadState(a) != DriverState.Connected) return null;
            if (!IsCurrentActive(a) || a.Inbound.Count != 0 || TemporalFailure(a) is not null) return null;
            var assessment = a.Protocol.AssessParticipantMovement(input);
            if (!MovementSampleFresh(assessment.Binding))
                return new ParticipantMovementAssessment(input, assessment.Binding,
                    assessment.MissingPredicates.Append(ParticipantMovementMissingPredicate.fresh_motion).Distinct());
            return assessment;
        }
    }

    internal ParticipantMovementQueueReceipt TryQueueParticipantMovement(long epoch, BootstrapEpoch originalBootstrap,
        ParticipantMovementInput input, string? expectedPermissionEpoch)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(originalBootstrap);
        lock (sync)
        {
            var a = current;
            if (a is null || a.Epoch != epoch || !a.OperationPolicy.ParticipantLifecycle
                || !IsCurrentActive(a) || !a.Connected || a.Inbound.Count != 0 || a.Outbound.Count != 0
                || a.Sending || a.SendAttempts >= a.OperationPolicy.MaxSendAttempts
                || TemporalFailure(a) is not null || ReadState(a) != DriverState.Connected)
                return new(ParticipantMovementQueueOutcome.RejectedState, null);
            if (!IsCurrentActive(a) || a.Inbound.Count != 0 || a.Outbound.Count != 0 || a.Sending
                || TemporalFailure(a) is not null || !ReferenceEquals(originalBootstrap, a.Protocol.ParticipantBootstrapEpoch))
                return new(ParticipantMovementQueueOutcome.RejectedState, null);
            if (roomMap != null) return QueuePrivate(a, originalBootstrap, input, expectedPermissionEpoch);
            // The independent path without a host helper still lacks the native facts.
            // No callback, fake-test plan, raw destination or caller-supplied proof can replace it.
            bool created = a.Protocol.TryCreateParticipantMovementPlan(input, out var plan, out var assessment);
            if (!MovementSampleFresh(assessment.Binding))
                assessment = new ParticipantMovementAssessment(input, assessment.Binding,
                    assessment.MissingPredicates.Append(ParticipantMovementMissingPredicate.fresh_motion).Distinct());
            if (!created || plan is null || !assessment.Available
                || expectedPermissionEpoch is null || expectedPermissionEpoch != plan.PermissionEpoch
                || !MovementSampleFresh(plan.Binding)
                || !ReferenceEquals(originalBootstrap, plan.Binding.BootstrapLease))
                return new(ParticipantMovementQueueOutcome.Unavailable, assessment);
            if (!a.Protocol.CanBufferParticipantMovement(plan))
                return new(ParticipantMovementQueueOutcome.RejectedState, assessment);
            a.Outbound.Enqueue(new(Array.Empty<byte>(), DeliveryKind.Unreliable, AdmissionKind.ParticipantMovement,
                plan.Binding.Round, a.MovementOutputInvalidated.Task, RequireNoPendingInbound: true,
                Bootstrap: originalBootstrap, Movement: plan));
            return new(ParticipantMovementQueueOutcome.Queued, assessment);
        }
    }

    private bool MovementSampleFresh(ParticipantControlBinding? binding) => MovementSampleFresh(binding, clock.Now);

    private static bool MovementSampleFresh(ParticipantControlBinding? binding, TimeSpan currentTime)
    {
        if (binding?.Motion.ReceivedAtMilliseconds is not long receivedAt) return false;
        long now = checked((long)currentTime.TotalMilliseconds);
        return now >= receivedAt && now - receivedAt < MovementSampleMaximumAge.TotalMilliseconds;
    }
}
