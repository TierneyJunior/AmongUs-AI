using System.Runtime.Versioning;
using EHR.PrivateHost;

namespace EHR.LightweightTransport;

[SupportedOSPlatform("windows")]
internal sealed partial class PrivateMatchClient
{
    // Opening, observing and releasing belong to one guest and one action.
    // No unacknowledged panel ever yields observations to the controller.
    private sealed class CameraUse(Input cmd, long now, byte release)
    {
        internal readonly Input Request = cmd;
        internal readonly long Start = now, Until = now + cmd.Number * 1000L;
        internal readonly byte Release = release;
        internal bool Cancel, Viewed;
        internal long Closing;
    }

    private CameraUse? viewing;
    private long camerasAfter;
    // A meeting may interrupt an active console before the normal close.
    // Keep only the ownership proof. A later free-play view must still
    // show this same participant registered, otherwise send nothing.
    private sealed record DeferredClose(Identity Actor, uint Ship, long Round);
    private DeferredClose? deferredClose;

    private Send? UnregisterCamera(MatchView v, long now)
    {
        if (deferredClose is not { } pending || v.Meeting != null || peer.Meeting != 0 ||
            v.Phase != (int)RoomPhase.Playing) return null;
        if (v.Actor != pending.Actor || v.Round != pending.Round || v.Ship != pending.Ship ||
            v.Cameras is { Watching: false })
        {
            deferredClose = null;
            return null;
        }
        if (v.Cameras is not { Watching: true, Release: 2 } || now - v.Tick is < 0 or > 240 ||
            map.ReadMatch(slot)?.Revision != v.Revision) return null;
        deferredClose = null;
        ResultFor(0, "watch_cams", "sent", "transition-close");
        return new Send(peer.SecurityConsole(false, 2));
    }

    private static bool CanWatch(MatchView v) =>
        v is { Phase: (int)RoomPhase.Playing, Dead: false, Ready: true, InVent: false, Meeting: null } &&
        v.Powers != null && v.Uses?.Signals is { Blocked: false, Hold: false } s && s.Restricted != 11 &&
        v.Cameras is { Desk: { Room: 11, Id: 11, Range: >= .25f and <= 1.8f }, Release: 2 } &&
        !v.Alarms.Any(x => x.System is 3 or 8 or 14);

    internal static Station? CameraGoal(MatchView issued, MatchView v) =>
        issued.Actor == v.Actor && issued.Round == v.Round && issued.Ship == v.Ship && issued.Life == v.Life &&
        CanWatch(issued) && CanWatch(v) && !issued.Cameras!.Watching && !v.Cameras!.Watching &&
        issued.Cameras.Release == v.Cameras.Release && SameStation(issued.Cameras.Desk, v.Cameras.Desk!)
        ? v.Cameras.Desk : null;

    internal static bool WatchReady(MatchView issued, MatchView v) =>
        CameraGoal(issued, v) is { Reachable: true } && issued.Cameras!.Desk!.Reachable &&
        !v.Powers!.Immobile && v.Walk != null && Stopped(v.Walk) && v.Bodies.Length == 0;

    private Send? StartWatching(Input cmd, MatchView v, long now)
    {
        if (cmd.Target != -1 || cmd.Text.Length != 0 || cmd.Number is < 3 or > 10 ||
            now < nextInput || now < camerasAfter || viewing != null || route != null || flight != null ||
            IsBusy() || waiting.Count != 0 || peer.Meeting != 0 || now - v.Tick is < 0 or > 180 ||
            !WatchReady(cmd.Grant.Snapshot, v) || map.ReadMatch(slot)?.Revision != v.Revision) return null;
        viewing = new CameraUse(cmd, now, v.Cameras!.Release);
        camerasAfter = now + 16000;
        ResultFor(cmd.Id, cmd.Kind, "sent", "open");
        return new Send(peer.SecurityConsole(true, viewing.Release));
    }

