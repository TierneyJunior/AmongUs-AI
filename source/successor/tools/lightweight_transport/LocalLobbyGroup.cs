using System.Net;
using EHR.LightweightPeer;

namespace EHR.LightweightTransport;

public enum LobbyGroupStatus
{
    Refused, Busy, Connecting, Joining, Binding, Capacity, RosterMismatch,
    Disconnected, Rejected, SendFailed, Cancelled, Deadline, Stable, CleanupFailed, IdentityMismatch, IdentityTimeout,
    PairStartTimeout, PairShipTimeout, PairShipObserved, PairIntroIncomplete, PairIntroObserved,
    GroupIntroObserved, GroupIntroIncomplete, GroupStartTimeout, GroupShipTimeout
}

// Bounded diagnostic only. Never share task identities or targets with the other guest.
public readonly record struct LocalTaskSummary(int? Assigned, int? Completed, bool RouteAvailable = false)
{
    public LocalApproach? Approach { get; internal init; }
    public bool InTaskRoom { get; internal init; }
    public bool InConsoleRange { get; internal init; }
    public bool OwnTaskMatched { get; internal init; }
    public bool InputPreviewAvailable { get; internal init; }
}

// Only derived distances in thousandths of a map unit. No directions or instance IDs.
public readonly record struct LocalApproach(int WaypointGap, int RouteLeft, int DirectAxes,
    int BlockedAxes, int TrailSteps, int BestTrailGap);

// Aggregate diagnostic for the last in-window decision, or final stop check
// after both sends. No player, coordinates, direction or task identifiers.
public enum RouteStepCheck
{
    NoWindow, MissingSample, InvalidSample, BindingMismatch, ProgressUnavailable,
    NoRoomPlan, NoClearStep, Eligible, AwaitingStop, EndpointMismatch, Verified,
    TaskListMismatch, AllComplete, NoFixedDestination, SpawnOffGraph,
    AssignmentReplaced, InitialTaskConflict, VerifiedTerminalHold, SequenceVerified, WaypointTurnVerified,
    WaypointsVerified, CourseEnd, TaskRoomEntered, ConsoleUnavailable, ConsoleInRange, GroupDetour
}

// Only movement failures. Never use a failed write as evidence that it is safe to repeat.
public enum PairStepFailure
{
    WindowClosed, InboundPending, InvalidSample, RecheckFailed, StartRejected,
    AttemptLimit, HeadingUnavailable, FlushBusy, FlushEmpty, RateLimited, StaleOrTerminal,
    WriteRejected, WriteFailed, ReturnedLate
}

public sealed record LobbyGroupResult(LobbyGroupStatus Status, int Connections, int Scenes,
    int MatchedGuests, int Seats, LanProtocolIssue Issue, bool Drained)
{
    public int ReadyReturned { get; internal init; }
    public int StepReturns { get; internal init; }
    public IReadOnlyList<int> WaypointSteps { get; internal init; } = Array.Empty<int>();
    public IReadOnlyList<int> DetourSteps { get; internal init; } = Array.Empty<int>();
    public IReadOnlyList<int> RejoinSteps { get; internal init; } = Array.Empty<int>();
    public (int First, int Second) StepReturnMs { get; internal init; }
    public int ThirdStepMs { get; internal init; }
    public int GroupStops { get; internal init; }
    public bool PairStopped { get; internal init; }
    public PairStepFailure? StepFailure { get; internal init; }
    public RouteStepCheck? LastRouteCheck { get; internal init; }
    public (LanPoseEvidence First, LanPoseEvidence Second)? PairMotion { get; internal init; }
    public (LocalTaskSummary First, LocalTaskSummary Second)? PairTasks { get; internal init; }
}

internal sealed partial class TransportController
{
    internal enum Presentation { Unrequested, NeedName, AwaitName, NeedColor, AwaitColor, Confirmed, Invalid }
    internal sealed record LobbyView(int Host, int Self, ActorEpoch Actor, int Seats, Presentation Identity,
        (int Client, byte Player, uint Control, uint Transform, uint Info)[] Members);

    private sealed record PairLease(LobbyView View, uint Ship, TimeSpan Deadline);

    private byte[]? PairReadyBody(Attempt a, PairLease lease, TimeSpan now)
    {
        var v = lease.View;
        if (a.OperationPolicy != PairIntroPolicy || !a.ObservePairStart
            || LocalGuestLimit is < 1 or > 14 || v.Members.Length != LocalGuestLimit + 1
            || !InLocalCountdown(a) || a.PreexistingLabel || a.LocalReadyAttempted
            || !a.OwnLabelReply || v.Identity != Presentation.Confirmed || now >= lease.Deadline)
            return null;
        return a.Protocol.LocalPairReadyRequest(v.Actor, v.Host, v.Self, v.Seats, v.Members, lease.Ship);
    }

    internal bool TryQueuePairReady(long epoch, LobbyView expected, uint ship, TimeSpan deadline)
    {
        lock (sync)
        {
            if (current is not { } a || a.LocalReadyAttempted || ReadPairShip(epoch, expected) != ship
                || a.SendAttempts >= a.OperationPolicy.MaxSendAttempts) return false;
            var lease = new PairLease(expected, ship, deadline);
            if (PairReadyBody(a, lease, clock.Now) is not { } body) return false;
            var actor = a.Protocol.Snapshot.Actor;
            a.Outbound.Enqueue(new(body, DeliveryKind.Reliable, AdmissionKind.LocalReady, actor.Round,
                a.OutputInvalidated.Task, Actor: actor, RequireNoPendingInbound: true, Pair: lease));
            return true;
        }
    }

    internal bool ArmPairStart(long epoch, LobbyView expected)
    {
        lock (sync)
        {
            if (LocalGuestLimit is < 1 or > 14 || LocalShipProbe || LocalReadyProbe || LocalWalkProbe || !LocalColorProbe
                || current is not { } a || a.ObservePairStart || expected.Members.Length != LocalGuestLimit + 1
                || ReadLocalLobby(epoch) is not { Identity: Presentation.Confirmed } view
                || view.Actor != expected.Actor || view.Host != expected.Host || view.Self != expected.Self
                || view.Seats != expected.Seats || !view.Members.SequenceEqual(expected.Members)) return false;
            a.ObservePairStart = true;
            return true;
        }
    }

    internal uint? ReadPairShip(long epoch, LobbyView expected, bool restored = false)
    {
        lock (sync)
        {
            if (current is not { } a || a.Epoch != epoch || !a.ObservePairStart || !IsCurrentActive(a)
                || !a.Connected || a.Sending || a.SendAttempts != 4 + (a.LocalReadyAttempted ? 1 : 0) + a.StepCommands
                || (restored && !a.LocalReadyAttempted) || a.ColorRevoked || a.PreexistingLabel
                || ReadState(a) != DriverState.Connected || !IsCurrentActive(a) || a.Inbound.Count != 0
                || a.Outbound.Count != 0 || TemporalFailure(a) is not null) return null;
            return a.Protocol.LocalPairShip(expected.Actor, expected.Host, expected.Self, expected.Seats, expected.Members, restored);
        }
    }

