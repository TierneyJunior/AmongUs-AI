using System.Diagnostics;
using EHR.LightweightTransport;

namespace EHR.LightweightTransport.Hazel;

/// <summary>
/// Experimental native-LAN admission attempt only. This is not a playable client or general live
/// transport. The normal transport gate and all gameplay/role-output gates remain unchanged.
/// </summary>
public static class ExperimentalLanAdmission
{
    private static int active;

    public static async Task<LobbyGroupResult> RunLobbyAsync(bool enabled, bool confirmed, int port,
        int guests, CancellationToken cancellationToken, bool identify = false, bool observePair = false, bool readyPair = false,
        int? stepPairPid = null, bool observeTasks = false, bool routeStep = false,
        int existingGuests = 0, int reserveSeats = 0, bool assistInitialTasks = false, bool routeSequence = false,
        bool routeStrides = false, bool followCourse = false, int courseWaypoints = 0, bool avoidObstacles = false,
        bool extendedCourse = false, bool taskRoom = false, bool approachConsole = false, bool longRoute = false,
        bool checkOwnTask = false, bool readyGroup = false, int? stepGroupPid = null, int groupSteps = 1)
    {
        if (Interlocked.CompareExchange(ref active, 1, 0) != 0)
            return new(LobbyGroupStatus.Busy, 0, 0, 0, 0, LanProtocolIssue.None, false);
        try
        {
            return await LocalLobbyGroup.RunAsync(enabled, confirmed, port, guests, new MonotonicTransportClock(),
                DisabledHazelTransport.CreateForExperimentalLanProbe, Task.Delay, cancellationToken, identify, observePair, readyPair,
                stepPairPid, observeTasks: observeTasks, routeStep: routeStep,
                existingGuests: existingGuests, reserveSeats: reserveSeats, assistInitialTasks: assistInitialTasks,
                routeSequence: routeSequence, routeStrides: routeStrides, followCourse: followCourse,
                courseWaypoints: courseWaypoints, avoidObstacles: avoidObstacles,
                extendedCourse: extendedCourse, taskRoom: taskRoom, approachConsole: approachConsole,
                longRoute: longRoute, checkOwnTask: checkOwnTask, readyGroup: readyGroup, stepGroupPid: stepGroupPid, groupSteps: groupSteps).ConfigureAwait(false);
        }
        finally { Volatile.Write(ref active, 0); }
    }

    public static async Task<LanAdmissionReport> RunAsync(LanAdmissionRequest? request,
        CancellationToken cancellationToken = default)
    {
        // One owned socket lifetime at a time. Do not open a replacement before actual drain.
        if (Interlocked.CompareExchange(ref active, 1, 0) != 0)
            return new(LanAdmissionOutcome.ConnectFailed, false, false, false, false, true, false);
        try
        {
            return await LanAdmissionProbeRunner.RunAsync(request, new MonotonicTransportClock(),
                DisabledHazelTransport.CreateForExperimentalLanProbe, Task.Delay, cancellationToken).ConfigureAwait(false);
        }
        finally { Volatile.Write(ref active, 0); }
    }

    private sealed class MonotonicTransportClock : ITransportClock
    {
        private readonly long origin = Stopwatch.GetTimestamp();
        public TimeSpan Now => Stopwatch.GetElapsedTime(origin);
        public IDisposable Schedule(TimeSpan delay, Action callback) => new Alarm(delay, callback);

        private sealed class Alarm : IDisposable
        {
            private Action? callback;
            private readonly Timer timer;
            public Alarm(TimeSpan delay, Action callback)
            {
                if (delay < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(delay));
                this.callback = callback ?? throw new ArgumentNullException(nameof(callback));
                // Construct inert, then arm. Timer never invokes the callback inline.
                timer = new Timer(_ => Fire(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                timer.Change(delay, Timeout.InfiniteTimeSpan);
            }
            private void Fire()
            {
                var action = Interlocked.Exchange(ref callback, null);
                try { action?.Invoke(); }
                finally { timer.Dispose(); }
            }
            public void Dispose()
            {
                Interlocked.Exchange(ref callback, null);
                timer.Dispose();
            }
        }
    }
}