    internal static bool WatchingOwn(MatchView issued, MatchView v) =>
        issued.Actor == v.Actor && issued.Round == v.Round && issued.Ship == v.Ship && issued.Life == v.Life &&
        CanWatch(issued) && CanWatch(v) && !issued.Cameras!.Watching && v.Cameras!.Watching &&
        issued.Cameras.Release == v.Cameras.Release && v.Cameras.Desk!.Reachable &&
        Same(issued.Cameras.Desk, v.Cameras.Desk) && !v.Powers!.Immobile && v.Walk != null && Stopped(v.Walk) &&
        v.Cameras.Images is { Length: 4 } feeds && feeds.All(x => x is { Suits.Length: <= 14, Bodies.Length: <= 15 }
            && x.Suits.All(c => c is >= 0 and <= 17) && x.Bodies.All(c => c is >= -1 and <= 17)) &&
        feeds.Select(x => x.Corridor).ToHashSet().SetEquals(
            ["Admin corridor", "MedBay corridor", "Navigation junction", "Reactor junction"]);

    private CameraImage[]? CameraFrame(MatchView v, long now) =>
        viewing is { Cancel: false, Viewed: true, Closing: 0 } w && w.Request.Grant.Epoch == pauseEpoch &&
        now < w.Until && now - v.Tick is >= 0 and <= 220 && WatchingOwn(w.Request.Grant.Snapshot, v)
            ? v.Cameras!.Images : null;

    private void FinishWatching(string outcome, string detail)
    {
        if (viewing is not { } w) return;
        ResultFor(w.Request.Id, "watch_cams", outcome, detail);
        viewing = null;
    }

    private Send? StepCameras(MatchView v, long now)
    {
        if (viewing is not { } w) return null;
        var before = w.Request.Grant.Snapshot;
        if (v.Actor != before.Actor || v.Round != before.Round || v.Ship != before.Ship ||
            v.Phase != (int)RoomPhase.Playing || v.Meeting != null || peer.Meeting != 0)
        {
            if (w.Closing == 0 && v.Actor == before.Actor && v.Round == before.Round && v.Ship == before.Ship)
                deferredClose = new(v.Actor, v.Ship, v.Round);
            FinishWatching("cancelled", "transition");
            return null;
        }
        if (w.Closing != 0)
        {
            if (v.Tick > w.Closing && v.Cameras is { Watching: false })
                FinishWatching(w.Viewed ? "confirmed" : "cancelled", w.Viewed ? "closed" : "no-feed");
            else if (now - w.Closing > 2000) FinishWatching("unknown", "close-unconfirmed");
            return null;
        }
        if (v.Cameras == null)
        {
            // Missing telemetry is not evidence of closure.
            if (now - w.Start > 2000)
            {
                deferredClose = new(v.Actor, v.Ship, v.Round);
                FinishWatching("unknown", "monitor-unavailable");
            }
            return null;
        }
        if (v.Cameras is not { Watching: true } current)
        {
            if (w.Viewed || now - w.Start > 2000) FinishWatching("cancelled", w.Viewed ? "interrupted" : "no-open");
            return null;
        }
        if (!w.Cancel && now < w.Until && v.Tick > w.Start && WatchingOwn(before, v))
        {
            if (!w.Viewed && v.Tick - w.Start >= 400)
            {
                w.Viewed = true;
                ResultFor(w.Request.Id, "watch_cams", "observed", "four-feeds");
            }
            return null;
        }
        // Closing is the only permitted cleanup. Never reuse an old
        // control, and never issue a second close on a lost receipt.
        w.Cancel = true;
        if (current.Release == w.Release && now - v.Tick is >= 0 and <= 240 &&
            map.ReadMatch(slot)?.Revision == v.Revision)
        {
            w.Closing = now;
            ResultFor(w.Request.Id, "watch_cams", "sent", "close");
            return new Send(peer.SecurityConsole(false, w.Release));
        }
        if (now > w.Until + 2000)
        {
            deferredClose = new(v.Actor, v.Ship, v.Round);
            FinishWatching("unknown", "no-close");
        }
        return null;
    }
}
