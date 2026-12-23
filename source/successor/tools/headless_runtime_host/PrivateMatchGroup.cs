using System.Collections.Concurrent;
using System.Runtime.Versioning;
using System.Text.Json;
using EHR.LightweightTransport;
using EHR.LightweightTransport.Hazel;
using EHR.PrivateHost;

namespace EHR.HeadlessRuntime;

internal static partial class IndependentRuntimeHost
{
    [SupportedOSPlatform("windows")]
    private sealed class MatchGroup(StartConfig config, PrivateRoster roster)
    {
        private readonly ConcurrentDictionary<string, PrivateMatchClient> guests = new(StringComparer.Ordinal);
        private readonly HashSet<string> requested = new(StringComparer.Ordinal);
        private readonly LightSwitchPacing switchPacing = new();
        private readonly LobbyPacing lobbyPacing = new();
        private bool paused = true, clean = true;
        private volatile bool closing;
        private bool Ready() => !closing && guests.Values.All(x => !x.LostHost && (x.Completion.IsCompleted || x.IsBound));
        private bool ReadyFor(Room room) => !closing &&
            guests.Values.All(x => !x.LostHost && (x.Completion.IsCompleted || x.BoundFor(room)));
        private bool ReturnSeat(int index, long round) => !closing &&
            guests.Values.All(x => !x.LostHost && x.PrecedesReturn(index, round));

        internal async Task<bool> Stop()
        {
            closing = true;
            try { clean &= (await Task.WhenAll(guests.Values.Select(x => x.Stop()))).All(ok => ok); }
            catch { clean = false; }
            return clean;
        }

        internal async Task Handle(JsonElement root, string type, int request,
            Action<string, int, Dictionary<string, object?>> emit)
        {
            if (type == "match_seats")
            {
                Exact(root, "version", "type", "request_id", "capacity");
                int capacity = Int(root, "capacity");
                bool accepted = paused && !closing && guests.IsEmpty && capacity is 10 or 15 &&
                    await roster.ChooseSeats(capacity);
                emit("match_seats_result", request, new() { ["confirmed"] = accepted });
                return;
            }
            if (type == "match_run")
            {
                Exact(root, "version", "type", "request_id", "running");
                bool active = root.GetProperty("running").GetBoolean();
                paused = !active;
                foreach (var actor in guests.Values) actor.Pause(paused);
                emit("match_running", request, new() { ["running"] = active });
                return;
            }
            if (type == "match_input")
                Exact(root, "version", "type", "request_id", "slot", "permission", "kind", "target", "number", "text");
            else Exact(root, "version", "type", "request_id", "slot");
            string slot = Text(root, "slot");
            if (slot.Length is < 1 or > 32 || slot.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
                throw new FormatException();
            if (type == "add_actor")
            {
                int index = closing || requested.Count >= 256 || !Ready() || requested.Contains(slot)
                    ? -1 : roster.Reserve(slot);
                if (index >= 0)
                {
                    try
                    {
                        var guest = new PrivateMatchClient(Guid.Parse(config.Run), config.Pid!.Value, index,
                            config.Request, DisabledHazelTransport.CreateForPrivateMatch, ReadyFor, ReturnSeat,
                            switchPacing, lobbyPacing);
                        guests[slot] = guest;
                        requested.Add(slot);
                        guest.Pause(paused);
                    }
                    catch (InvalidOperationException) { roster.Release(slot); index = -1; }
                }
                emit("actor_requested", request, new() { ["slot"] = slot, ["accepted"] = index >= 0 });
                return;
            }
            if (!guests.TryGetValue(slot, out var selected)) throw new FormatException();
            switch (type)
            {
                case "match_view":
                    emit("match_view", request, selected.Inspect(slot));
                    break;
                case "match_input":
                    string permission = Text(root, "permission"), kind = Text(root, "kind"), text = Text(root, "text");
                    int target = Int(root, "target"), number = Int(root, "number");
                    if (!Guid.TryParseExact(permission, "N", out _) || kind.Length is < 1 or > 24 ||
                        kind.Any(c => !char.IsAsciiLetterLower(c) && c != '_') || text.Length > 120 ||
                        target is < -1 or > 255 || number is < -1 or > 65535) throw new FormatException();
                    emit("match_result", request, selected.Propose(slot, permission, kind, target, number, text));
                    break;
                case "stop_actor":
                    bool stopped = await selected.Stop();
                    clean &= stopped;
                    if (stopped)
                    {
                        roster.Release(slot);
                        guests.TryRemove(slot, out _);
                    }
                    emit("actor_stopped", request, new() { ["slot"] = slot, ["drained"] = stopped });
                    break;
                default: throw new FormatException();
            }
        }
    }
}