    internal bool PairStepProbe { get; init; }
    internal bool PairRouteProbe { get; init; }
    internal bool PairInitialTasks { get; init; }
    internal int GroupStepLimit { get; init; } = 1;
    private bool GroupCourse => operationPolicy == TransportOperationPolicy.LocalGroupCourse;
    internal bool RouteSequence { get; init; }
    internal bool RouteStrides { get; init; }
    internal bool FollowCourse { get; init; }
    internal int CourseWaypoints { get; init; }
    internal bool AvoidObstacles { get; init; }
    internal bool ExtendedCourse { get; init; }
    internal bool TaskRoom { get; init; }
    internal bool ApproachConsole { get; init; }
    internal bool LongRoute { get; init; }
    internal bool CheckOwnTask { get; init; }
    private TransportOperationPolicy PairIntroPolicy => operationPolicy == TransportOperationPolicy.LocalGroupIntro
        || GroupCourse || operationPolicy == TransportOperationPolicy.LocalGroupStep ? operationPolicy : LongRoute ? TransportOperationPolicy.LocalLongRoute :
        ExtendedCourse ? TransportOperationPolicy.LocalExtended :
        CourseWaypoints > 0 ? TransportOperationPolicy.LocalWaypoints :
        FollowCourse ? TransportOperationPolicy.LocalCourse : TransportOperationPolicy.LocalIntro;

    private StepHeading? PairHeading(Attempt a, SkeldStepSample s)
    {
        var heading = PairHeading(a, s, out _, out var course);
        if (RouteSequence && (course == null || s.Course == null || s.Course.Tenths != course.Tenths
            || s.Course.PriorArrivals != course.PriorArrivals
            || s.Course.Detours != course.Detours || s.Course.Sidestep != course.Sidestep
            || s.Course.Avoid != course.Avoid || s.Course.Rejoined != course.Rejoined
            || s.Course.ConsoleGoal != course.ConsoleGoal || s.Course.RoomSteps != course.RoomSteps
            || s.Course.FinalStep != course.FinalStep
            || s.Course.Plan.Task != course.Plan.Task || s.Course.Waypoint != course.Waypoint
            || !s.Course.Plan.Waypoints.SequenceEqual(course.Plan.Waypoints))) return null;
        return heading;
    }

    private StepHeading? PairHeading(Attempt a, SkeldStepSample s, out RouteStepCheck check, out LocalSkeldRoute.Course? course)
    {
        course = null;
        check = RouteStepCheck.ProgressUnavailable;
        if (!PairRouteProbe) return s.ClearMask == 0 && s.InitialTasks == null ? StepHeading.Left : null;
        if (RouteProgress(a, s, out check) is not { } data) return null;
        if (RouteSequence)
            return LocalSkeldRoute.NextStep(s, clock.HostTick, data.Tasks, data.Progress, a.StepOrigin?.Course,
                out course, out check, AvoidObstacles);
        return LocalSkeldRoute.FirstStep(s, clock.HostTick, data.Tasks, data.Progress, out check);
    }

    // Assisted evidence is scoped to one observation. Never attach it to the
    // protocol session or treat a SetTasks message itself as proof of zero.
    private (IReadOnlyList<OfflineOwnTaskAssignmentEntry> Tasks, IReadOnlyList<OfflineOwnTaskEntry> Progress)?
        RouteProgress(Attempt a, SkeldStepSample s, out RouteStepCheck check)
    {
        check = RouteStepCheck.ProgressUnavailable;
        if (!PairStepProbe || a.LocalReadyBaseline is not long baseline
            || taskCatalogue != OfflineTaskCatalogueProfile.ImpostorPc19Skeld
            || a.Protocol.OwnActorObservation is not { TaskAssignment: { } assignment } own
            || assignment.CatalogueProfile != taskCatalogue || assignment.DeliveryOrdinal <= baseline) return null;
        if (!PairInitialTasks)
        {
            if (s.InitialTasks != null || own.Tasks is not { } progress
                || progress.DeliveryOrdinal < assignment.DeliveryOrdinal) return null;
            return (assignment.Entries, progress.Entries);
        }
        check = RouteStepCheck.AssignmentReplaced;
        if (assignment.AssignmentSequence != 1) return null;
        check = RouteStepCheck.InitialTaskConflict;
        if (s.InitialTasks is not { } proof || !proof.Matches(assignment.Entries)
            || s.Offer is { } candidate && (LocalPriorGuests != 0 || !candidate.Matches(s, assignment.Entries))
            || a.Protocol.LocalInitialTasksRevoked
            || a.StepOrigin is { } origin && !proof.SameAs(origin.InitialTasks)) return null;
        if (own.Tasks is { } native)
        {
            if (native.DeliveryOrdinal < assignment.DeliveryOrdinal || !assignment.Matches(native)
                || native.Entries.Any(t => t.Complete)) return null;
            return (assignment.Entries, native.Entries);
        }
        return (assignment.Entries, assignment.Entries.Select(t => new OfflineOwnTaskEntry(t.TaskId, false)).ToArray());
    }

    private bool PairStepSubject(Attempt a, LobbyView v, uint ship, ActorEpoch actor, SkeldStepSample s) =>
        PairStepProbe && (GroupCourse || operationPolicy == TransportOperationPolicy.LocalGroupStep
            ? LocalGuestLimit is >= 1 and <= 14 && s.GroupSize == LocalGuestLimit
                && PairRouteProbe && PairInitialTasks && RouteSequence == GroupCourse && RouteStrides == GroupCourse
                && (!GroupCourse || GroupStepLimit is >= 2 and <= TransportOperationPolicy.MaxCourseSteps)
            : LocalGuestLimit == 2 && s.GroupSize == 0)
        && a.ObservePairStart && InLocalCountdown(a)
        && s.SettledSteps.HasValue == RouteSequence && s.Strides == RouteStrides
        && s.FollowCourse == FollowCourse && (!FollowCourse || RouteStrides && RouteSequence)
        && s.MultiWaypoint == (CourseWaypoints > 0 || TaskRoom)
        && (s.InitialTasks?.SurveyedRooms != null) == TaskRoom
        && s.ConsoleTrial == ApproachConsole && s.LongRoute == LongRoute
        && s.TaskTrial == CheckOwnTask
        && s.ExtendedCourse == ExtendedCourse
        && (!RouteSequence || PairInitialTasks && PairRouteProbe && s.SettledSteps == a.StepCommands)
        && a.OperationPolicy == PairIntroPolicy && a.GameCode == LanAdmissionProfile.GameCode
        && a.LocalReadyAttempted && a.LocalNameAttempted && a.OwnLabelReply && !a.PreexistingLabel
        && a.LocalColorAttempted && a.OwnColorReply && !a.ColorRevoked && s.Valid(clock.HostTick)
        && a.Protocol.Snapshot.Actor == actor && s.Client == v.Self
        && a.Protocol.LocalPairShip(v.Actor, v.Host, v.Self, v.Seats, v.Members, restored: true) == ship
        && a.Protocol.MatchesPairSpawn(s.Client, s.Player, s.Control, s.Transform, s.Initial, LocalGuestLimit);

    private bool CheckPairStep(long epoch, LobbyView v, uint ship, SkeldStepSample s) =>
        CheckPairStep(epoch, v, ship, s, out _, out _);

