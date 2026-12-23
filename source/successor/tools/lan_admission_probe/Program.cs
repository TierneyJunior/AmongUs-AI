using System.Globalization;
using EHR.LightweightTransport;
using EHR.LightweightTransport.Hazel;

// No discovery, automatic startup, configuration-file/environment read, account access or logs.
// This tool is run explicitly on the operator's machine, not by CI or bridge startup.
var address = "127.0.0.1";
var port = 0;
int? lobbyGuests = null;
int existingGuests = 0, reserveSeats = 0;
bool identifyGuests = false;
bool observePair = false;
bool readyPair = false;
bool readyGroup = false;
int? stepGroupPid = null;
int groupSteps = 1;
bool observeTasks = false;
bool routeStep = false;
bool assistInitialTasks = false;
bool routeSequence = false;
bool routeStrides = false;
bool followCourse = false;
int courseWaypoints = 0;
bool avoidObstacles = false;
bool extendedCourse = false;
bool taskRoom = false;
bool approachConsole = false;
bool longRoute = false;
bool checkOwnTask = false;
int? stepPairPid = null;
var enable = false;
var confirmed = false;
var observe = false;
var checkName = false;
var observeStart = false;
var checkColor = false;
var observeShip = false;
var sendReady = false;
var observeAfterReady = false;
int? walkHostPid = null;
int? compareSkeldPid = null;
int? stepSkeldPid = null;
var seen = new HashSet<string>(StringComparer.Ordinal);
if (args.Length == 1 && args[0] == "--help")
{
    Console.WriteLine("VM test only. --observe-pair-tasks requires --ready-pair. Check both own Skeld assignments after restoration. No task actions.");
    Console.WriteLine("VM test only. --route-pair-step requires --observe-pair-tasks, --step-pair-pid and the route observer. Replace each left step with one clear 0.10-unit step toward an own waypoint.");
    Console.WriteLine("VM test only. --assist-initial-tasks requires --route-pair-step and the V2 host observer. Use verified own initial tasks for routing only. Completion counts remain native.");
    Console.WriteLine("VM test only. --route-sequence requires --assist-initial-tasks and the V3 observer. Up to three steps by the first guest while the second stays still.");
    Console.WriteLine("VM test only. Add --route-strides to --route-sequence with the V4 observer for 0.10 to 0.30 unit steps.");
    Console.WriteLine("VM test only. --follow-course requires --route-strides and V5. Stop after a waypoint and verified turn, at most 12 steps in a 40-second session.");
    Console.WriteLine("VM test only. Add --course-waypoints <2..5> to --follow-course with V6. At most 40 steps in 65 seconds. Stop on a blocked route or missing stop.");
    Console.WriteLine("VM test only. --avoid-obstacles requires --course-waypoints and V7 by default. Allow up to eight cleared detour steps within the same 40-step budget.");
    Console.WriteLine("VM test only. --extended-course requires --avoid-obstacles and V8. Up to 64 moves and 85 seconds total.");
    Console.WriteLine("VM test only. --task-room replaces --course-waypoints N. Requires --extended-course, --follow-course and V9. Stop inside the planned task start room.");
    Console.WriteLine("VM test only. --approach-console requires --task-room and V10 by default. Approach the assigned console within the same limits. No interaction.");
    Console.WriteLine("VM test only. --long-route requires --approach-console and V11 by default. At most 160 moves in 160 seconds, no interaction.");
    Console.WriteLine("Add --check-own-task to --long-route with V13 to match the mover's task and preview an input path across two samples. No console use.");
    Console.WriteLine("VM test only. --step-pair-pid <pid> requires --ready-pair and a cooperating Windows host. One assisted left step per guest, 13 to 13.5 seconds of observation after Ready.");
    Console.WriteLine("Experimental LAN admission only. No gameplay, public-server or account route.");
    Console.WriteLine("VM test only. --lobby-guests <1..14> requires both opt-ins and --port 22023. Verify free seats before use. The host may start alone.");
    Console.WriteLine("Lobby only. --existing-guests <1..13> excludes the host. --reserve-seats <1..13> leaves extra room for people. Both default to zero. Keep the roster stable.");
    Console.WriteLine("Add --identify-guests only with --lobby-guests to request one distinct label and color per assigned guest. Use a red host.");
    Console.WriteLine("VM test only. --ready-group requires --identify-guests and --lobby-guests <1..14>. Start with the host alone. Observe all guests for 15 seconds after Ready within 45 seconds. Stationary by default.");
    Console.WriteLine("VM test only. Add --step-group-pid <pid> to --ready-group with the group observer for one assisted task-directed step per guest.");
    Console.WriteLine("Add --group-steps <2..12> with the separate group stride observer for repeated moves within 55 seconds.");
    Console.WriteLine("VM test only. --observe-pair-start requires --lobby-guests 2 and --identify-guests. Wait for host Start and matching Skeld spawns within 14 seconds. No Ready or movement.");
    Console.WriteLine("VM test only. Add --ready-pair to --observe-pair-start for one Ready per client after ship agreement. Observe 12 seconds after both sends within 30 seconds. No movement.");
    Console.WriteLine("Use --attempt-native-lan --confirm-private-test --port <local host port> [--target <private numeric IPv4>]. Target defaults to loopback. May report advertised seats.");
    Console.WriteLine("VM test only. --observe-host-start with --observe-binding and --check-bot-name on loopback port 22023 waits up to 12 seconds for a transition, then disconnects. No walking or Ready.");
    Console.WriteLine("Optional --observe-binding holds a verified Local identity for five seconds within the original time limit.");
    Console.WriteLine("With --observe-binding, --check-bot-name requests EHRAI01 once for this client on loopback only.");
    Console.WriteLine("With --observe-host-start, --check-bot-color requests color 1 once from the host after the own name reply.");
    Console.WriteLine("With --check-bot-color, --observe-skeld-ship waits up to 4 seconds after start for a validated Skeld spawn, within the 15-second total limit.");
    Console.WriteLine("VM test only. --send-local-ready requires --observe-skeld-ship. One reliable Ready after verified spawn. A returned send does not prove host acceptance.");
    Console.WriteLine("VM test only. --observe-after-ready requires --send-local-ready. Allow up to 16 seconds for Start and listen for 12 seconds after Ready within a 30-second total limit. No additional actions.");
    Console.WriteLine("VM test only. --walk-host-pid <pid> additionally requires both flags and the cooperating Windows Local observer on port 22023. Up to four short lobby steps.");
    Console.WriteLine("VM test only. --compare-skeld-pid <pid> requires --observe-after-ready. Compare the assigned transform sequence with a cooperating Windows Local observer. No movement.");
    Console.WriteLine("VM test only. --step-skeld-pid <pid> requires --observe-after-ready and a cooperating Windows observer. One 0.1-unit left step at most. After sending, observe until 13 seconds after Ready within the same total limit. Incompatible with --compare-skeld-pid.");
    return 0;
}
for (var index = 0; index < args.Length; index++)
{
    var flag = args[index];
    if (!seen.Add(flag)) return Refuse();
    switch (flag)
    {
        case "--attempt-native-lan": enable = true; break;
        case "--confirm-private-test": confirmed = true; break;
        case "--identify-guests": identifyGuests = true; break;
        case "--observe-pair-start": observePair = true; break;
        case "--ready-pair": readyPair = true; break;
        case "--ready-group": readyGroup = true; break;
        case "--observe-pair-tasks": observeTasks = true; break;
        case "--route-pair-step": routeStep = true; break;
        case "--assist-initial-tasks": assistInitialTasks = true; break;
        case "--route-sequence": routeSequence = true; break;
        case "--route-strides": routeStrides = true; break;
        case "--follow-course": followCourse = true; break;
        case "--avoid-obstacles": avoidObstacles = true; break;
        case "--extended-course": extendedCourse = true; break;
        case "--task-room": taskRoom = true; break;
        case "--approach-console": approachConsole = true; break;
        case "--long-route": longRoute = true; break;
        case "--check-own-task": checkOwnTask = true; break;
        case "--course-waypoints" when index + 1 < args.Length:
            if (!int.TryParse(args[++index], NumberStyles.None, CultureInfo.InvariantCulture, out courseWaypoints)
                || courseWaypoints is < 2 or > 5) return Refuse();
            break;
        case "--group-steps" when index + 1 < args.Length:
            if (!int.TryParse(args[++index], NumberStyles.None, CultureInfo.InvariantCulture, out groupSteps)
                || groupSteps is < 2 or > 12) return Refuse();
            break;
        case "--step-group-pid" when index + 1 < args.Length:
            if (!OperatingSystem.IsWindows() || !int.TryParse(args[++index], NumberStyles.None,
                CultureInfo.InvariantCulture, out var groupPid) || groupPid <= 0) return Refuse();
            stepGroupPid = groupPid;
            break;
        case "--step-pair-pid" when index + 1 < args.Length:
            if (!OperatingSystem.IsWindows() || !int.TryParse(args[++index], NumberStyles.None,
                CultureInfo.InvariantCulture, out var pairPid) || pairPid <= 0) return Refuse();
            stepPairPid = pairPid;
            break;
        case "--lobby-guests" when index + 1 < args.Length:
            if (!int.TryParse(args[++index], NumberStyles.None, CultureInfo.InvariantCulture, out var guests)
                || guests is < 1 or > 14) return Refuse();
            lobbyGuests = guests;
            break;
        case "--existing-guests" or "--reserve-seats" when index + 1 < args.Length:
            if (!int.TryParse(args[++index], NumberStyles.None, CultureInfo.InvariantCulture, out var seats)
                || seats is < 1 or > 13) return Refuse();
            if (flag == "--existing-guests") existingGuests = seats;
            else reserveSeats = seats;
            break;
        case "--observe-binding": observe = true; break;
        case "--check-bot-name": checkName = true; break;
        case "--observe-host-start": observeStart = true; break;
        case "--check-bot-color": checkColor = true; break;
        case "--observe-skeld-ship": observeShip = true; break;
        case "--send-local-ready": sendReady = true; break;
        case "--observe-after-ready": observeAfterReady = true; break;
        case "--step-skeld-pid" when index + 1 < args.Length:
            if (!OperatingSystem.IsWindows() || !int.TryParse(args[++index], NumberStyles.None,
                CultureInfo.InvariantCulture, out var stepPid) || stepPid <= 0) return Refuse();
            stepSkeldPid = stepPid;
            break;
        case "--compare-skeld-pid" when index + 1 < args.Length:
            if (!OperatingSystem.IsWindows() || !int.TryParse(args[++index], NumberStyles.None,
                CultureInfo.InvariantCulture, out var cursorPid) || cursorPid <= 0) return Refuse();
            compareSkeldPid = cursorPid;
            break;
        case "--walk-host-pid" when index + 1 < args.Length:
            if (!OperatingSystem.IsWindows() || !int.TryParse(args[++index], NumberStyles.None,
                CultureInfo.InvariantCulture, out var pid) || pid <= 0) return Refuse();
            walkHostPid = pid;
            break;
        case "--target" when index + 1 < args.Length: address = args[++index]; break;
        case "--port" when index + 1 < args.Length:
            if (!int.TryParse(args[++index], NumberStyles.None, CultureInfo.InvariantCulture, out port)) return Refuse();
            break;
        default: return Refuse();
    }
}
using var cancellation = new CancellationTokenSource();
ConsoleCancelEventHandler cancel = (_, input) => { input.Cancel = true; cancellation.Cancel(); };
Console.CancelKeyPress += cancel;
try
{
    if (lobbyGuests is int count)
    {
        if (!enable || !confirmed || seen.Count != 4 + (identifyGuests ? 1 : 0) + (observePair ? 1 : 0) + (readyPair ? 1 : 0)
            + (stepPairPid.HasValue ? 1 : 0) + (observeTasks ? 1 : 0) + (routeStep ? 1 : 0)
            + (existingGuests > 0 ? 1 : 0) + (reserveSeats > 0 ? 1 : 0) + (assistInitialTasks ? 1 : 0)
            + (routeSequence ? 1 : 0) + (routeStrides ? 1 : 0)
            + (followCourse ? 1 : 0) + (courseWaypoints > 0 ? 1 : 0)
            + (avoidObstacles ? 1 : 0) + (extendedCourse ? 1 : 0) + (taskRoom ? 1 : 0) + (approachConsole ? 1 : 0)
            + (longRoute ? 1 : 0) + (checkOwnTask ? 1 : 0)
            + (readyGroup ? 1 : 0) + (stepGroupPid.HasValue ? 1 : 0) + (groupSteps > 1 ? 1 : 0)
            || (groupSteps > 1 && !stepGroupPid.HasValue)
            || (stepGroupPid.HasValue && !readyGroup)
            || (readyGroup && (!identifyGuests || observePair || readyPair || existingGuests != 0 || reserveSeats != 0))
            || (checkOwnTask && !longRoute)
            || (longRoute && !approachConsole)
            || (approachConsole && !taskRoom)
            || (extendedCourse && !avoidObstacles)
            || (avoidObstacles && courseWaypoints == 0 && !taskRoom)
            || (taskRoom && (!extendedCourse || !followCourse || courseWaypoints != 0))
            || (courseWaypoints != 0 && (!followCourse || courseWaypoints is < 2 or > 5))
            || (followCourse && !routeStrides)
            || (routeStrides && !routeSequence)
            || (routeSequence && !assistInitialTasks) || (assistInitialTasks && !routeStep)
            || count + existingGuests + reserveSeats > 14
            || (observePair && (existingGuests != 0 || reserveSeats != 0))
            || (routeStep && (!observeTasks || !stepPairPid.HasValue))
            || (observeTasks && !readyPair) || (stepPairPid.HasValue && !readyPair) || (readyPair && !observePair)
            || port != 22023 || (observePair && (count != 2 || !identifyGuests))) return Refuse();
        var group = await ExperimentalLanAdmission.RunLobbyAsync(enable, confirmed, port, count, cancellation.Token,
            identifyGuests, observePair, readyPair, stepPairPid, observeTasks, routeStep, existingGuests, reserveSeats,
            assistInitialTasks, routeSequence, routeStrides, followCourse, courseWaypoints, avoidObstacles, extendedCourse, taskRoom, approachConsole, longRoute, checkOwnTask, readyGroup, stepGroupPid, groupSteps);
        Console.WriteLine($"Lobby: {group.Status}; Connected: {group.Connections}; Scenes: {group.Scenes}; Matched: {group.MatchedGuests}; Seats: {group.Seats}; Issue: {group.Issue}; Drained: {group.Drained}");
        if (readyPair || readyGroup) Console.WriteLine($"Ready sends returned: {group.ReadyReturned}");
        if (stepGroupPid.HasValue)
            Console.WriteLine($"Group step sends returned: {group.StepReturns}; Verified stops: {group.GroupStops}");
        if (stepGroupPid.HasValue && group.DetourSteps.Count > 0)
            Console.WriteLine($"Group sidesteps: {group.DetourSteps.Count}");
        if (stepGroupPid.HasValue && group.LastRouteCheck is { } finalCheck)
            Console.WriteLine($"Last unresolved group check: {finalCheck}");
        if (stepGroupPid.HasValue && group.StepFailure is { } groupFailure)
            Console.WriteLine($"Group step failure: {groupFailure}");
        if (readyGroup)
            return (!stepGroupPid.HasValue || group.StepReturns == count * groupSteps && group.GroupStops == count)
                && group.Status == LobbyGroupStatus.GroupIntroObserved && group.Drained
                && group.MatchedGuests == count && group.ReadyReturned == count ? 0 : 2;
        if (group.PairMotion is { } motion) Console.WriteLine($"Own motion after Ready: {motion.First}, {motion.Second}");
        if (stepPairPid.HasValue) Console.WriteLine($"Assisted step sends returned: {group.StepReturns}; Both stopped: {group.PairStopped}");
        if (group.StepFailure is { } failure) Console.WriteLine($"Step failure: {failure}");
        bool stepsVerified = approachConsole
            ? group.PairStopped && group.StepReturns >= 1 && group.StepReturns <= (longRoute ? 160 : 64)
                && group.LastRouteCheck == RouteStepCheck.ConsoleInRange
                && group.PairTasks is { First: { RouteAvailable: true, InTaskRoom: true, InConsoleRange: true } }
            : taskRoom
            ? group.PairStopped && group.StepReturns is >= 1 and <= 64
                && group.LastRouteCheck == RouteStepCheck.TaskRoomEntered
                && group.PairTasks is { First.RouteAvailable: true }
            : courseWaypoints > 0
            ? group.PairStopped && group.StepReturns >= 2 && group.StepReturns <= (extendedCourse ? 64 : 40)
                && group.WaypointSteps.Count >= courseWaypoints
                && group.LastRouteCheck == RouteStepCheck.WaypointsVerified
            : followCourse
            ? group.PairStopped && group.StepReturns is >= 2 and <= 12 && group.LastRouteCheck == RouteStepCheck.WaypointTurnVerified
            : group.PairStopped && group.StepReturns == (routeSequence ? 3 : 2)
            && (!routeSequence || group.LastRouteCheck == RouteStepCheck.SequenceVerified);
        if (routeStep) Console.WriteLine($"Route steps verified: {stepsVerified}");
        if (assistInitialTasks) Console.WriteLine("Route task source: host-verified initial tasks required");
        if (routeStep && group.LastRouteCheck is { } check) Console.WriteLine($"Last route check: {check}");
        if (taskRoom)
            Console.WriteLine($"Task room entered: {group.PairStopped && group.PairTasks is { First.InTaskRoom: true }}; Arrival steps: {string.Join(", ", group.WaypointSteps)}");
        else if (courseWaypoints > 0)
            Console.WriteLine($"Waypoint target: {courseWaypoints}; Arrival steps: {string.Join(", ", group.WaypointSteps)}");
        else if (followCourse) Console.WriteLine("Course test: waypoint and axis change required");
        if (approachConsole) Console.WriteLine($"Assigned console in range: {stepsVerified}");
        bool matchedTask = stepsVerified && group.PairTasks is { First.OwnTaskMatched: true, Second.OwnTaskMatched: false };
        if (checkOwnTask) Console.WriteLine($"Own task matched twice: {matchedTask}");
        bool preview = matchedTask && group.PairTasks is { First.InputPreviewAvailable: true, Second.InputPreviewAvailable: false };
        if (checkOwnTask) Console.WriteLine($"Own input path matched (dry run only): {preview}");
        if (avoidObstacles) Console.WriteLine($"Detour sends: {string.Join(", ", group.DetourSteps)}");
        if (avoidObstacles) Console.WriteLine($"Rejoin sends: {string.Join(", ", group.RejoinSteps)}");
        else if (routeSequence)
            Console.WriteLine($"Single mover step times (ms): {group.StepReturnMs.First}, {group.StepReturnMs.Second}, {group.ThirdStepMs}");
        else if (group.StepReturns > 0) Console.WriteLine($"Step returns after Ready (ms): {group.StepReturnMs.First}, {(group.StepReturns == 2 ? group.StepReturnMs.Second.ToString(CultureInfo.InvariantCulture) : "none")}");
        if (group.PairTasks is { } tasks)
        {
            static string CountText(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "unknown";
            Console.WriteLine($"Own tasks assigned: {CountText(tasks.First.Assigned)}, {CountText(tasks.Second.Assigned)}");
            Console.WriteLine($"Own tasks completed: {CountText(tasks.First.Completed)}, {CountText(tasks.Second.Completed)}");
            if (routeSequence && group.PairStopped)
                Console.WriteLine($"Mover room preview: {tasks.First.RouteAvailable}");
            else if (group.PairStopped)
                Console.WriteLine($"Guests with room previews: {(tasks.First.RouteAvailable ? 1 : 0) + (tasks.Second.RouteAvailable ? 1 : 0)} of 2");
            if (taskRoom && group.PairStopped && tasks.First.Approach is { } a)
                Console.WriteLine($"Route estimate (milli): leg={a.WaypointGap} remaining={a.RouteLeft} blocked={a.BlockedAxes}/{a.DirectAxes} trail={a.TrailSteps} closest={a.BestTrailGap}");
        }
        var goal = readyPair ? LobbyGroupStatus.PairIntroObserved : observePair ? LobbyGroupStatus.PairShipObserved : LobbyGroupStatus.Stable;
        return group.Status == goal && group.Drained && group.ReadyReturned == (readyPair ? 2 : 0)
            && (!observeTasks || group.PairTasks is { First.Assigned: > 0, Second.Assigned: > 0 })
            && (!stepPairPid.HasValue || stepsVerified) && (!checkOwnTask || preview) ? 0 : 2;
    }
    if (readyGroup || stepGroupPid.HasValue || groupSteps != 1) return Refuse();
    if (courseWaypoints != 0) return Refuse();
    if (avoidObstacles) return Refuse();
    if (extendedCourse) return Refuse();
    if (taskRoom) return Refuse();
    if (longRoute) return Refuse();
    if (checkOwnTask) return Refuse();
    if (approachConsole) return Refuse();
    if (followCourse) return Refuse();
    if (routeStrides) return Refuse();
    if (routeSequence) return Refuse();
    if (assistInitialTasks) return Refuse();
    if (existingGuests != 0 || reserveSeats != 0) return Refuse();
    if (identifyGuests || observePair || readyPair || stepPairPid.HasValue || observeTasks || routeStep) return Refuse();
    var report = await ExperimentalLanAdmission.RunAsync(new(address, port, enable, confirmed, observe, checkName, walkHostPid, observeStart, checkColor, observeShip, sendReady, observeAfterReady, compareSkeldPid, stepSkeldPid), cancellation.Token);
    // Only bounded status fields and the advertised seat count. Never output raw inputs.
    Console.WriteLine($"Outcome: {report.Outcome}; Response issue: {report.ResponseIssue}; Protocol issue: {report.ProtocolIssue}");
    Console.WriteLine($"Transport connected: {report.TransportConnected}; Join attempt returned: {report.JoinAttemptReturned}; Joined observed: {report.JoinedObserved}; Scene attempt returned: {report.SceneAttemptReturned}; Structural own binding observed: {report.OwnedBindingObserved}; Lobby counter observed: {report.LobbyCounterObserved}; Manager options observed: {report.ManagerOptionsObserved}; Legacy settings observed: {report.LegacySettingsObserved}");
    Console.WriteLine($"Cleanup completed: {report.CleanupCompleted}; Cleanup faulted: {report.CleanupFaulted}; Gameplay enabled: {report.GameplayEnabled}; Five-second binding observed: {report.FiveSecondBindingObserved}; Name request returned: {report.NameRequestReturned}; Own name reply observed: {report.OwnNameReplyObserved}");
    if (checkName) Console.WriteLine($"Own pose evidence: {report.OwnPoseEvidence}");
    if (stepSkeldPid.HasValue) Console.WriteLine($"Skeld step attempted: {report.SkeldStepAttempted}; Step returned: {report.SkeldStepReturned}; Host observed stop: {report.SkeldStopObserved}");
    if (compareSkeldPid.HasValue) Console.WriteLine($"Skeld cursor comparison: {report.CursorComparison}");
    if (checkColor) Console.WriteLine($"Color request returned: {report.ColorRequestReturned}; Own color reply observed: {report.OwnColorReplyObserved}; Custom settings chunk observed: {report.CustomSettingsChunkObserved}");
    if (walkHostPid.HasValue) Console.WriteLine($"Walk updates returned: {report.WalkUpdatesReturned}; Host walk observed: {report.HostWalkObserved}");
    if (observeShip) Console.WriteLine($"Start notification observed: {report.StartNotificationObserved}; Start after binding ms: {report.StartAfterBindingMs}; Ship wait ms: {report.ShipWaitMs}");
    if (report.AdvertisedSeats.HasValue) Console.WriteLine($"Advertised lobby seats: {report.AdvertisedSeats}");
    if (sendReady) Console.WriteLine($"Ship validated: {report.ShipValidated}; Ready attempted: {report.ReadyAttempted}; Ready returned: {report.ReadyReturned}");
    var expected = observeAfterReady ? LanAdmissionOutcome.LocalReadyWindowCompleted
        : sendReady ? LanAdmissionOutcome.LocalReadyReturned : observeShip ? LanAdmissionOutcome.SkeldShipObserved
        : observeStart ? LanAdmissionOutcome.HostStartObserved : LanAdmissionOutcome.OwnedBindingObserved;
    return report.Outcome == expected && report.CleanupCompleted && !report.CleanupFaulted
        && (!compareSkeldPid.HasValue || report.CursorComparison == LanCursorComparison.Current)
        && (!stepSkeldPid.HasValue || report.SkeldStopObserved) ? 0 : 2;
}
finally { Console.CancelKeyPress -= cancel; }

static int Refuse()
{
    Console.Error.WriteLine("Invalid arguments. Use --help; no connection was attempted.");
    return 2;
}
