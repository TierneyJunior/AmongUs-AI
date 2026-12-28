using System.Runtime.Versioning;
using System.Text.Json;
using EHR.PrivateHost;

namespace EHR.LightweightTransport;

[SupportedOSPlatform("windows")]
internal sealed partial class PrivateMatchClient
{
    private static readonly JsonSerializerOptions Format = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, MaxDepth = 7
    };
    private static JsonElement Describe(object? value) => JsonSerializer.SerializeToElement(value, Format);
    private static bool Permits(Ticket grant, MatchView v, long now) =>
        grant.Actor == v.Actor && grant.Ship == v.Ship && grant.Round == v.Round && grant.Life == v.Life &&
        grant.Meeting == (v.Meeting?.Number ?? 0) && grant.Revision <= v.Revision &&
        grant.Snapshot.Phase == v.Phase && grant.Snapshot.Dead == v.Dead &&
        grant.Snapshot.InVent == v.InVent && grant.Snapshot.Powers?.Basis == v.Powers?.Basis &&
        now <= grant.Until && now - v.Tick is >= 0 and <= 300 &&
        v.Ready && v.Powers != null;
    private bool HasGrant(Ticket t, MatchView view, long now) =>
        !paused && !stopping && t.Run == run && t.Slot == slot && t.Epoch == pauseEpoch &&
        owner == t.Actor.Owner && bound && Permits(t, view, now);

    internal Dictionary<string, object?> Inspect(string name)
    {
        lock (sync)
        {
            long now = Environment.TickCount64;
            var v = sample;
            if (paused || stopping || !bound || v == null || now - v.Tick is < 0 or > 300) v = null;
            ticket = v == null ? null : new(run, slot, identity, v.Round, v.Life, v.Ship,
                v.Meeting?.Number ?? 0, v.Revision, pauseEpoch, v.Tick + 450, Guid.NewGuid().ToString("N"), v);
            var events = results.Take(32).ToArray();
            foreach (var e in events) results.Dequeue();
            var talk = speech.Where(l => l.Meeting == v?.Meeting?.Number && now - l.Tick is >= 0 and < 10000)
                .Select(l => new { l.Sequence, l.Player, l.Text }).ToArray();
            if (v != null) speech.Clear();
            // A fresh lobby proposal is separate from a match grant. It
            // authorizes a single short line and no other kind of input.
            var lobby = v == null && CanTalk(now) ? lobbyWindow : null;
            lobbyKey = lobby == null ? null : Guid.NewGuid().ToString("N");
            return new()
            {
                ["slot"] = name, ["label"] = label, ["generation"] = generation,
                ["run_id"] = run.ToString("D"), ["owner"] = owner.ToString("N"),
                ["phase"] = latest.Phase.ToString().ToLowerInvariant(), ["status"] = status,
                ["room"] = Describe(new { latest.Capacity, latest.Occupied, latest.Map, latest.Mode }),
                ["round"] = latest.Round,
                ["owned"] = bound, ["ready_requested"] = readySent, ["paused"] = paused, ["fault"] = fault,
                ["closed"] = pump.IsCompleted, ["lost_host"] = failedHost,
                ["events"] = Describe(events), ["permission"] = ticket?.Key ?? lobbyKey, ["speech"] = Describe(talk),
                ["lobby_voice"] = lobby == null ? null : Describe(new {
                    lobby.Player, lobby.Color, lobby.Version, lobby.Epoch, latest.Map, latest.Mode,
                    Messages = lobby.Lines.Select(l => new { l.Sequence, l.Player, l.Text, l.Color })
                }),
                ["view"] = v == null ? null : Personal(v)
            };
        }
    }

    private JsonElement Personal(MatchView v)
    {
        object? activity = null;
        Activity(ref activity);
        if (v.Meeting is { MessageLimit: > 0 } m && chatCount >= m.MessageLimit)
            v = v with { Meeting = m with { CanSpeak = false } };
        return Project(v, v.Tasks.Where(Assigned), CameraFrame(v, Environment.TickCount64), activity);
    }

    // Keep one serializer for real views and cross-language contract checks.
    // No object addresses, remote network identifiers or other players' votes.
    internal static JsonElement Project(MatchView v, IEnumerable<Duty> tasks,
        CameraImage[]? monitors, object? activity)
    {
        var meeting = v.Meeting;
        return Describe(new
        {
            v.Tick, v.Revision, v.Life, Player = v.Actor.Player, v.Dead, v.InVent, v.Inside, v.Area,
            v.Color, v.X, v.Y, Walk = v.Walk is not { } w ? null : new
            {
                w.Sequence, w.Axes, w.Speed, w.Stable, w.Queue, w.DurationMs, Mapped = w.Floor.Length > 0,
                Evacuate = w.Restricted?.Within(w.X, w.Y) == true
            }, v.Powers, v.CanSabotage, v.Errors,
            Nearby = v.Nearby.Select(x => new { x.Id, x.Color, x.X, x.Y, x.Distance, x.Ally, x.Targetable, x.Place }),
            Bodies = v.Bodies.Select((x, i) => new { Index = i, x.Color, x.X, x.Y, x.Reachable, x.Place }),
            Tasks = tasks,
            // The panel display belongs to the local minigame. Do not feed
            // keypad numbers or reservations into planning, chat or memory.
            Alarms = v.Alarms.Select(a => new { a.System, a.Stops, a.State, a.Remaining, a.Keypad, a.SolvedHere }),
            v.Button, v.Vents,
            // The outer personal view is limited to 24 fields.
            Instruments = new { Camera = v.Cameras?.Desk, Monitors = monitors, v.Field },
            Meeting = meeting == null ? null : new
            {
                meeting.Phase, meeting.BallotPhase, meeting.SecondsLeft, CanSpeak = meeting.OpenChat,
                meeting.CanVote, meeting.CanSkip,
                meeting.OwnVote, meeting.Emergency,
                Players = meeting.Players.Select(x => new { x.Id, x.Color, x.Dead, x.Disconnected, x.Reporter, x.Ally })
            },
            Activity = activity
        });
    }

    private bool Assigned(Duty d) => sample != null && board.Assigned(d, sample.Tick);

    internal Dictionary<string, object?> Propose(string name, string permission, string kind, int target,
        int number, string text)
    {
        lock (sync)
        {
            string outcome = "expired";
            long action = 0;
            if (kind is "lobby_chat" or "lobby_typing")
            {
                long now = Environment.TickCount64;
                bool typing = kind == "lobby_typing";
                if (lobbyKey == permission && lobbyWindow is { } w && CanTalk(now) &&
                    target == -1 && number == 0 && (typing ? text.Length == 0 : LobbyText(text)))
                {
                    action = ++actions;
                    if (typing)
                    {
                        // One local rest at most as long as the lobby inference
                        // deadline. This consumes the grant and never sends chat.
                        typingUntil = now + 9500;
                        ResultFor(action, kind, "confirmed");
                    }
                    else
                    {
                        typingUntil = 0;
                        lobbyTurn = new(action, w.Epoch, w.Version, now + 350, text);
                    }
                    outcome = "queued";
                }
                lobbyKey = null;
            }
            else if (ticket != null && ticket.Key == permission && sample != null &&
                HasGrant(ticket, sample, Environment.TickCount64))
            {
                if (pending != null) outcome = "busy";
                else
                {
                    action = ++actions;
                    pending = new(action, ticket, kind, target, number, text);
                    outcome = "queued";
                }
                ticket = null;
            }
            return new() { ["slot"] = name, ["action_id"] = action, ["result"] = outcome };
        }
    }

    private Send? Dispatch(MatchView view, long now)
    {
        Send? send = null;
        if (pending is { } command)
        {
            pending = null;
            if (!HasGrant(command.Grant, view, now)) ResultFor(command.Id, command.Kind, "expired");
            else
            {
                bool handled = false;
                Accept(command, view, now, ref handled, ref send);
                if (!handled) ResultFor(command.Id, command.Kind, "blocked", "unavailable");
            }
        }
        if (send == null) Advance(view, now, ref send);
        return send;
    }

    partial void Accept(Input cmd, MatchView v, long now, ref bool handled, ref Send? send);
    partial void Advance(MatchView v, long now, ref Send? send);
    partial void OnFrame(MatchView v, long now);
    partial void Activity(ref object? activity);
    partial void CancelActivities(string why, bool phase);
}