    internal bool CheckPairStep(long epoch, LobbyView v, uint ship, SkeldStepSample s, out RouteStepCheck check,
        out int arrivals)
    {
        lock (sync)
        {
            arrivals = 0;
            check = RouteStepCheck.InvalidSample;
            if (!s.Valid(clock.HostTick)) return false;
            check = RouteStepCheck.BindingMismatch;
            if (ReadPairShip(epoch, v, restored: true) != ship || current is not { } a
                || !PairStepSubject(a, v, ship, a.Protocol.Snapshot.Actor, s)) return false;
            if (RouteSequence && !GroupCourse && LocalPriorGuests == 1)
            {
                // The stationary peer has no route to choose and must remain at spawn.
                if (s.Stopped || a.StepOrigin != null || RouteProgress(a, s, out check) == null) return false;
                var anchor = a.StationaryStart ??= s;
                check = RouteStepCheck.EndpointMismatch;
                if (s.Current != anchor.Current || s.Placement != anchor.Placement
                    || !s.InitialTasks!.SameAs(anchor.InitialTasks)
                    || Math.Abs(s.X - anchor.X) > 0.005f || Math.Abs(s.Y - anchor.Y) > 0.005f) return false;
                check = RouteStepCheck.Eligible;
                return true;
            }
            if (a.StepOrigin == null) return !s.Stopped && PairHeading(a, s, out check, out _).HasValue;
            if (PairInitialTasks && RouteProgress(a, s, out check) == null) return false;
            bool verified = MatchesStepEnd(a, s);
            if (verified && a.StepOrigin.Course is { } course)
            {
                if (course.RoomSteps > 0 && !s.InStartRoom(course.Plan.Task)) return false;
                if (course.ConsoleGoal is { } bound && !bound.Matches(s.ConsoleTarget)) return false;
                arrivals = course.ArrivalsAt(s);
            }
            if (verified && CourseComplete(a, s))
            {
                check = ApproachConsole ? (AtConsole(a.StepOrigin.Course!, s)
                    ? RouteStepCheck.ConsoleInRange : RouteStepCheck.ConsoleUnavailable) :
                    TaskRoom ? RouteStepCheck.TaskRoomEntered :
                    s.MultiWaypoint ? RouteStepCheck.WaypointsVerified : RouteStepCheck.WaypointTurnVerified;
                return true;
            }
            if (verified && s.MultiWaypoint && a.StepOrigin.Course is { } plan
                && !(ApproachConsole && s.InStartRoom(plan.Plan.Task))
                && plan.Waypoint == plan.Plan.Waypoints.Length - 1 && plan.Reached(s))
            {
                check = RouteStepCheck.CourseEnd;
                return true;
            }
            if (verified && RouteSequence && a.StepCommands < (GroupCourse ? GroupStepLimit : s.StepLimit))
                return PairHeading(a, s, out check, out _).HasValue || s.MultiWaypoint && check == RouteStepCheck.NoClearStep;
            check = !verified ? RouteStepCheck.EndpointMismatch :
                s.TerminalHold ? RouteStepCheck.VerifiedTerminalHold : RouteStepCheck.Verified;
            return verified;
        }
    }

    private static bool AtConsole(LocalSkeldRoute.Course course, SkeldStepSample s) =>
        s.ConsoleTarget is { } target && target.Task == course.Plan.Task && target.InRange(s);

    private bool CourseComplete(Attempt a, SkeldStepSample s) =>
        FollowCourse && a.StepOrigin?.Course is { } course &&
        (TaskRoom ? s.Stopped && s.InStartRoom(course.Plan.Task)
                && (!ApproachConsole || AtConsole(course, s)
                    || s.ConsoleTarget?.Task != course.Plan.Task && !course.CanAdvanceInRoom(s))
            : a.ChangedAxis && course.ArrivalsAt(s) >= Math.Max(CourseWaypoints, 1));

    private bool MatchesStepEnd(Attempt a, SkeldStepSample s)
    {
        if (a.StepOrigin is not { } origin) return false;
        var delta = origin.Heading.Unit();
        float distance = origin.Strides ? origin.Course!.Tenths / 10f : 0.1f;
        // A stationary queue of identical endpoint duplicates is terminal evidence
        // for guest two or a single-command group guest. It can never unlock the next movement.
        return s.Stopped && a.StepActor == a.Protocol.Snapshot.Actor && s.Tick - origin.Tick >= 250
            && s.Current == unchecked((ushort)(origin.Current + origin.SampleCount))
            && (!s.TerminalHold || PairInitialTasks && (LocalPriorGuests == 1 || s.GroupSize > 0)
                && s.Tick - origin.Tick >= 500)
            && s.Initial == origin.Initial && s.Placed == origin.Placed && s.Placement == origin.Placement
            && Math.Abs(s.X - origin.X - delta.X * distance) <= 0.01f
            && Math.Abs(s.Y - origin.Y - delta.Y * distance) <= 0.01f;
    }

    // Rechecked at the actual send. A stale endpoint cannot authorize another
    // command, even if the previous actor and the heading still match.
    private bool MayStartPairStep(Attempt a, SkeldStepSample s) =>
        !s.TerminalHold && (!RouteSequence
            ? a is { StepOrigin: null, StepCommands: 0 } && !s.Stopped && s.SettledSteps == null
            : (GroupCourse || LocalPriorGuests == 0) && s.SettledSteps == a.StepCommands
                && a.StepCommands < (GroupCourse ? GroupStepLimit : s.StepLimit)
                && !CourseComplete(a, s)
                && (a.StepCommands == 0 ? !s.Stopped && a.StepOrigin == null : MatchesStepEnd(a, s)));

    internal bool TryQueuePairStep(long epoch, LobbyView v, uint ship, SkeldStepSample s, TimeSpan cutoff,
        out bool sidestep, out bool rejoined, out PairStepFailure? failure)
    {
        sidestep = false;
        rejoined = false;
        lock (sync)
        {
            failure = PairStepFailure.WindowClosed;
            if (clock.Now >= cutoff) return false;
            failure = PairStepFailure.RecheckFailed;
            if (!CheckPairStep(epoch, v, ship, s, out var check, out _) || current is not { } a)
            {
                if (check == RouteStepCheck.InvalidSample) failure = PairStepFailure.InvalidSample;
                else if (current is { } active && active.Epoch == epoch && active.Inbound.Count != 0)
                    failure = PairStepFailure.InboundPending;
                return false;
            }
            failure = PairStepFailure.StartRejected;
            if (!MayStartPairStep(a, s)) return false;
            failure = PairStepFailure.AttemptLimit;
            if (a.SendAttempts >= a.OperationPolicy.MaxSendAttempts) return false;
            failure = PairStepFailure.HeadingUnavailable;
            if (PairHeading(a, s, out var headingCheck, out var course) is not StepHeading heading) return false;
            failure = null;
            s = s with { Heading = heading, Course = course };
            sidestep = course?.Sidestep == true || headingCheck == RouteStepCheck.GroupDetour;
            rejoined = course?.Rejoined == true;
            var actor = a.Protocol.Snapshot.Actor;
            a.Outbound.Enqueue(new(StepBody(a, s), DeliveryKind.Unreliable, AdmissionKind.SkeldStep,
                actor.Round, a.OutputInvalidated.Task, Actor: actor, RequireNoPendingInbound: true,
                Step: s, Pair: new(v, ship, cutoff)));
            return true;
        }
    }

