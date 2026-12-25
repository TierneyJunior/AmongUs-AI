using System.Runtime.Versioning;
using EHR.LightweightPeer;
using EHR.PrivateHost;
using WalkPart = EHR.LightweightPeer.PeerCodec.WalkPart;
using Recipient = EHR.LightweightPeer.PeerCodec.PrivateRecipient;

namespace EHR.LightweightTransport;

// Coordinate only the rate and duplicate checks. Words are generated
// privately for one guest, then checked against that guest's own lobby.
internal sealed class LobbyPacing
{
    private readonly object sync = new();
    private long after, round = -1, lastTag;

    internal bool TryTake(long now, long currentRound, string line)
    {
        lock (sync)
        {
            long tag = Pose.LineTag(line);
            if (currentRound < round || now < after || tag == 0 || tag == lastTag) return false;
            round = currentRound;
            lastTag = tag;
            after = now + 3200;
            return true;
        }
    }
}

[SupportedOSPlatform("windows")]
internal sealed partial class PrivateMatchClient
{
    private readonly LobbyPacing lobbyPacing;
    private Stride? stroll;
    private float aimX, aimY;
    private long nextStroll, joinedLobby, spokeAt, spokeSerial, spokeTag;
    private long typingUntil;
    private readonly double leisure = Random.Shared.NextDouble();

    // Each guest keeps their own tempo. A long wait is likelier for some
    // players, with the same minimum rest and no faster walk packets.
    internal static int LobbyRest(double pace, double roll) =>
        3200 + (int)(roll * (3800 + 9800 * pace * pace));

    private StepHeading lastStroll;
    private long spokeAction, voiceEpoch;
    private sealed record LobbyTurn(long Id, long Epoch, long Version, long Until, string Text);
    private LobbyTurn? lobbyTurn;
    private sealed record LobbyWindow(long Round, long Epoch, long Version, long Tick, int Player, int Color,
        Recipient.Utterance[] Lines);
    private LobbyWindow? lobbyWindow;
    private string? lobbyKey;

    private void ForgetTurn(string reason)
    {
        lobbyKey = null;
        typingUntil = 0;
        if (lobbyWindow != null) ++voiceEpoch;
        lobbyWindow = null;
        if (lobbyTurn is { } queued) ResultFor(queued.Id, "lobby_chat", "cancelled", reason);
        lobbyTurn = null;
    }

    private bool CanTalk(long now) =>
        lobbyWindow is { } w && latest.Round == w.Round && latest.Phase == RoomPhase.Lobby &&
        latest.Ship == 0 && now - w.Tick is >= 0 and <= 250 && status == "lobby" &&
        BoundFor(latest) && !paused && !stopping && spokeAt == 0 && lobbyTurn == null;

    internal static bool LobbyText(string line) => line.Length is >= 2 and <= 70 &&
        char.IsAsciiLetter(line[0]) && line.All(c => char.IsAsciiLetterOrDigit(c) || " .?!,'-".Contains(c));

    private void CancelLobby(string reason)
    {
        if (stroll != null) ResultFor(0, "lobby_walk", "cancelled", reason);
        ForgetTurn(reason);
        if (spokeAt > 0) ResultFor(spokeAction, "lobby_chat", "cancelled", reason);
        stroll = null;
        joinedLobby = spokeAt = nextStroll = 0;
        lastStroll = 0;
        peer.ForgetLobby();
    }

    private bool StillWaiting(Room room, Pose ack)
    {
        var current = map.ReadRoom();
        long now = Environment.TickCount64;
        return !paused && !stopping && !peer.Started && !peer.Ended && !incoming.Reader.TryPeek(out _) &&
            current.Valid(now, pid) && current.Session == session && current.Host == host &&
            current.Members == room.Members && current.Round == room.Round &&
            current.Phase == RoomPhase.Lobby && current.Ship == 0 && now - ack.Tick is >= 0 and <= 120 &&
            map.ReadPose(slot) == ack;
    }

