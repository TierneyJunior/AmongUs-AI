using System.Runtime.Versioning;
using EHR.PrivateHost;

namespace EHR.LightweightTransport;

[SupportedOSPlatform("windows")]
internal sealed partial class PrivateMatchClient
{
    private long nextGhostDeck;

    internal static bool DifferentDeck(float here, float goal) => (here > -6.19f) != (goal > -6.19f);

    // Submerged gives departed players their own floor-toggle button.
    // Walking through the dead space between the two decks is invalid.
    // Wait for the game's real floor change before starting another stride.
    private bool SwitchGhostDeck(Journey j, MatchView v, WalkSurface w, long now, ref Send? send)
    {
        if (j.GhostDeck is bool upper)
        {
            if (now - j.RideAt >= 300 && (w.Y > -6.19f) == upper &&
                Math.Abs(w.X - j.ArrivalX) < 1 && Math.Abs(w.Y - j.ArrivalY) < 1)
            {
                ResultFor(j.Request.Id, "transit", "confirmed", "ghost-deck");
                j.GhostDeck = null;
                ResumeWalk(j);
                return false;
            }
            if (now - j.RideAt > 4500) EndJourney("blocked", "deck-timeout");
            return true;
        }
        if (!DifferentDeck(w.Y, j.Goal.Y)) return false;
        bool top = j.Goal.Y > -6.19f;
        float target = w.Y + (top ? 48.119f : -48.119f);
        if (mapClient is not { HasSubmerged: true, Accepted: true } || modules?.Submarine != true ||
            !peer.InMotionRange(w.X, target) || j.Transfers >= 2)
        { EndJourney("blocked", "deck-unavailable"); return true; }
        if (now < nextGhostDeck || now - v.Tick is < 0 or > 150 || peer.Meeting != 0 ||
            map.ReadMatch(slot)?.Revision != v.Revision || incoming.Reader.TryPeek(out _)) return true;
        send = new Send(peer.GhostDeck(top, ++floorSerial));
        j.GhostDeck = top;
        j.ArrivalX = w.X;
        j.ArrivalY = target;
        j.RideAt = now;
        j.Transfers++;
        nextGhostDeck = now + 1600;
        ResultFor(j.Request.Id, "transit", "sent", "ghost-deck");
        return true;
    }

    private readonly Dictionary<(TransferKind, int), long> unavailable = new();

    private TransferStop[]? AvailableTransfers(WalkSurface w, long now) => w.Transfers?
        .Where(t => t.Valid && unavailable.GetValueOrDefault((t.Kind, t.Id)) <= now).ToArray();

    private static void ResumeWalk(Journey j)
    {
        j.Riding = null;
        j.WaitAtPanel = j.Wait = j.RideAt = j.GateHeld = 0;
        j.WaitingAt = null;
        j.LastPress = null;
        j.Gate = default;
        j.Path.Clear();
        j.Recent.Clear();
        j.At = 0;
        j.Escape = false;
    }

    internal static bool Arrived(TransferStop sent, WalkSurface feet) =>
        sent.Valid && !sent.Call && DeckGrid.InWorld(feet.X, feet.Y) &&
        (sent.ToX - feet.X) * (sent.ToX - feet.X) + (sent.ToY - feet.Y) * (sent.ToY - feet.Y) <= 6.25f &&
        (sent.X - feet.X) * (sent.X - feet.X) + (sent.Y - feet.Y) * (sent.Y - feet.Y) > 1 &&
        (sent.Kind != TransferKind.Lift || DifferentDeck(sent.Y, feet.Y)) &&
        (sent.Kind != TransferKind.Ladder || feet.Transfers?.Any(x => x.Kind == sent.Kind &&
            x.Id == sent.Id && x.Serial == unchecked((byte)(sent.Serial + 1))) == true);