    internal LanPoseEvidence? ReadRestoredMotion(long epoch, LobbyView expected, uint ship, out LocalTaskSummary tasks,
        SkeldStepSample? endpoint, SkeldStepSample? firstOffer = null)
    {
        lock (sync)
        {
            tasks = default;
            if (ReadPairShip(epoch, expected, restored: true) != ship || current?.LocalReadyBaseline is not long baseline)
                return null;
            if (taskCatalogue == OfflineTaskCatalogueProfile.ImpostorPc19Skeld
                && current.Protocol.OwnActorObservation is { TaskAssignment: { } assignment } own
                && assignment.CatalogueProfile == taskCatalogue && assignment.DeliveryOrdinal > baseline
                && assignment.Entries.All(entry => entry.CatalogueType.HasValue))
            {
                // SetTasks replaces the instance list. Only subsequent matching Info
                // can establish completion bits, including an actual zero completed.
                int? completed = own.Tasks is { } progress && progress.DeliveryOrdinal >= assignment.DeliveryOrdinal
                    ? progress.Entries.Count(t => t.Complete) : null;
                // Compute and discard the room proposal here. No guest receives another
                // guest's coordinates, assignment or plan. Recheck the movement lease.
                bool route = false;
                if (endpoint is { Stopped: true } && CheckPairStep(epoch, expected, ship, endpoint))
                {
                    var entries = PairInitialTasks ? RouteProgress(current, endpoint, out _)?.Progress
                        : completed.HasValue ? own.Tasks!.Entries : null;
                    route = entries != null && (FollowCourse ? current.StepOrigin?.Course != null :
                        LocalSkeldRoute.Choose(endpoint, clock.HostTick, assignment.Entries, entries) != null);
                }
                tasks = new(assignment.Entries.Count, completed, route);
                if (TaskRoom && route && endpoint != null && LocalPriorGuests == 0 && current.StepOrigin?.Course is { } course)
                {
                    bool matched = CheckOwnTask && firstOffer != null && AtConsole(course, endpoint)
                        && SameTaskOffer(firstOffer, endpoint, assignment.Entries);
                    tasks = tasks with { Approach = course.Measure(endpoint),
                        InTaskRoom = endpoint.InStartRoom(course.Plan.Task),
                        InConsoleRange = ApproachConsole && AtConsole(course, endpoint),
                        OwnTaskMatched = matched,
                        InputPreviewAvailable = matched && endpoint.Offer is { } offer
                            && offer.Preview() != SkeldInputPreview.None };
                }
            }
            return current.Protocol.LocalPairMotion(baseline) switch
            {
                null => LanPoseEvidence.None,
                (false, _, _) => LanPoseEvidence.PreReadyOnly,
                (true, false, true) => LanPoseEvidence.RevokedPostReadySnap,
                (true, false, false) => LanPoseEvidence.RevokedPostReadyTransform,
                (true, true, true) => LanPoseEvidence.PostReadySnap,
                (true, true, false) => LanPoseEvidence.PostReadyTransform
            };
        }
    }

    // Both samples have separately passed the live actor, round, route and
    // settled endpoint checks. The earlier sample is only historical evidence.
    internal static bool SameTaskOffer(SkeldStepSample first, SkeldStepSample last,
        IReadOnlyList<OfflineOwnTaskAssignmentEntry> entries) =>
        first.Offer is { } offer && offer == last.Offer && last.Tick - first.Tick is >= 80 and <= 450
        && first.Client == last.Client && first.Player == last.Player && first.Control == last.Control
        && first.Transform == last.Transform && first.Current == last.Current && first.Initial == last.Initial
        && first.BeforeSpawn == last.BeforeSpawn && first.Placed == last.Placed
        && !first.TerminalHold && !last.TerminalHold
        && first.Placement == last.Placement && first.SettledSteps == last.SettledSteps
        && first.InitialTasks?.SameAs(last.InitialTasks) == true && first.InsideRooms == last.InsideRooms
        && Math.Abs(first.X - last.X) <= 0.002f && Math.Abs(first.Y - last.Y) <= 0.002f
        && first.ConsoleTarget?.Matches(last.ConsoleTarget) == true
        && offer.Matches(first, entries) && offer.Matches(last, entries);

    internal LobbyView? ReadLocalLobby(long epoch)
    {
        lock (sync)
        {
            var a = current;
            if (!LocalAdmissionProbe || LocalGuestLimit < 1 || a is null || a.Epoch != epoch
                || !IsCurrentActive(a) || !a.Connected || a.Sending
                || a.SendAttempts != 2 + (a.LocalNameAttempted ? 1 : 0) + (a.LocalColorAttempted ? 1 : 0)
                || ReadState(a) != DriverState.Connected || !IsCurrentActive(a) || a.Inbound.Count != 0
                || a.Outbound.Count != 0 || TemporalFailure(a) is not null
                || a.Protocol.Snapshot is not { ClientId: int self, HostId: int host } peer
                || a.Protocol.LocalLobbyMembers() is not { } members) return null;
            var identity = !LocalNameProbe ? Presentation.Unrequested :
                a.PreexistingLabel || a.ColorRevoked ? Presentation.Invalid :
                !a.LocalNameAttempted ? Presentation.NeedName : !a.OwnLabelReply ? Presentation.AwaitName :
                !a.LocalColorAttempted ? Presentation.NeedColor : !a.OwnColorReply ? Presentation.AwaitColor :
                Presentation.Confirmed;
            return new(host, self, peer.Actor, a.Protocol.LocalAdvertisedSeats() ?? 0, identity, members);
        }
    }
}

// Explicit loopback diagnostic only. Every session owns its own protocol,
// transport, queue and disconnect. Only an opted-in pair can observe the host start.
internal static class LocalLobbyGroup
{
    private sealed class Guest(TransportController controller)
    {
        internal readonly TransportController Controller = controller;
        internal long Epoch;
        internal int Writes;
        internal TransportController.LobbyView? Previous;
    }

