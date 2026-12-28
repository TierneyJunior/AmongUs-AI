using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using EHR.PrivateHost;

namespace EHR.HeadlessRuntime;

// One explicit operator session. No socket is opened until an operator requests a guest.
[SupportedOSPlatform("windows")]
internal sealed class PrivateRoster : IDisposable
{
    private readonly SessionMap map;
    private readonly MemoryMappedFile owner;
    private readonly int pid, limit, host;
    private readonly long session;
    private readonly Dictionary<string, int> active = new(StringComparer.Ordinal);
    private long lastSeen;
    private string authority = "current";

    internal PrivateRoster(Guid run, int pid, int limit)
    {
        this.pid = pid;
        this.limit = limit;
        owner = MemoryMappedFile.CreateNew(@"Local\EhrAiOperator1-" + pid + "-" + run.ToString("N"), 8);
        try
        {
            map = new SessionMap(run, pid, false);
            var room = map.ReadOpeningRoom();
            if (!room.Valid(Environment.TickCount64, pid) || room.Phase != RoomPhase.Lobby)
                throw new InvalidOperationException("No fresh lobby.");
            host = room.Host;
            session = room.Session;
            lastSeen = room.Tick;
        }
        catch { map?.Dispose(); owner.Dispose(); throw; }
    }

    internal (Room Room, int Confirmed, int Free) Inspect()
    {
        var room = map.ReadRoom();
        long now = Environment.TickCount64;
        if (authority is "closed" or "lost") return (default, 0, 0);
        if (!room.Valid(now, pid))
        {
            bool ended = room.Phase == RoomPhase.Closed && room.Version == Room.WireVersion &&
                room.Pid == pid && room.Host == host && room.Session == session &&
                room.Tick >= lastSeen && room.Tick <= now;
            // With active connections the participants enforce their own
            // deadlines, including the longer Play Again transition. Even an
            // empty, paused panel must release its session if the host exits.
            authority = ended ? "closed" : active.Count == 0 && now - lastSeen > 5000 ? "lost" : "waiting";
            return (default, 0, 0);
        }
        if (room.Host != host || room.Session != session)
        {
            authority = "lost";
            return (default, 0, 0);
        }
        authority = "current";
        lastSeen = room.Tick;
        if (room.Phase != RoomPhase.Lobby)
            return (default, 0, 0);
        int confirmed = 0;
        foreach (int index in active.Values)
        {
            var request = map.Requested(index);
            var ack = map.ReadPose(index);
            now = Environment.TickCount64;
            if (request.Valid(room, now) && ack.Request.Valid(room, now) && ack.Sequence >= 0 &&
                ack.Request.Actor == request.Actor && ack.Tick >= ack.Request.Tick &&
                ack.Tick <= now && now - ack.Tick <= 250) ++confirmed;
        }
        if (confirmed >= room.Occupied) return (default, 0, 0);
        int free = confirmed == active.Count
            ? Math.Min(limit - active.Count, room.Capacity - room.Occupied) : 0;
        return (room, confirmed, free);
    }

    internal Dictionary<string, object?> Snapshot(bool match = false)
    {
        var (room, confirmed, free) = Inspect();
        var snapshot = new Dictionary<string, object?>
        {
            ["available"] = room.Phase == RoomPhase.Lobby, ["capacity"] = room.Capacity,
            ["occupied"] = room.Occupied, ["active"] = active.Count, ["confirmed"] = confirmed,
            ["addable"] = free
        };
        if (match) snapshot["authority"] = authority;
        return snapshot;
    }

    // The operator pipe is serialized. No reservation can begin while an
    // explicit size change is pending. Require a receipt AND a new room read.
    internal async Task<bool> ChooseSeats(int target)
    {
        var room = Inspect().Room;
        long tick = Environment.TickCount64;
        var choice = new SeatChoice(tick, session, room.Round, pid, host, room.Capacity, target);
        if (active.Count != 0 || !choice.Applies(room, tick) || tick <= map.Answered().ChoiceTick) return false;
        map.Choose(choice);
        try
        {
            for (int i = 0; i < 32 && Environment.TickCount64 - tick <= 800; ++i)
            {
                await Task.Delay(20);
                var receipt = map.Answered();
                if (receipt.ChoiceTick != tick) continue;
                if (receipt.Actual != target) return false;
                var current = Inspect().Room;
                if (current.Tick > tick && current.Round == room.Round && current.Capacity == target &&
                    current.Occupied == 1 && current.Members == room.Members) return true;
            }
            return false;
        }
        finally { map.Choose(default); }
    }

    internal int Reserve(string label)
    {
        if (Inspect().Free <= 0 || active.ContainsKey(label)) return -1;
        int index = Enumerable.Range(0, SessionMap.Slots).First(i => !active.ContainsValue(i));
        active.Add(label, index);
        return index;
    }

    internal void Release(string label) => active.Remove(label);
    public void Dispose() { map.Dispose(); owner.Dispose(); }
}