    private static string TransferName(TransferStop stop) => stop.Kind switch
    {
        TransferKind.Ladder => "ladder", TransferKind.Zipline => "zipline",
        _ => stop.Call ? "call-lift" : "elevator"
    };

    private bool AwaitTransfer(Journey j, WalkSurface w, long now)
    {
        var sent = j.Riding!;
        if (now - j.RideAt < 350) return true;
        bool complete = sent.Call
            ? w.Transfers?.Any(x => x.Id == sent.Id && x.Kind == TransferKind.Lift &&
                !x.Moving && !x.Call && (x.Y > -6.19f) == (sent.Y > -6.19f)) == true
            : Arrived(sent, w);
        if (complete)
        {
            ResultFor(j.Request.Id, "transit", "confirmed", TransferName(sent));
            if (sent.Call) unavailable.Remove((sent.Kind, sent.Id));
            ResumeWalk(j);
            return false;
        }
        if (now - j.RideAt > 16500)
        {
            unavailable[(sent.Kind, sent.Id)] = now + 30000;
            EndJourney("blocked", "transit-timeout");
        }
        return true;
    }

    private bool ApproachTransfer(Journey j, MatchView v, WalkSurface w, TransferStop plan,
        long now, ref Send? send)
    {
        if (j.Transfers >= 6) { EndJourney("blocked", "transit-limit"); return true; }
        var live = w.Transfers?.FirstOrDefault(x => x.Kind == plan.Kind && x.Id == plan.Id && x.Valid);
        if (live == null || Math.Abs(live.X - plan.X) > .02f || Math.Abs(live.Y - plan.Y) > .02f ||
            live.Call != plan.Call ||
            Math.Abs(live.ToX - plan.ToX) > .02f || Math.Abs(live.ToY - plan.ToY) > .02f)
        {
            ResumeWalk(j);
            nextStride = now + 150;
            return true;
        }
        if (!live.Ready && !j.Path[^1].Near(w.X, w.Y))
        {
            j.WaitAtPanel = 0;
            return false;
        }
        if (j.WaitAtPanel == 0) j.WaitAtPanel = now;
        if (now - j.WaitAtPanel > (live.Kind == TransferKind.Lift ? 13000 : 4500))
        {
            if (plan.Kind == TransferKind.Lift)
                ResultFor(j.Request.Id, "transit", "blocked", plan.Call ? "outside-panel" : "inside-panel");
            unavailable[(plan.Kind, plan.Id)] = now + 18000;
            ResumeWalk(j);
            return true;
        }
        if (!live.Ready || live.Moving || v.Powers?.Immobile != false ||
            unavailable.GetValueOrDefault((live.Kind, live.Id)) > now ||
            now - j.WaitAtPanel < 180 || now - v.Tick is < 0 or > 150 ||
            v.Field?.Cue is { StopAxes: > 0 } ||
            (w.X - live.X) * (w.X - live.X) + (w.Y - live.Y) * (w.Y - live.Y) >
                (live.Reach + .08f) * (live.Reach + .08f) ||
            peer.Meeting != 0 || map.ReadMatch(slot)?.Revision != v.Revision ||
            incoming.Reader.TryPeek(out _)) return true;

        byte[]? command = live.Kind switch
        {
            TransferKind.Ladder => peer.Climb((byte)live.Id, (byte)live.Serial),
            TransferKind.Zipline when v.Field is { Map: >= 5 } => peer.CheckZipline(live.Id == 1),
            TransferKind.Lift when v.Field is { Map: 6, Provider: "Submerged" } => peer.SystemUse(live.Id, 2),
            _ => null
        };
        if (command == null) { EndJourney("blocked", "transit-unavailable"); return true; }
        j.Riding = live;
        j.RideAt = now;
        ++j.Transfers;
        unavailable[(live.Kind, live.Id)] = now + 8500;
        send = new Send(command);
        ResultFor(j.Request.Id, "transit", "sent", TransferName(live));
        return true;
    }
}