    internal static async Task<LobbyGroupResult> RunAsync(bool enabled, bool confirmed, int port, int count,
        ITransportClock clock, Func<IPEndPoint, ITransportDriver> factory,
        Func<TimeSpan, CancellationToken, Task> delay, CancellationToken token, bool identify = false,
        bool observePair = false, bool readyPair = false, int? stepPairPid = null,
        Func<int, int, SkeldStepSample?>? readPair = null, bool observeTasks = false, bool routeStep = false,
        int existingGuests = 0, int reserveSeats = 0, bool assistInitialTasks = false, bool routeSequence = false,
        bool routeStrides = false, bool followCourse = false, int courseWaypoints = 0, bool avoidObstacles = false,
        bool extendedCourse = false, bool taskRoom = false, bool approachConsole = false, bool longRoute = false,
        bool checkOwnTask = false, bool readyGroup = false, int? stepGroupPid = null, int groupSteps = 1)
    {
        if (!enabled || !confirmed || port != 22023 || count is < 1 or > 14 || token.IsCancellationRequested
            || existingGuests is < 0 or > 13 || reserveSeats is < 0 or > 13
            || count + existingGuests + reserveSeats > 14
            || groupSteps is < 1 or > TransportOperationPolicy.MaxCourseSteps || groupSteps > 1 && !stepGroupPid.HasValue
            || (stepGroupPid.HasValue && (!readyGroup || stepGroupPid <= 0))
            || (readyGroup && (!identify || observePair || readyPair || existingGuests != 0 || reserveSeats != 0))
            || (observePair && (existingGuests != 0 || reserveSeats != 0))
            || (observePair && (!identify || count != 2)) || (readyPair && !observePair)
            || (stepPairPid.HasValue && (!readyPair || stepPairPid <= 0)) || (observeTasks && !readyPair)
            || (courseWaypoints != 0 && (!followCourse || courseWaypoints is < 2 or > 5))
            || (avoidObstacles && courseWaypoints == 0 && !taskRoom)
            || (taskRoom && (!extendedCourse || !followCourse || courseWaypoints != 0))
            || (approachConsole && !taskRoom)
            || (longRoute && !approachConsole)
            || (checkOwnTask && !longRoute)
            || (extendedCourse && !avoidObstacles)
            || (followCourse && !routeStrides)
            || (routeStrides && !routeSequence) || (routeSequence && !assistInitialTasks)
            || (assistInitialTasks && !routeStep) || (routeStep && (!observeTasks || !stepPairPid.HasValue)))
            return new(LobbyGroupStatus.Refused, 0, 0, 0, 0, LanProtocolIssue.None, true);
        // Each group guest has its own route, settlement cursor and write budget.
        bool groupCourse = groupSteps > 1;
        bool groupStep = stepGroupPid.HasValue;
        var groupMoves = new int[count];
        int nextGuest = 0;
        var pendingReads = new int[count];
        int groupStops = 0;
        if (readyGroup) observePair = readyPair = true;
        var guests = new List<Guest>();
        int guestLimit = existingGuests + count;
        int requiredSeats = 1 + guestLimit + reserveSeats;
        HashSet<int>? incumbents = null;
        int connected = 0, scenes = 0, matched = 0, seats = 0;
        int readyReturned = 0;
        int stepReturns = 0;
        bool multi = courseWaypoints > 0 || taskRoom;
        var waypointSteps = new List<int>();
        var detourSteps = new List<int>();
        var rejoinSteps = new List<int>();
        int targetSteps = longRoute ? TransportOperationPolicy.MaxLongRouteSteps :
            extendedCourse ? TransportOperationPolicy.MaxExtendedSteps :
            multi ? TransportOperationPolicy.MaxWaypointSteps :
            followCourse ? TransportOperationPolicy.MaxCourseSteps : routeSequence ? 3 : 2;
        int thirdMs = 0;
        (int First, int Second) stepMs = default;
        bool stopped = false;
        RouteStepCheck lastCheck = RouteStepCheck.NoWindow;
        PairStepFailure? stepFailure = null;
        readPair ??= groupCourse ? (pid, slot) => SkeldStepSample.ReadGroupCourse(pid, slot, count) :
            groupStep ? (pid, slot) => SkeldStepSample.ReadGroup(pid, slot, count) :
            checkOwnTask ? SkeldStepSample.ReadTaskOffer :
            longRoute ? SkeldStepSample.ReadLongRoute :
            approachConsole ? SkeldStepSample.ReadConsole :
            taskRoom ? SkeldStepSample.ReadTaskRoom :
            extendedCourse ? SkeldStepSample.ReadExtended :
            avoidObstacles ? SkeldStepSample.ReadDetours :
            multi ? SkeldStepSample.ReadWaypoints : followCourse ? SkeldStepSample.ReadCourse :
            routeStrides ? SkeldStepSample.ReadStrides : routeSequence ? SkeldStepSample.ReadSequence :
            assistInitialTasks ? SkeldStepSample.ReadInitialRoute :
            routeStep ? SkeldStepSample.ReadRoute : SkeldStepSample.ReadPair;
        (LanPoseEvidence, LanPoseEvidence)? motion = null;
        (LocalTaskSummary, LocalTaskSummary)? taskCounts = null;
        var issue = LanProtocolIssue.None;
        bool drained = true;
        var start = clock.Now;
        var status = LobbyGroupStatus.Connecting;
        try
        {
            status = await Observe().ConfigureAwait(false);
        }
        catch (OperationCanceledException) { status = LobbyGroupStatus.Cancelled; }
        catch (Exception) { status = LobbyGroupStatus.Disconnected; }
        finally
        {
            foreach (var g in guests.AsEnumerable().Reverse())
            {
                try { g.Controller.Disconnect(g.Controller.Snapshot.Epoch); }
                catch (Exception) { drained = false; }
            }
            foreach (var g in guests)
            {
                try
                {
                    await g.Controller.Completion.ConfigureAwait(false);
                    var cleanup = g.Controller.CleanupSnapshot;
                    if (!cleanup.CompletionSucceeded) drained = false;
                    // A send exception is also a terminal error, even after successful drain.
                    if (cleanup.HasTerminalError && status is LobbyGroupStatus.Stable or LobbyGroupStatus.PairShipObserved
                        or LobbyGroupStatus.PairIntroObserved or LobbyGroupStatus.GroupIntroObserved)
                        status = LobbyGroupStatus.CleanupFailed;
                }
                catch (Exception) { drained = false; }
                finally { g.Controller.Dispose(); }
            }
        }
        return new(drained ? status : LobbyGroupStatus.CleanupFailed, connected, scenes, matched, seats, issue, drained)
        {
            ReadyReturned = readyReturned, GroupStops = groupStops, StepReturns = stepReturns, StepReturnMs = stepMs, ThirdStepMs = thirdMs,
            WaypointSteps = waypointSteps.AsReadOnly(),
            DetourSteps = detourSteps.AsReadOnly(),
            RejoinSteps = rejoinSteps.AsReadOnly(),
            PairStopped = stopped && drained && status == LobbyGroupStatus.PairIntroObserved,
            StepFailure = drained && status == LobbyGroupStatus.SendFailed ? stepFailure : null,
            LastRouteCheck = drained && (routeStep && status == LobbyGroupStatus.PairIntroObserved
                || groupStep && status == LobbyGroupStatus.GroupIntroIncomplete) ? lastCheck : null,
            PairMotion = drained && status == LobbyGroupStatus.PairIntroObserved ? motion : null,
            PairTasks = drained && status == LobbyGroupStatus.PairIntroObserved ? taskCounts : null
        };

        async Task<LobbyGroupStatus> Observe()
        {
            TimeSpan? stable = null;
            TimeSpan? nextCosmetic = null;
            bool pendingIdentity = false;
            bool armed = false;
            TimeSpan? firstStart = null;
            TimeSpan? readyAt = null;
            var finishAt = TimeSpan.FromSeconds(readyGroup ? 15 + (groupSteps - 1) * 0.8 : longRoute ? 142 : extendedCourse ? 67 : multi ? 47 : followCourse ? 22 : routeSequence ? 14.5 : stepPairPid.HasValue ? 13 : 12);
            TimeSpan? stopDue = null;
            SkeldStepSample? firstOffer = null;
            uint? agreedShip = null;
            var deadline = start + TimeSpan.FromSeconds(readyGroup ? 29 : readyPair ? 17 : 14);
            bool add = true;
            while (clock.Now < deadline)
            {
                token.ThrowIfCancellationRequested();
                if (add)
                {
                    int index = guests.Count;
                    var prior = groupStep && index > 0 ? guests[0].Previous : null;
                    var controller = new TransportController(clock, () => factory(new IPEndPoint(IPAddress.Loopback, port)),
                        taskCatalogue: observeTasks || groupStep ? OfflineTaskCatalogueProfile.ImpostorPc19Skeld : OfflineTaskCatalogueProfile.None,
                        operationPolicy: groupCourse ? TransportOperationPolicy.LocalGroupCourse :
                            groupStep ? TransportOperationPolicy.LocalGroupStep :
                            readyGroup ? TransportOperationPolicy.LocalGroupIntro :
                            longRoute ? TransportOperationPolicy.LocalLongRoute :
                            extendedCourse ? TransportOperationPolicy.LocalExtended :
                            multi ? TransportOperationPolicy.LocalWaypoints : followCourse ? TransportOperationPolicy.LocalCourse :
                            readyPair ? TransportOperationPolicy.LocalIntro : TransportOperationPolicy.Probe)
                        { LocalAdmissionProbe = true, LocalGuestLimit = guestLimit, LocalPriorGuests = existingGuests + index,
                            LocalSettingsHost = prior == null ? null :
                                (prior.Host, prior.Members.Single(member => member.Client == prior.Host).Control),
                            LocalNameProbe = identify, LocalColorProbe = identify, PairStepProbe = stepPairPid.HasValue || groupStep,
                            PairRouteProbe = routeStep || groupStep, PairInitialTasks = assistInitialTasks || groupStep, RouteSequence = routeSequence || groupCourse,
                            GroupStepLimit = groupSteps, RouteStrides = routeStrides || groupCourse, FollowCourse = followCourse, CourseWaypoints = courseWaypoints,
                            AvoidObstacles = avoidObstacles, ExtendedCourse = extendedCourse, TaskRoom = taskRoom,
                            ApproachConsole = approachConsole, LongRoute = longRoute, CheckOwnTask = checkOwnTask };
                    var guest = new Guest(controller);
                    guests.Add(guest);
                    var hello = HazelEnvelopeCodec.HelloBody(new(PeerCodec.LocalLabel(existingGuests + index + 1), "EHRHeadless", 0, 1, 0));
                    var connection = await controller.ConnectAsync(LanAdmissionProfile.GameCode, hello, token).ConfigureAwait(false);
                    guest.Epoch = connection.Epoch;
                    token.ThrowIfCancellationRequested();
                    if (connection.Outcome != TransportOutcome.TransportConnected) return LobbyGroupStatus.Disconnected;
                    ++connected;
                    add = false;
                    stable = null;
                }
                var views = new List<TransportController.LobbyView>();
                foreach (var g in guests)
                {
                    token.ThrowIfCancellationRequested();
                    var c = g.Controller;
                    for (int n = 0; n < TransportLimits.MaxInboundMessages && c.Snapshot.InboundCount > 0; ++n)
                        if (!c.ProcessOneInbound(g.Epoch)) break;
                    var state = c.Snapshot;
                    if (state.Terminal || !state.Connected || state.Protocol is not { } peer)
                    {
                        issue = c.ProbeProtocolIssue;
                        return state.TerminalReason == TransportOutcome.ProtocolRejected
                            ? LobbyGroupStatus.Rejected : LobbyGroupStatus.Disconnected;
                    }
                    if (armed)
                    {
                        if (peer.Phase == PeerPhase.StartNotified) firstStart ??= clock.Now;
                        else if (peer.Phase != PeerPhase.SceneBuffered) return LobbyGroupStatus.RosterMismatch;
                        continue;
                    }
                    if (state.InboundCount != 0) continue;
                    if (g.Writes < 2)
                    {
                        if (state.OutboundCount == 0)
                        {
                            byte[] body;
                            if (g.Writes == 0 && peer.Phase == PeerPhase.AwaitingJoinedGame)
                                body = PeerCodec.JoinGame(LanAdmissionProfile.GameCode);
                            else if (g.Writes == 1 && peer.Phase == PeerPhase.Joined && peer.ClientId is int self
                                && peer.HostId is int host && self != host)
                            {
                                if (incumbents?.Contains(self) == true
                                    || guests.Any(p => p.Previous is { } prior && (prior.Host != host || prior.Self == self)))
                                    return LobbyGroupStatus.RosterMismatch;
                                body = PeerCodec.SceneChange(LanAdmissionProfile.GameCode, self);
                            }
                            else if (g.Writes == 1 && peer.Phase == PeerPhase.AwaitingJoinedGame) continue;
                            else return LobbyGroupStatus.RosterMismatch;
                            if (!c.TryQueueProbeAdmissionBody(g.Epoch, body))
                            {
                                if (c.Snapshot.InboundCount != 0) continue;
                                return LobbyGroupStatus.SendFailed;
                            }
                        }
                        var write = await c.FlushOneAsync(g.Epoch).ConfigureAwait(false);
                        if (write.Outcome == WriteOutcome.AttemptReturned)
                        {
                            if (++g.Writes == 2) ++scenes;
                            nextCosmetic = clock.Now + TransportLimits.MinSendInterval;
                        }
                        else if (write.Outcome != WriteOutcome.RateLimited) return LobbyGroupStatus.SendFailed;
                        continue;
                    }
                    if (c.ReadLocalLobby(g.Epoch) is not { } view) continue;
                    if (view.Members.Length > guests.Count + existingGuests + 1 || g.Previous is { } first &&
                        (first.Host != view.Host || first.Self != view.Self || first.Actor != view.Actor
                        || !first.Members.All(view.Members.Contains))) return LobbyGroupStatus.RosterMismatch;
                    if (view.Seats == 0) continue;
                    if (seats == 0) seats = view.Seats;
                    if (view.Seats != seats || seats < requiredSeats) return LobbyGroupStatus.Capacity;
                    if (view.Members.Length != guests.Count + existingGuests + 1) continue;
                    views.Add(view);
                }
                if (armed)
                {
                    token.ThrowIfCancellationRequested();
                    if (clock.Now >= deadline) break;
                    if (readyAt.HasValue)
                    {
                        var elapsed = clock.Now - readyAt.Value;
                        if (readyGroup)
                        {
                            if (stepGroupPid is int hostPid && agreedShip is uint groupShip
                                && elapsed >= TimeSpan.FromSeconds(10)
                                && !await ObserveGroupSteps(hostPid, groupShip, readyAt.Value, elapsed >= finishAt).ConfigureAwait(false))
                                return LobbyGroupStatus.SendFailed;
                            if (elapsed >= finishAt)
                            {
                                // No aggregate success until every client has seen all
                                // Info bindings restored on its original ship and roster.
                                if (agreedShip is uint common && readyReturned == count
                                    && (!groupStep || stepReturns == count * groupSteps && groupStops == count)
                                    && guests.All(g => g.Controller.ReadPairShip(g.Epoch, g.Previous!, restored: true) == common)
                                    && clock.Now < deadline && !token.IsCancellationRequested)
                                    return LobbyGroupStatus.GroupIntroObserved;
                                return LobbyGroupStatus.GroupIntroIncomplete;
                            }
                            await delay(TimeSpan.FromMilliseconds(10), token).ConfigureAwait(false);
                            continue;
                        }
                        bool expired = elapsed >= finishAt || (multi && elapsed >= stopDue);
                        if (firstOffer != null && expired) return LobbyGroupStatus.PairIntroIncomplete;
                        bool finish = firstOffer != null || expired;
                        SkeldStepSample? firstStop = null, secondStop = null;
                        // Only the second mover may need extra time to wait for a confirmed stop.
                        // Reserve a full second for observation inside the original total deadline.
                        var window = longRoute ? TimeSpan.FromSeconds(140.9) :
                            extendedCourse ? TimeSpan.FromSeconds(65.9) : multi ? TimeSpan.FromSeconds(45.9) :
                            followCourse ? TimeSpan.FromSeconds(20.9) : routeSequence ? TimeSpan.FromSeconds(13.4) :
                            stepReturns == 1 && readyAt.Value + TimeSpan.FromSeconds(13.5) < deadline
                            ? TimeSpan.FromSeconds(12.5) : TimeSpan.FromSeconds(12);
                        // Read two independently scoped observations. Never advance to the
                        // second guest until the first has settled and both leases still match.
                        if (stepPairPid is int pid && agreedShip is uint sameShip && elapsed >= TimeSpan.FromSeconds(10)
                            && (finish || followCourse || stepReturns < targetSteps && elapsed < window))
                        {
                            var firstGuest = guests[0];
                            var secondGuest = guests[1];
                            // A late sample after a missed send window must not overwrite
                            // the reason no further command was sent.
                            bool record = routeStep && (followCourse || !finish || stepReturns == targetSteps);
                            var firstSample = readPair(pid, 1);
                            var secondSample = firstSample is null ? null : readPair(pid, 2);
                            if (record) lastCheck = secondSample is null ? RouteStepCheck.MissingSample :
                                stepReturns == 0 ? RouteStepCheck.InvalidSample : RouteStepCheck.AwaitingStop;
                            int arrivals = 0;
                            bool Matches(Guest g, SkeldStepSample sample)
                            {
                                bool match = g.Controller.CheckPairStep(g.Epoch, g.Previous!, sameShip, sample, out var check, out var reached);
                                if (match && g == firstGuest) arrivals = reached;
                                if (record && (!routeSequence || !match || g == firstGuest)) lastCheck = check;
                                return match;
                            }
                            if (firstSample is { } one && secondSample is { } two
                                && one.Stopped == (stepReturns >= 1) && two.Stopped == (!routeSequence && stepReturns == 2)
                                && Matches(firstGuest, one) && Matches(secondGuest, two))
                            {
                                token.ThrowIfCancellationRequested();
                                if (multi)
                                {
                                    if (arrivals == waypointSteps.Count + 1 && stepReturns > 0)
                                        waypointSteps.Add(stepReturns);
                                    if (arrivals != waypointSteps.Count) return LobbyGroupStatus.PairIntroIncomplete;
                                    if (lastCheck is RouteStepCheck.ConsoleInRange or RouteStepCheck.ConsoleUnavailable
                                        or RouteStepCheck.TaskRoomEntered or RouteStepCheck.WaypointsVerified or RouteStepCheck.CourseEnd or RouteStepCheck.NoClearStep)
                                        finish = true;
                                }
                                if (followCourse && (lastCheck == RouteStepCheck.WaypointTurnVerified || stepReturns == targetSteps))
                                    finish = true;
                                // One bounded re-read, with normal inbound processing before
                                // confirmation. No additional write once a candidate is seen.
                                if (checkOwnTask && firstOffer == null && lastCheck == RouteStepCheck.ConsoleInRange
                                    && one.Offer != null && elapsed + TimeSpan.FromMilliseconds(150) < finishAt
                                    && elapsed + TimeSpan.FromMilliseconds(150) < stopDue)
                                {
                                    firstOffer = one;
                                    await delay(TimeSpan.FromMilliseconds(120), token).ConfigureAwait(false);
                                    continue;
                                }
                                if (finish)
                                {
                                    stopped = followCourse ? stepReturns > 0 : stepReturns == targetSteps;
                                    if (stopped && routeSequence && !followCourse) lastCheck = RouteStepCheck.SequenceVerified;
                                    if (stopped) (firstStop, secondStop) = (one, two);
                                }
                                else if (elapsed < window)
                                {
                                    var mover = routeSequence ? firstGuest : guests[stepReturns];
                                    var cutoff = readyAt.Value + window;
                                    stepFailure = PairStepFailure.WindowClosed;
                                    if (cutoff + TimeSpan.FromSeconds(1) >= deadline
                                        || !mover.Controller.TryQueuePairStep(mover.Epoch, mover.Previous!, sameShip,
                                            routeSequence || stepReturns == 0 ? one : two, cutoff,
                                            out bool sidestep, out bool rejoined, out stepFailure))
                                        return LobbyGroupStatus.SendFailed;
                                    var moved = await mover.Controller.FlushOneAsync(mover.Epoch).ConfigureAwait(false);
                                    token.ThrowIfCancellationRequested();
                                    if (moved.Outcome != WriteOutcome.AttemptReturned)
                                    {
                                        stepFailure = moved.Outcome switch
                                        {
                                            WriteOutcome.Busy => PairStepFailure.FlushBusy,
                                            WriteOutcome.Empty => PairStepFailure.FlushEmpty,
                                            WriteOutcome.RateLimited => PairStepFailure.RateLimited,
                                            WriteOutcome.StaleOrTerminal => PairStepFailure.StaleOrTerminal,
                                            WriteOutcome.RejectedState => PairStepFailure.WriteRejected,
                                            _ => PairStepFailure.WriteFailed
                                        };
                                        return LobbyGroupStatus.SendFailed;
                                    }
                                    var returned = clock.Now - readyAt.Value;
                                    if (stepReturns == 0) stepMs.First = (int)returned.TotalMilliseconds;
                                    else if (stepReturns == 2) thirdMs = (int)returned.TotalMilliseconds;
                                    else if (stepReturns == 1)
                                    {
                                        stepMs.Second = (int)returned.TotalMilliseconds;
                                        if (!routeSequence && returned >= TimeSpan.FromSeconds(12)) finishAt = TimeSpan.FromSeconds(13.5);
                                    }
                                    ++stepReturns;
                                    if (sidestep) detourSteps.Add(stepReturns);
                                    if (rejoined) rejoinSteps.Add(stepReturns);
                                    if (multi) stopDue = returned + TimeSpan.FromSeconds(2.5);
                                    lastCheck = RouteStepCheck.AwaitingStop;
                                    if (returned >= window)
                                    {
                                        stepFailure = PairStepFailure.ReturnedLate;
                                        return LobbyGroupStatus.SendFailed;
                                    }
                                }
                            }
                        }
                        if (finish)
                        {
                            if (agreedShip is uint ship
                                && guests[0].Controller.ReadRestoredMotion(guests[0].Epoch, guests[0].Previous!, ship, out var firstTasks, firstStop, firstOffer) is { } firstPose
                                && guests[1].Controller.ReadRestoredMotion(guests[1].Epoch, guests[1].Previous!, ship, out var secondTasks, secondStop) is { } secondPose
                                && clock.Now < deadline && !token.IsCancellationRequested)
                            {
                                motion = (firstPose, secondPose);
                                if (observeTasks) taskCounts = (firstTasks, secondTasks);
                                return LobbyGroupStatus.PairIntroObserved;
                            }
                            return LobbyGroupStatus.PairIntroIncomplete;
                        }
                        await delay(TimeSpan.FromMilliseconds(10), token).ConfigureAwait(false);
                        continue;
                    }
                    if (firstStart.HasValue && clock.Now - firstStart.Value >= TimeSpan.FromSeconds(4))
                        return readyGroup ? LobbyGroupStatus.GroupShipTimeout : LobbyGroupStatus.PairShipTimeout;
                    uint? observed = null;
                    bool complete = true;
                    foreach (var g in guests)
                    {
                        if (g.Controller.ReadPairShip(g.Epoch, g.Previous!) is not uint candidate)
                        {
                            complete = false;
                            continue;
                        }
                        if ((observed ?? agreedShip) is uint known && candidate != known)
                            return LobbyGroupStatus.RosterMismatch;
                        observed = candidate;
                    }
                    if (complete && observed is uint a)
                    {
                        if (!readyPair) return LobbyGroupStatus.PairShipObserved;
                        agreedShip = a;
                        // One write per pass. Drain all queues and recheck all bindings before the next send.
                        var guest = guests[readyReturned];
                        var shipDeadline = firstStart!.Value + TimeSpan.FromSeconds(4);
                        token.ThrowIfCancellationRequested();
                        if (!guest.Controller.TryQueuePairReady(guest.Epoch, guest.Previous!, a,
                            shipDeadline < deadline ? shipDeadline : deadline)) return LobbyGroupStatus.SendFailed;
                        var sent = await guest.Controller.FlushOneAsync(guest.Epoch).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        if (sent.Outcome != WriteOutcome.AttemptReturned) return LobbyGroupStatus.SendFailed;
                        if (++readyReturned == count)
                        {
                            readyAt = clock.Now;
                            deadline = start + TimeSpan.FromSeconds(groupCourse ? 54.5 : readyGroup ? 44.5 : longRoute ? 159.5 : extendedCourse ? 84.5 : multi ? 64.5 : followCourse ? 39.5 : 29.5);
                        }
                    }
                }
                else if (views.Count != guests.Count) stable = null;
                else
                {
                    var first = views[0];
                    var ids = views.Select(v => v.Self).Append(first.Host).ToHashSet();
                    // The first complete roster pins existing seats. Never adopt a later
                    // arrival as an incumbent or include it in the set of controlled guests.
                    incumbents ??= first.Members.Select(m => m.Client).Where(id => !ids.Contains(id)).ToHashSet();
                    if (ids.Count != guests.Count + 1 || incumbents.Count != existingGuests || ids.Overlaps(incumbents))
                        return LobbyGroupStatus.RosterMismatch;
                    ids.UnionWith(incumbents);
                    if (!ids.SetEquals(first.Members.Select(m => m.Client))
                        || views.Any(v => v.Host != first.Host || !v.Members.SequenceEqual(first.Members)))
                        return LobbyGroupStatus.RosterMismatch;
                    for (int i = 0; i < guests.Count; ++i) guests[i].Previous = views[i];
                    if (identify)
                    {
                        var newest = guests[^1];
                        var identity = views[^1].Identity;
                        if (views.Take(views.Count - 1).Any(v => v.Identity != TransportController.Presentation.Confirmed)
                            || identity is TransportController.Presentation.Invalid or TransportController.Presentation.Unrequested)
                            return LobbyGroupStatus.IdentityMismatch;
                        pendingIdentity = identity != TransportController.Presentation.Confirmed;
                        if (pendingIdentity)
                        {
                            stable = null;
                            if (clock.Now >= nextCosmetic && identity is TransportController.Presentation.NeedName
                                or TransportController.Presentation.NeedColor)
                            {
                                token.ThrowIfCancellationRequested();
                                var c = newest.Controller;
                                var actor = views[^1].Actor;
                                bool queued = identity == TransportController.Presentation.NeedName
                                    ? c.TryQueueLocalName(newest.Epoch, actor)
                                    : c.TryQueueLocalColor(newest.Epoch, actor);
                                if (queued)
                                {
                                    var sent = await c.FlushOneAsync(newest.Epoch).ConfigureAwait(false);
                                    if (sent.Outcome != WriteOutcome.AttemptReturned) return LobbyGroupStatus.SendFailed;
                                    nextCosmetic = clock.Now + TransportLimits.MinSendInterval;
                                }
                                else if (c.Snapshot.InboundCount == 0) return LobbyGroupStatus.SendFailed;
                            }
                            await delay(TimeSpan.FromMilliseconds(10), token).ConfigureAwait(false);
                            continue;
                        }
                    }
                    matched = guests.Count;
                    stable ??= clock.Now;
                    if (observePair && matched == count && clock.Now - stable >= TimeSpan.FromMilliseconds(300))
                    {
                        token.ThrowIfCancellationRequested();
                        if (!guests.All(g => g.Controller.ArmPairStart(g.Epoch, g.Previous!)))
                            return LobbyGroupStatus.RosterMismatch;
                        armed = true;
                    }
                    else if (matched == count && clock.Now - stable >= TimeSpan.FromSeconds(5))
                    {
                        token.ThrowIfCancellationRequested();
                        if (guests.All(g => g.Controller.ReadLocalLobby(g.Epoch) is { } final
                            && (!identify || final.Identity == TransportController.Presentation.Confirmed)
                            && final.Actor == g.Previous!.Actor && final.Host == first.Host && final.Self == g.Previous.Self
                            && final.Seats == seats && final.Members.SequenceEqual(first.Members)))
                            return LobbyGroupStatus.Stable;
                        stable = null;
                    }
                    if (matched < count && clock.Now - stable >= TimeSpan.FromMilliseconds(300)) add = true;
                }
                await delay(TimeSpan.FromMilliseconds(10), token).ConfigureAwait(false);
            }
            if (readyGroup && armed)
                return readyAt.HasValue ? LobbyGroupStatus.GroupIntroIncomplete :
                    firstStart.HasValue ? LobbyGroupStatus.GroupShipTimeout : LobbyGroupStatus.GroupStartTimeout;
            if (readyAt.HasValue) return LobbyGroupStatus.PairIntroIncomplete;
            if (armed) return firstStart.HasValue ? LobbyGroupStatus.PairShipTimeout : LobbyGroupStatus.PairStartTimeout;
            if (pendingIdentity) return LobbyGroupStatus.IdentityTimeout;
            return scenes < connected ? LobbyGroupStatus.Joining : matched < count ? LobbyGroupStatus.Binding : LobbyGroupStatus.Deadline;

            async Task<bool> ObserveGroupSteps(int pid, uint ship, TimeSpan ready, bool final)
            {
                var cutoff = ready + finishAt - TimeSpan.FromSeconds(1.5);
                if (!final && (stepReturns == count * groupSteps || clock.Now >= cutoff || cutoff + TimeSpan.FromSeconds(1) >= deadline))
                    return true;
                for (int offset = 0; offset < count; ++offset)
                {
                    token.ThrowIfCancellationRequested();
                    int i = (nextGuest + offset) % count;
                    if (groupMoves[i] == groupSteps && !final) continue;
                    if (clock.Now >= (final ? deadline : cutoff)
                        || !guests.All(g => g.Controller.ReadPairShip(g.Epoch, g.Previous!, restored: true) == ship)) break;
                    var g = guests[i];
                    var sample = readPair(pid, i + 1);
                    if (final)
                    {
                        // Diagnose unserved guests without ever reopening the send window.
                        if (sample == null) lastCheck = RouteStepCheck.MissingSample;
                        else if (sample.Stopped != (groupMoves[i] > 0)) lastCheck = RouteStepCheck.EndpointMismatch;
                        else if (g.Controller.CheckPairStep(g.Epoch, g.Previous!, ship, sample, out var reason, out _)
                            && groupMoves[i] == groupSteps) ++groupStops;
                        else lastCheck = reason;
                        continue;
                    }
                    if (sample == null || sample.Stopped != (groupMoves[i] > 0)
                        || groupCourse && sample.SettledSteps != groupMoves[i]) continue;
                    token.ThrowIfCancellationRequested();
                    // Validate under the queue lock once. Pending input can only defer
                    // an unqueued move. Never retry a flush or reuse the old sample.
                    if (!g.Controller.TryQueuePairStep(g.Epoch, g.Previous!, ship, sample, cutoff, out bool detour, out _, out stepFailure))
                    {
                        if (stepFailure == PairStepFailure.InboundPending && ++pendingReads[i] <= 3) break;
                        if (stepFailure is PairStepFailure.InvalidSample or PairStepFailure.RecheckFailed) continue;
                        return false;
                    }
                    var sent = await g.Controller.FlushOneAsync(g.Epoch).ConfigureAwait(false);
                    if (sent.Outcome != WriteOutcome.AttemptReturned)
                    {
                        stepFailure = sent.Outcome switch
                        {
                            WriteOutcome.Busy => PairStepFailure.FlushBusy,
                            WriteOutcome.Empty => PairStepFailure.FlushEmpty,
                            WriteOutcome.RateLimited => PairStepFailure.RateLimited,
                            WriteOutcome.StaleOrTerminal => PairStepFailure.StaleOrTerminal,
                            WriteOutcome.RejectedState => PairStepFailure.WriteRejected,
                            _ => PairStepFailure.WriteFailed
                        };
                        return false;
                    }
                    ++groupMoves[i];
                    pendingReads[i] = 0;
                    nextGuest = (i + 1) % count;
                    if (detour) detourSteps.Add(stepReturns + 1);
                    ++stepReturns;
                    if (clock.Now >= cutoff)
                    {
                        stepFailure = PairStepFailure.ReturnedLate;
                        return false;
                    }
                    // Pump the other guests' inbound queues before the next move.
                    // A host may relay this step to every peer immediately.
                    break;
                }
                return true;
            }
        }
    }
}
