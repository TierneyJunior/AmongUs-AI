using EHR.LightweightPeer;
using EHR.PrivateHost;

namespace EHR.LightweightTransport;

internal sealed partial class TransportController
{
    internal sealed record PrivateOffer(BootstrapEpoch Lease, SubjectObservationEpoch Subject,
        Pose Origin, string Permission);
    private sealed record PrivateStep(PrivateOffer Offer, StepHeading Heading, int Tenths);
    private PrivateOffer? privateOffer;
    private PrivateStep? privateFlight;
    private SessionMap? roomMap;
    private int roomPid, roomSlot, roomHost;
    private Guid roomOwner;
    private long nextRegistration, observeUntil;
    private Registration registration;

    internal string EnablePrivateRoom(LanAdmissionRequest request, Guid run, int pid, int slot)
    {
        if (!OperatingSystem.IsWindows() || request.Address != "127.0.0.1" || request.Port != 22023
            || !request.PrivateTestConfirmed || !request.EnableExperimental || !operationPolicy.ParticipantLifecycle
            || slot is < 0 or >= SessionMap.Slots || pid <= 0 || run == Guid.Empty)
            throw new ArgumentException("Private host must be a local, explicitly selected lobby.");
        lock (sync)
        {
            if (current != null || disposed || roomMap != null) throw new InvalidOperationException();
            var map = new SessionMap(run, pid, false);
            var room = map.ReadOpeningRoom();
            if (!room.Valid(Environment.TickCount64, pid) || room.Phase != RoomPhase.Lobby ||
                room.Occupied >= room.Capacity)
            {
                map.Dispose();
                throw new InvalidOperationException("No fresh Local lobby with free seats.");
            }
            roomOwner = Guid.NewGuid();
            roomPid = pid;
            roomHost = room.Host;
            roomSlot = slot;
            roomMap = map;
            return PeerCodec.LocalLabel(slot + 1);
        }
    }

    private bool PrivateLobbyOpen(bool joining)
    {
        if (!OperatingSystem.IsWindows() || roomMap == null) return false;
        var room = roomMap.ReadRoom();
        return room.Valid(Environment.TickCount64, roomPid) && room.Host == roomHost &&
            room.Phase == RoomPhase.Lobby && (!joining || room.Occupied < room.Capacity);
    }

    private byte[]? PrivateCosmetic(Attempt a, AdmissionKind kind)
    {
        if (!a.OperationPolicy.ParticipantLifecycle || !IsCurrentActiveForWrite(a) ||
            a.GameCode != LanAdmissionProfile.GameCode || !PrivateLobbyOpen(false) ||
            a.Protocol.Snapshot.Phase != PeerPhase.SceneBuffered || a.Inbound.Count != 0 ||
            a.Protocol.PrivateSubject() is not { } own || own.Host != roomHost ||
            own.Client != registration.Actor.Client || own.Control != registration.Actor.Control ||
            own.Player != registration.Actor.Player || own.Info != registration.Actor.Info ||
            own.Transform != registration.Actor.Transform) return null;
        if (kind == AdmissionKind.LocalName && !a.LocalNameAttempted && !a.PreexistingLabel)
            return PeerCodec.LocalCheckName(a.GameCode, own.Host, own.Control, roomSlot + 1);
        if (kind == AdmissionKind.LocalColor && !a.LocalColorAttempted && (a.OwnLabelReply || a.PreexistingLabel))
            return PeerCodec.LocalCheckColor(a.GameCode, own.Host, own.Control, roomSlot + 1);
        return null;
    }

    private bool PrivateReady(Attempt a)
    {
        if (!OperatingSystem.IsWindows() || roomMap == null || a.Protocol.PrivateSubject() is not { } own ||
            a.Protocol.BootstrapReceipt is not { } ship || registration.Ship != ship.ShipNetId ||
            registration.Actor != new Identity(roomOwner, own.Client, own.Player, own.Control, own.Transform, own.Info))
            return false;
        var room = roomMap.ReadRoom();
        var ack = roomMap.ReadPose(roomSlot);
        long now = Environment.TickCount64;
        return room.Phase == RoomPhase.Intro && room.Host == roomHost && room.Host == own.Host &&
            room.Round > 0 && room.Valid(now, roomPid) && registration.Valid(room, now) &&
            ack.Request.Actor == registration.Actor && ack.Request.Valid(room, now) &&
            ack.Tick >= ack.Request.Tick && ack.Tick <= now && now - ack.Tick <= 250 &&
            roomMap.Requested(roomSlot) == registration;
    }

