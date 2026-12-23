using System.Text.Json;
using System.Threading.Channels;
using EHR.LightweightTransport;
using EHR.LightweightPeer;

namespace EHR.HeadlessRuntime;

/// <summary>Experimental v2 control only. Startup is not admission, readiness, or compatibility.</summary>
internal static partial class IndependentRuntimeHost
{
    private const int MaxFrame = 65535;
    private const int PersonalViewVersion = 2;
    private static readonly JsonSerializerOptions Json = new() { MaxDepth = 8 };

    internal static async Task<int> RunAsync()
    {
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, args) => { args.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += cancel;
        var output = Channel.CreateBounded<byte[]>(64);
        var actors = new Dictionary<string, IndependentParticipant>(StringComparer.Ordinal);
        var actorStops = new Dictionary<string, Task<bool>>(StringComparer.Ordinal);
        // ReportStop resumes off the stdin loop; lookup and replacement must be thread-safe.
        var actorMoves = new System.Collections.Concurrent.ConcurrentDictionary<string, Task>(StringComparer.Ordinal);
        string instance = Guid.NewGuid().ToString("D");
        bool started = false, valid = true, drained = true;
        int lastRequest = 0;
        StartConfig? session = null;
        PrivateRoster? roster = null;
        MatchGroup? match = null;
        void Emit(string type, int request, Dictionary<string, object?> fields)
        {
            fields.Add("version", 2); fields.Add("type", type); fields.Add("request_id", request);
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(fields, Json);
            if (bytes.Length > MaxFrame || !output.Writer.TryWrite(bytes)) cancellation.Cancel();
        }
        var writer = Task.Run(async () =>
        {
            try
            {
                var stdout = Console.OpenStandardOutput();
                await foreach (var bytes in output.Reader.ReadAllAsync(cancellation.Token))
                {
                    await stdout.WriteAsync(bytes, cancellation.Token);
                    await stdout.WriteAsync(new byte[] { 10 }, cancellation.Token);
                    await stdout.FlushAsync(cancellation.Token);
                }
            }
            catch { cancellation.Cancel(); throw; }
        });
        async Task<bool> Drain(IndependentParticipant actor)
        {
            try { return await actor.StopAsync(); }
            catch { return false; } // Never disclose transport exceptions or skip other actors.
        }
        try
        {
            await foreach (var bytes in Frames(Console.OpenStandardInput(), cancellation.Token))
            {
                using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
                var root = document.RootElement;
                Unique(root);
                if (root.ValueKind != JsonValueKind.Object || Int(root, "version") != 2) throw new FormatException();
                string type = Text(root, "type");
                int request = Int(root, "request_id");
                if (request <= 0 || request <= lastRequest) throw new FormatException();
                lastRequest = request;
                if (type == "start")
                {
                    if (started) throw new FormatException();
                    var config = ReadStart(root);
                    session = config;
                    if (config.Pid is int pid && OperatingSystem.IsWindows())
                    {
                        roster = new PrivateRoster(Guid.Parse(config.Run), pid, config.Limit);
                        if (config.Match) match = new MatchGroup(config, roster);
                    }
                    // Validate the entire message, including every slot, before constructing any actor.
                    cancellation.Token.ThrowIfCancellationRequested();
                    started = true;
                    foreach (string slot in config.Slots)
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        actors.Add(slot, new(config.Run, instance, slot, config.Request, Emit));
                    }
                    var receipt = new Dictionary<string, object?>
                    {
                        { "sidecar_instance_id", instance }, { "gameplay_enabled", config.Match },
                        { "live_compatibility_verified", false }
                    };
                    if (roster != null) receipt["assisted_movement_enabled"] = true;
                    if (config.Match)
                    {
                        receipt["match_version"] = EHR.PrivateHost.Room.WireVersion;
                        // The process protocol and the memory map evolve independently.
                        // Refuse a mismatched controller before it can add a guest.
                        receipt["personal_view_version"] = PersonalViewVersion;
                    }
                    Emit("runtime_started", request, receipt);
                    continue;
                }
                if (!started) throw new FormatException();
                if (type == "stop")
                {
                    Exact(root, "version", "type", "request_id");
                    // Reuse stop tasks so no actor is concurrently stopped twice.
                    foreach (var actor in actors)
                        if (!actorStops.ContainsKey(actor.Key)) actorStops.Add(actor.Key, Drain(actor.Value));
                    drained = (await Task.WhenAll(actorStops.Values)).All(x => x);
                    if (match != null && OperatingSystem.IsWindows()) drained &= await match.Stop();
                    await Task.WhenAll(actorMoves.Values);
                    Emit("stopped", request, new() { { "drained", drained } });
                    break;
                }
                if (type == "lobby" && OperatingSystem.IsWindows() && roster != null)
                {
                    Exact(root, "version", "type", "request_id");
                    Emit("lobby", request, roster.Snapshot(match != null));
                    continue;
                }
                if (match != null && OperatingSystem.IsWindows())
                {
                    await match.Handle(root, type, request, Emit);
                    continue;
                }
                if (type != "move") Exact(root, "version", "type", "request_id", "slot");
                string selectedSlot = Text(root, "slot");
                if (type == "add_actor" && OperatingSystem.IsWindows() && roster != null && session != null)
                {
                    if (selectedSlot.Length is < 1 or > 32 || selectedSlot.Any(c =>
                        !char.IsAsciiLetterOrDigit(c) && c != '_' && c != '-') || actors.ContainsKey(selectedSlot))
                        throw new FormatException();
                    int index = actors.Count >= 256 ? -1 : roster.Reserve(selectedSlot);
                    if (index >= 0)
                    {
                        try
                        {
                            actors.Add(selectedSlot, new(session.Run, instance, selectedSlot,
                                session.Request, Emit, session.Pid, index));
                        }
                        catch (InvalidOperationException) { roster.Release(selectedSlot); index = -1; }
                    }
                    Emit("actor_requested", request, new() { ["slot"] = selectedSlot, ["accepted"] = index >= 0 });
                    continue;
                }
                if (!actors.TryGetValue(selectedSlot, out var selected)) throw new FormatException();
                switch (type)
                {
                    case "snapshot": selected.Snapshot(request); break;
                    case "movement_capability": selected.MovementCapability(request); break;
                    case "move":
                        if (actorStops.ContainsKey(selectedSlot)) throw new FormatException();
                        var movement = ReadMovement(root);
                        if (actorMoves.TryGetValue(selectedSlot, out var previousMove) && !previousMove.IsCompleted)
                            throw new FormatException();
                        async Task ReportMovement()
                        { Emit("movement_result", request, await selected.ProposeMovementAsync(movement)); }
                        actorMoves[selectedSlot] = ReportMovement();
                        break;
                    case "stop_actor":
                        if (actorStops.ContainsKey(selectedSlot)) throw new FormatException();
                        async Task<bool> ReportStop()
                        {
                            bool complete = await Drain(selected);
                            if (actorMoves.TryGetValue(selectedSlot, out var pendingMove)) await pendingMove;
                            Emit("actor_stopped", request, new() { { "slot", selectedSlot }, { "drained", complete } });
                            return complete;
                        }
                        actorStops.Add(selectedSlot, ReportStop());
                        if (OperatingSystem.IsWindows() && roster != null && await actorStops[selectedSlot])
                            roster.Release(selectedSlot);
                        break;
                    default: throw new FormatException();
                }
            }
            if (!started) valid = false;
        }
        catch (OperationCanceledException) { valid = false; }
        catch
        {
            valid = false;
            try { Emit("error", 0, new() { { "code", "protocol-error" } }); } catch { }
        }
        finally
        {
            // Covers EOF, cancellation, malformed input, and partially constructed actor sets.
            foreach (var actor in actors)
                if (!actorStops.ContainsKey(actor.Key)) actorStops.Add(actor.Key, Drain(actor.Value));
            try { drained = (await Task.WhenAll(actorStops.Values)).All(x => x) && drained; }
            catch { drained = false; }
            try { await Task.WhenAll(actorMoves.Values); } catch { drained = false; }
            if (OperatingSystem.IsWindows())
            {
                if (match != null) drained &= await match.Stop();
                roster?.Dispose();
            }
            output.Writer.TryComplete();
            try { await writer; } catch { drained = false; }
            Console.CancelKeyPress -= cancel;
        }
        return valid && drained && !cancellation.IsCancellationRequested ? 0 : 1;
    }

    internal sealed record StartConfig(string Run, string[] Slots, LanAdmissionRequest Request,
        int? Pid = null, int Limit = 0, bool Match = false);
    internal static StartConfig ReadStart(JsonElement root)
    {
        Unique(root);
        bool assisted = root.TryGetProperty("private_host_pid", out _);
        string[] fields = ["version", "type", "request_id", "run_id", "private_test_confirmed",
            "address", "port", "slots", "max_participants"];
        bool match = root.TryGetProperty("private_match", out var flag);
        if (match && (!assisted || flag.ValueKind != JsonValueKind.True)) throw new FormatException();
        if (match) fields = [.. fields, "private_match"];
        Exact(root, assisted ? [.. fields, "private_host_pid"] : fields);
        if (Int(root, "version") != 2 || Text(root, "type") != "start" || Int(root, "request_id") <= 0
            || root.GetProperty("private_test_confirmed").ValueKind != JsonValueKind.True) throw new FormatException();
        string run = Text(root, "run_id");
        if (!Guid.TryParseExact(run, "D", out var guid) || guid.ToString("D") != run) throw new FormatException();
        var slots = root.GetProperty("slots");
        int capacity = Int(root, "max_participants");
        // Explicit local resource budget, not a guessed native lobby limit or unlimited capacity.
        // The bounded input frame also limits the actual serialized slot list before allocations.
        if (capacity < 1 || slots.ValueKind != JsonValueKind.Array
            || (assisted ? slots.GetArrayLength() != 0 : slots.GetArrayLength() < 1)
            || slots.GetArrayLength() > capacity) throw new FormatException();
        var labels = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in slots.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.String) throw new FormatException();
            string label = value.GetString()!;
            if (label.Length is < 1 or > 32 || !label.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z'
                or >= '0' and <= '9' or '_' or '-') || !labels.Add(label)) throw new FormatException();
        }
        var request = new LanAdmissionRequest(Text(root, "address"), Int(root, "port"), true, true);
        if (!IndependentParticipant.ValidateRequest(request)) throw new FormatException();
        if (!assisted) return new(run, labels.ToArray(), request);
        int pid = Int(root, "private_host_pid");
        if (!OperatingSystem.IsWindows() || pid <= 0 || guid == Guid.Empty || capacity > 14 ||
            request.Address != "127.0.0.1" || request.Port != 22023) throw new FormatException();
        return new(run, [], request, pid, capacity, match);
    }
    private static ParticipantMovementRequest ReadMovement(JsonElement root)
    {
        Exact(root, "version", "type", "request_id", "slot", "controller_instance_id", "transport_epoch",
            "session_epoch", "round_sequence", "subject_generation", "ship_generation", "observation_revision",
            "permission_epoch", "direction_x", "direction_y", "duration_ms");
        string controller = Text(root, "controller_instance_id");
        if (!Guid.TryParseExact(controller, "D", out var id) || id.ToString("D") != controller) throw new FormatException();
        long Counter(string name, long minimum = 1)
        {
            if (!root.GetProperty(name).TryGetInt64(out long value) || value < minimum) throw new FormatException();
            return value;
        }
        float Direction(string name)
        {
            if (!root.GetProperty(name).TryGetSingle(out float value) || !float.IsFinite(value)) throw new FormatException();
            return value;
        }
        string? permission = null;
        if (root.GetProperty("permission_epoch").ValueKind != JsonValueKind.Null)
        {
            permission = Text(root, "permission_epoch");
            if (!Guid.TryParseExact(permission, "D", out var permissionId) || permissionId.ToString("D") != permission)
                throw new FormatException();
        }
        return new(controller, Counter("transport_epoch"), Counter("session_epoch"), Counter("round_sequence"),
            Counter("subject_generation", 0), Counter("ship_generation"), Counter("observation_revision"), permission,
            new ParticipantMovementInput(Direction("direction_x"), Direction("direction_y"), Int(root, "duration_ms")));
    }

    private static void Unique(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            { if (!seen.Add(property.Name)) throw new FormatException(); Unique(property.Value); }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) Unique(item);
    }
    private static void Exact(JsonElement value, params string[] fields)
    {
        if (value.ValueKind != JsonValueKind.Object
            || !value.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal).SetEquals(fields)) throw new FormatException();
    }
    private static string Text(JsonElement value, string key)
    { var p = value.GetProperty(key); return p.ValueKind == JsonValueKind.String ? p.GetString()! : throw new FormatException(); }
    private static int Int(JsonElement value, string key)
    { var p = value.GetProperty(key); return p.TryGetInt32(out int n) ? n : throw new FormatException(); }
    private static async IAsyncEnumerable<byte[]> Frames(Stream input,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        byte[] chunk = new byte[4096];
        using var current = new MemoryStream();
        while (true)
        {
            int count = await input.ReadAsync(chunk, token);
            if (count == 0) { if (current.Length != 0) throw new FormatException(); yield break; }
            for (int i = 0; i < count; i++)
            {
                if (chunk[i] == 10)
                {
                    if (current.Length == 0) throw new FormatException();
                    yield return current.ToArray(); current.SetLength(0);
                }
                else { if (current.Length >= MaxFrame) throw new FormatException(); current.WriteByte(chunk[i]); }
            }
        }
    }
}