    // A stroll may arc once. Use the same fresh position, clearance and
    // speed checks as in a match. A closed aisle just ends the straight walk.
    internal static int LobbyExtension(Stride s, MotionSample m, float x, float y,
        out StepHeading heading, out float travel)
    {
        heading = s.Heading;
        var (dx, dy) = s.Heading.Unit();
        float offset = Math.Abs(dx * (y - s.EndY) - dy * (x - s.EndX));
        if (s.Bends == 0 && offset >= .6f && !s.LeavingContact)
        {
            int n = Bend(s, m, x, y, out var exit, out travel);
            if (n > 0)
            {
                heading = exit;
                return n;
            }
            // Keep enough of the original distance for a gentle bend.
            // Every refill is still bounded by the current straight sweep.
            float ahead = dx * (x - s.EndX) + dy * (y - s.EndY);
            if (ahead is > .29f and < .49f && m.FreeRadius >= .67f && m.Separating == 0)
            {
                n = Extension(s, m, x - dx * .17f, y - dy * .17f, out travel);
                if (n > 0) return n;
            }
        }
        return Extension(s, m, x, y, out travel);
    }

    private Send? LobbyLife(Room room, Pose ack, long now)
    {
        if (paused || stopping || !lobbySeen || peer.Ended || room.Ship != 0 || peer.Ship != 0 ||
            peer.Meeting != 0 || room.Session != session || ack.Tick <= lastFresh || ack.Sequence != 0 ||
            ack.ClearAxes is < 0 or > 3) return null;
        if (joinedLobby == 0)
        {
            joinedLobby = now;
            nextStroll = now + Random.Shared.Next(550, 2300);
        }
        if (spokeAt != 0)
        {
            if (ack.LobbySerial > spokeSerial && ack.LobbySpeech == spokeTag)
            {
                ResultFor(spokeAction, "lobby_chat", "confirmed");
                spokeAt = 0;
            }
            else if (now - spokeAt >= 3300)
            {
                ResultFor(spokeAction, "lobby_chat", "unconfirmed");
                spokeAt = 0;
            }
        }
        if ((ack.ClearAxes & Pose.TalkInLobby) == 0)
        {
            ForgetTurn("settings");
            peer.ForgetLobby();
        }
        else if (spokeAt == 0 && now - joinedLobby >= 1000)
        {
            if (lobbyWindow != null && lobbyWindow.Color != peer.LobbySuit) ForgetTurn("suit-change");
            if (lobbyWindow?.Version != peer.LobbyVersion)
            {
                typingUntil = 0;
                lobbyKey = null;
            }
            if (lobbyWindow == null || lobbyWindow.Version != peer.LobbyVersion || now - lobbyWindow.Tick >= 75)
                lobbyWindow = new(room.Round, voiceEpoch, peer.LobbyVersion, now, identity.Player, peer.LobbySuit,
                    peer.LobbyLines(now));
            if (lobbyTurn is { } proposed)
            {
                if (now > proposed.Until || proposed.Version != peer.LobbyVersion || proposed.Epoch != voiceEpoch)
                {
                    lobbyTurn = null;
                    ResultFor(proposed.Id, "lobby_chat", "expired", "context");
                }
                else if (StillWaiting(room, ack))
                {
                    lobbyTurn = null;
                    if (CanTalk(now) && LobbyText(proposed.Text) &&
                        lobbyPacing.TryTake(now, room.Round, proposed.Text))
                    {
                        spokeAction = proposed.Id;
                        spokeAt = now;
                    if (stroll is null)
                        nextStroll = Math.Max(nextStroll, now + Random.Shared.Next(950, 2250));
                        spokeSerial = ack.LobbySerial;
                        spokeTag = Pose.LineTag(proposed.Text);
                        ResultFor(spokeAction, "lobby_chat", "sent");
                        return new(peer.LobbyChat(proposed.Text));
                    }
                    ResultFor(proposed.Id, "lobby_chat", "blocked", "settings");
                }
            }
        }
        if ((ack.ClearAxes & Pose.WalkInLobby) == 0)
        {
            if (stroll != null) ResultFor(0, "lobby_walk", "cancelled", "settings");
            stroll = null;
            return null;
        }
        if (stroll is { } old && now - old.At > 2100)
        {
            ResultFor(0, "lobby_walk", "unconfirmed");
            stroll = null;
            nextStroll = now + 4500;
        }
        var m = ack.Motion;
        if (now < nextStroll || m.Frame <= 0 || m.Axes is < 0 or > 15 ||
            m.Queue is < 0 or > MotionSample.RefillWindow || m.Speed is <= 0 or > 20 ||
            m.FixedSeconds is < .005f or > .06f || !(m.X is > -23 and < 19 && m.Y is > -19 and < 7))
            return null;
        var feet = new WalkSurface(m.X, m.Y, m.Sequence, m.Axes, m.Speed, ack.StableSamples, m.Queue,
            ack.StableMilliseconds, FixedSeconds: m.FixedSeconds, Lengths: m.Lengths, Separating: m.Separating);
        if (stroll is { } s)
        {
            if (s.Correct(m.Sequence) && Stopped(feet) && s.Error(feet) <= .045f)
            {
                ResultFor(0, "lobby_walk", "confirmed", s.Bends == 0
                    ? s.ReportTenths.ToString() : $"curve-{s.ReportTenths}");
                stroll = null;
                nextStroll = now + LobbyRest(leisure, Random.Shared.NextDouble());
                return null;
            }
            int n = LobbyExtension(s, m, aimX, aimY, out var next, out float travel);
            if (n == 0 || !StillWaiting(room, ack) ||
                !PlayingBack(m, Environment.TickCount64 - ack.Tick)) return null;
            int count = PeerCodec.WalkSamples(n, m.Speed, m.FixedSeconds, WalkPart.Continue);
            bool round = next != s.Heading;
            stroll = round ? Turned(s, m, next, n, travel, now, count, true) :
                s with { Hundredths = s.Hundredths + n, StreamSamples = s.Samples + count,
                    LastTravel = travel, LastFrame = m.Frame, At = now };
            lastStroll = next;
            return new(peer.LobbyWalk(unchecked((ushort)(m.Sequence + 1)), s.EndX, s.EndY, next,
                n, m.Speed, m.FixedSeconds, WalkPart.Continue, round ? s.Heading : 0), DeliveryKind.Unreliable);
        }
        // Keep sampling and finishing an active stride while the guest
        // thinks. Only defer the start of a new one. No visible typing
        // indicator or text is sent to other players.
        if (now < typingUntil || spokeAt != 0 || !Stopped(feet)) return null;
        // Prefer a clear lane over tiny shuffles. A fresh cast and observed
        // travel are required for every refill, using the in-match walker.
        StepHeading heading = 0;
        int start = 0;
        double best = -1;
        foreach (var direction in Enum.GetValues<StepHeading>())
        {
            int free = feet.Clear((int)direction);
            if (free < 5 && (feet.Separating & (int)direction) == 0) continue;
            int opening = Opening(feet, direction, free);
            if (opening == 0) continue;
            var (dx, dy) = direction.Unit();
            if (!(m.X + dx * .1f * opening is > -23 and < 19 && m.Y + dy * .1f * opening is > -19 and < 7))
                continue;
            double score = Random.Shared.NextDouble() + free * .045 + (direction == lastStroll ? 0 : .35);
            if (score <= best) continue;
            best = score;
            start = opening;
            heading = direction;
        }
        if (start == 0) { nextStroll = now + 1150; return null; }
        if (!StillWaiting(room, ack)) return null;
        var (ux, uy) = heading.Unit();
        int span = Random.Shared.Next(13, 33);
        int across = 0;
        if (span >= 20 && span - start >= 10 && feet.Separating == 0 && Random.Shared.Next(2) == 0)
        {
            // Split the existing distance allowance. If the turn never
            // clears, there is no second launch to catch up to this point.
            across = Random.Shared.Next(7, Math.Min(14, span - start - 2));
            if (Random.Shared.Next(2) == 0) across = -across;
        }
        float along = (span - Math.Abs(across)) * .1f;
        aimX = m.X + ux * along - uy * across * .1f;
        aimY = m.Y + uy * along + ux * across * .1f;
        lastStroll = heading;
        stroll = new(0, feet, heading, start * 10, now,
            PeerCodec.WalkSamples(start * 10, m.Speed, m.FixedSeconds, WalkPart.Begin));
        ResultFor(0, "lobby_walk", "sent");
        return new(peer.LobbyWalk(unchecked((ushort)(m.Sequence + 1)), m.X, m.Y, heading,
            start * 10, m.Speed, m.FixedSeconds, WalkPart.Begin), DeliveryKind.Unreliable);
    }
}