    internal void ReleasePrivateRoom()
    {
        if (!OperatingSystem.IsWindows()) return;
        lock (sync)
        {
            var map = roomMap;
            roomMap = null;
            privateOffer = null;
            privateFlight = null;
            if (map == null) return;
            try { if (map.Requested(roomSlot).Actor.Owner == roomOwner) map.Bind(roomSlot, default); }
            finally { map.Dispose(); }
        }
    }

    internal void RefreshPrivateRoom(long epoch)
    {
        if (!OperatingSystem.IsWindows()) return;
        lock (sync)
        {
            if (roomMap == null || current is not { } a || a.Epoch != epoch || !IsCurrentActive(a)) return;
            long now = Environment.TickCount64;
            if (now < nextRegistration || a.Inbound.Count != 0) return;
            nextRegistration = now + 80;
            var room = roomMap.ReadRoom();
            var peer = a.Protocol.Snapshot;
            Registration next = default;
            if (room.Valid(now, roomPid) && room.Host == roomHost && a.Protocol.PrivateSubject() is { } own
                && room.Host == own.Host && (room.Phase == RoomPhase.Lobby && peer.Phase == PeerPhase.SceneBuffered
                || room.Ship != 0 && a.Protocol.BootstrapReceipt?.ShipNetId == room.Ship))
            {
                var actor = new Identity(roomOwner, own.Client, own.Player, own.Control, own.Transform, own.Info);
                next = new Registration(now, actor, own.Host, room.Ship, room.Round,
                    room.Phase == RoomPhase.Playing ? observeUntil : 0);
            }
            if (registration.Actor != next.Actor || registration.Round != next.Round
                || registration.Ship != next.Ship || room.Phase != RoomPhase.Playing)
                privateOffer = null;
            if (room.Phase == RoomPhase.Lobby && peer.Phase == PeerPhase.SceneBuffered)
                privateFlight = null;
            registration = next;
            roomMap.Bind(roomSlot, next);
            if (room.Phase == RoomPhase.Lobby && next.Actor.Owner == roomOwner &&
                !a.Sending && a.Outbound.Count == 0 && a.SendAttempts < a.OperationPolicy.MaxSendAttempts &&
                TemporalFailure(a) == null)
            {
                var kind = a.LocalNameAttempted || a.PreexistingLabel ? AdmissionKind.LocalColor : AdmissionKind.LocalName;
                if (PrivateCosmetic(a, kind) is { } body)
                    a.Outbound.Enqueue(new(body, DeliveryKind.Reliable, kind, peer.Round,
                        a.OutputInvalidated.Task, RequireNoPendingInbound: true));
            }
        }
    }

    private Pose? PrivatePose(Attempt a, BootstrapEpoch lease, SubjectObservationEpoch subject)
    {
        if (!OperatingSystem.IsWindows() || roomMap == null || !a.OperationPolicy.ParticipantLifecycle ||
            a.Protocol.Snapshot.Phase != PeerPhase.StartNotified || !a.Protocol.ParticipantReadyAttempted ||
            !ReferenceEquals(lease, a.Protocol.ParticipantBootstrapEpoch) ||
            a.Protocol.BootstrapReceipt is not { } ship || a.Protocol.OwnSubjectObservation is not { } own ||
            subject != own.Subject || subject.Round != lease.Round || own.ClientId != registration.Actor.Client ||
            own.ControlNetId != registration.Actor.Control || own.TransformNetId != registration.Actor.Transform ||
            own.PlayerId != registration.Actor.Player || own.InfoNetId != registration.Actor.Info ||
            a.Protocol.Snapshot.HostId != registration.Host || registration.Ship != ship.ShipNetId ||
            a.Inbound.Count != 0 || !IsCurrentActive(a) || !a.Connected || TemporalFailure(a) != null) return null;
        var room = roomMap.ReadRoom();
        var pose = roomMap.ReadPose(roomSlot);
        long now = Environment.TickCount64;
        if (!room.Valid(now, roomPid) || !registration.Valid(room, now) ||
            !pose.Valid(room, registration.Actor, now) || roomMap.Requested(roomSlot) != registration)
            return null;
        return pose;
    }

    internal PrivateOffer? OfferPrivateMovement(long epoch, BootstrapEpoch lease, SubjectObservationEpoch subject)
    {
        lock (sync)
        {
            privateOffer = null;
            if (current is not { } a || a.Epoch != epoch || roomMap == null) return null;
            // A quiet guest needs no scene queries. The next heartbeat carries demand.
            observeUntil = Environment.TickCount64 + 1000;
            if (a.Sending || a.Outbound.Count != 0 ||
                a.LastSend is TimeSpan last && clock.Now - last < TransportLimits.MinSendInterval ||
                a.SendAttempts >= a.OperationPolicy.MaxSendAttempts ||
                PrivatePose(a, lease, subject) is not { } sample) return null;
            if (privateFlight is { } previous)
            {
                var origin = previous.Offer.Origin;
                var delta = previous.Heading.Unit();
                if (!ReferenceEquals(previous.Offer.Lease, lease) || previous.Offer.Subject != subject ||
                    sample.Request.Actor != origin.Request.Actor || sample.Request.Round != origin.Request.Round ||
                    sample.Sequence != unchecked((ushort)(origin.Sequence + PeerCodec.StrideSamples)) ||
                    sample.Tick - origin.Tick < 250 ||
                    Math.Abs(sample.X - origin.X - delta.X * previous.Tenths / 10f) > 0.01f ||
                    Math.Abs(sample.Y - origin.Y - delta.Y * previous.Tenths / 10f) > 0.01f) return null;
                privateFlight = null;
            }
            return privateOffer = new(lease, subject, sample, Guid.NewGuid().ToString("D"));
        }
    }

    private bool CanSendPrivate(Attempt a, PrivateStep step)
    {
        var offer = step.Offer;
        var origin = offer.Origin;
        if (privateFlight != null || !ReferenceEquals(privateOffer, offer) ||
            step.Tenths is < 1 or > 3 || (origin.ClearAxes & (int)step.Heading) == 0 ||
            PrivatePose(a, offer.Lease, offer.Subject) is not { } sample) return false;
        var delta = step.Heading.Unit();
        return sample.Tick >= origin.Tick && Environment.TickCount64 - origin.Tick <= 150 &&
            sample.Request.Round == origin.Request.Round && sample.Request.Actor == origin.Request.Actor &&
            sample.Sequence == origin.Sequence && sample.Tasks == origin.Tasks && sample.Marker == origin.Marker &&
            (sample.ClearAxes & (int)step.Heading) != 0 &&
            sample.Speed == origin.Speed && Math.Abs(sample.X - origin.X) <= 0.002f &&
            Math.Abs(sample.Y - origin.Y) <= 0.002f &&
            origin.X + delta.X * step.Tenths / 10f is > -23 and < 19 &&
            origin.Y + delta.Y * step.Tenths / 10f is > -19 and < 7;
    }

    private static byte[] PrivateBody(Attempt a, PrivateStep step)
    {
        var pose = step.Offer.Origin;
        return PeerCodec.LocalWalkStep(a.GameCode, pose.Request.Actor.Transform,
            unchecked((ushort)(pose.Sequence + 1)), pose.X, pose.Y, 0, step.Heading,
            initialRoute: true, strideTenths: step.Tenths);
    }

    private ParticipantMovementQueueReceipt QueuePrivate(Attempt a, BootstrapEpoch lease,
        ParticipantMovementInput input, string? permission)
    {
        var denied = new ParticipantMovementQueueReceipt(ParticipantMovementQueueOutcome.Unavailable, null);
        if (privateOffer is not { } offer || permission != offer.Permission ||
            !ReferenceEquals(lease, offer.Lease)) return denied;
        StepHeading? heading = (input.DirectionX, input.DirectionY) switch
        {
            (-1, 0) => StepHeading.Left, (1, 0) => StepHeading.Right,
            (0, -1) => StepHeading.Down, (0, 1) => StepHeading.Up, _ => null
        };
        if (heading == null) return denied;
        int tenths = Math.Min(3, (int)Math.Floor(offer.Origin.Speed * input.DurationMilliseconds / 100d));
        var step = new PrivateStep(offer, heading.Value, tenths);
        if (!CanSendPrivate(a, step)) return denied;
        a.Outbound.Enqueue(new(PrivateBody(a, step), DeliveryKind.Unreliable, AdmissionKind.ParticipantMovement,
            lease.Round, a.MovementOutputInvalidated.Task, RequireNoPendingInbound: true,
            Bootstrap: lease, Assisted: step));
        return new(ParticipantMovementQueueOutcome.Queued, null);
    }
}
