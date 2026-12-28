using System;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;

namespace EHR.PrivateHost;

// One map per explicit Windows Local session. The host owns the room header and
// responses. The operator owns the seat request. Each participant owns its own
// registration. No names, roles or votes.
internal enum RoomPhase : int { Closed, Lobby, Intro, Playing, Meeting, Countdown, Ended }

// A passenger count alone cannot distinguish a simultaneous disconnect
// and arrival. Compare the exact set of Local transport IDs. It never
// leaves this managed boundary or enters the player-facing observation.
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal readonly record struct RoomMembers(int Count, int A, int B, int C, int D, int E, int F, int G, int H,
    int I, int J, int K, int L, int M, int N, int O)
{
    internal static RoomMembers From(Span<int> ids)
    {
        if (ids.Length is < 1 or > 15) return default;
        ids.Sort();
        if (ids[0] < 0) return default;
        for (int i = 1; i < ids.Length; ++i)
            if (ids[i - 1] == ids[i]) return default;
        Span<int> copy = stackalloc int[16];
        copy.Clear();
        copy[0] = ids.Length;
        ids.CopyTo(copy[1..]);
        return MemoryMarshal.Read<RoomMembers>(MemoryMarshal.AsBytes(copy));
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal readonly record struct Room(long Tick, int Pid, int Version, int Host, int Capacity, int Occupied,
    RoomPhase Phase, uint Ship, long Round, RoomMembers Members = default, long Session = 0, int Map = 0, int Mode = 0, int Extensions = 0)
{
    public const int WireVersion = 6;

    // EHR holds the mirrored pick in the picker until countdown. This is
    // only for the Local lobby panel and chat, never the loaded ship.
    internal static int LobbyMap(int id, bool mirrored) => id == 0 && mirrored ? 3 : id;

    // EHR moves everyone to the start but keeps their previous floor.
    // On other modes both deck buttons are valid.
    internal static bool? SubmergedStart(int map, int mode) => (map, mode) switch
    {
        (6, 12 or 15) => true, // Quiz answer rooms and both race directions
        (6, 8 or 14) => false, // Capture the Flag and Bed Wars bases
        _ => null
    };

    // The start manager can disappear one FixedUpdate before the Local
    // client enters Started. Retain the existing binding for this roster
    // only. During the gap all responses, grants and observations are blank.
    internal bool DepartingLobby(long now, int pid, long session, int host, int seats, RoomMembers current) =>
        Valid(now, pid) && Phase == RoomPhase.Countdown && Ship == 0 && Session == session &&
        Host == host && Capacity == seats && Occupied == current.Count && Members == current;

    public bool Valid(long now, int pid) => Version == WireVersion && Pid == pid && pid > 0 &&
        Tick > 0 && now >= Tick && now - Tick <= 250 && Host >= 0 &&
        Capacity is >= 1 and <= 15 && Occupied >= 1 && Occupied <= Capacity &&
        Phase is >= RoomPhase.Lobby and <= RoomPhase.Ended && Round >= 0;
}

// An explicit operator choice is valid only in this empty, current Local
// lobby. Changes never originate from a guest or from adding guests.
[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal readonly record struct SeatChoice(long Tick, long Session, long Round, int Pid, int Host, int From, int To)
{
    internal bool Applies(Room r, long now) => Session > 0 && Session == r.Session && Round == r.Round &&
        r.Valid(now, Pid) && Host == r.Host && r.Phase == RoomPhase.Lobby && r.Ship == 0 &&
        r.Occupied == 1 && r.Members.Count == 1 && r.Members.A == Host &&
        Tick > 0 && Tick <= now && now - Tick <= 350 &&
        r.Capacity == From && (From, To) is (10, 15) or (15, 10);
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal readonly record struct SeatReceipt(long ChoiceTick, int Actual);

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal readonly record struct Identity(Guid Owner, int Client, int Player, uint Control, uint Transform, uint Info)
{
    public bool Valid(int host) => Owner != Guid.Empty && Client >= 0 && Client != host &&
        Player is >= 0 and < 15 && Control != 0 && Transform != 0 && Info != 0 &&
        Control != Transform && Control != Info && Transform != Info;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal readonly record struct Registration(long Tick, Identity Actor, int Host, uint Ship, long Round,
    long ObserveUntil = 0, int Match = 0, int Instrument = 0, int Serial = 0)
{
    public bool Valid(Room room, long now) => Actor.Valid(room.Host) && Host == room.Host &&
        Tick > 0 && now >= Tick && now - Tick <= 500 && Ship == room.Ship && Round == room.Round;
}

// At most thirty contiguous task IDs. Each byte holds a Skeld map index
// and flags for confirmed first-stage room (bit 6) and completion (bit 7).
[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal readonly record struct OwnTasks(int Count, ulong A, ulong B, ulong C, ulong D)
{
    public byte Entry(int index)
    {
        if (index < 0 || index >= Count || Count > 30) throw new ArgumentOutOfRangeException(nameof(index));
        ulong block = (index / 8) switch { 0 => A, 1 => B, 2 => C, _ => D };
        return (byte)(block >> (8 * (index % 8)));
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal readonly record struct TaskMarker(int TaskPlusOne, float X, float Y, float Radius, int Below)
{
    public bool Matches(int task, float x, float y) => TaskPlusOne == task + 1 && Below is 0 or 1 &&
        X is > -23 and < 19 && Y is > -19 and < 7 && Radius is >= .25f and <= 3 &&
        (X - x) * (X - x) + (Y - y) * (Y - y) <= 64;
}

// This extension fits in the existing 256-byte stamped pose lane.
// It never grants a task, an ability, a destination or a new journey.
[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal readonly record struct MotionSample(long Revision, long Life, int Frame, ushort Sequence, short Queue,
    float X, float Y, float Speed, float FixedSeconds, int Axes, int Lengths, int Separating, float FreeRadius = 0)
{
    // A short refill at seven avoids draining to five when a frame is late.
    // The sender still caps remaining motion at ten positions and 420 ms.
    internal const int RefillWindow = 7;
    internal const float MaxRadius = .90f;
    internal bool Matches(MatchView v) => Revision == v.Revision && Life == v.Life &&
        Frame > 0 && Queue is >= 0 and <= RefillWindow && FreeRadius is >= 0 and <= MaxRadius &&
        DeckGrid.InWorld(X, Y) && Speed is > 0 and <= 20 &&
        FixedSeconds is >= .005f and <= .06f && Axes is >= 0 and <= 15 &&
        Lengths is >= 0 and <= 65535 && Separating is >= 0 and <= 15;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal readonly record struct Pose(Registration Request, long Tick, int Sequence, float X, float Y, float Speed,
    int ClearAxes, int StableSamples, int StableMilliseconds,
    // This 4-byte prompt occupies the alignment gap before Tasks. Its sign
    // is the live Submerged spawn phase. It grants no movement or abilities.
    int Boarding = 0, OwnTasks Tasks = default, TaskMarker Marker = default,
    MotionSample Motion = default)
{
    // Only for a complete, bound lobby identity with no ship. A meeting
    // receipt or a match revision can never authorize a lobby action.
    internal const int WalkInLobby = 1, TalkInLobby = 2;
    internal long LobbySpeech => Motion.Revision;
    internal long LobbySerial => Motion.Life;
    internal static long LineTag(string line) => string.IsNullOrWhiteSpace(line) || line.Length > 70 ? 0 :
        BitConverter.ToInt64(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(line.Trim())), 0);

    public bool Valid(Room room, Identity actor, long now) =>
        room.Phase == RoomPhase.Playing && room.Ship != 0 && room.Round > 0 &&
        Request.Actor == actor && Request.Valid(room, now) &&
        Tick >= Request.Tick && Tick <= now && now - Tick <= 150 &&
        Sequence is >= 0 and <= 65535 && X is > -23 and < 19 && Y is > -19 and < 7 &&
        Speed is >= 1f and <= 20f && ClearAxes is > 0 and <= 15 &&
        StableSamples >= 10 && StableMilliseconds >= 250;
}

[SupportedOSPlatform("windows")]
internal sealed partial class SessionMap : IDisposable
{
    internal const int Slots = 14;
    private const int Size = 256;
    private const int SeatReply = 144, SeatRequest = 192;
    private const int ExtensionPage = Size * (1 + 2 * Slots) + PageBytes * Slots;
    private const int ExtensionSize = 2048;
    private const int Length = ExtensionPage + ExtensionSize;
    private readonly MemoryMappedFile file;
    private readonly MemoryMappedViewAccessor view;
    private readonly bool publisher;

    internal SessionMap(Guid run, int hostPid, bool publish)
    {
        if (run == Guid.Empty || hostPid <= 0) throw new ArgumentException("Missing Local session");
        if (Marshal.SizeOf<Pose>() > Size - 8 || Marshal.SizeOf<Room>() > SeatReply - 8 ||
            Marshal.SizeOf<SeatReceipt>() > SeatRequest - SeatReply - 8 ||
            Marshal.SizeOf<SeatChoice>() > Size - SeatRequest - 8)
            throw new InvalidOperationException($"Invalid layout (pose {Marshal.SizeOf<Pose>()}, room {Marshal.SizeOf<Room>()})");
        string name = @"Local\EhrAiRoom6-" + hostPid + "-" + run.ToString("N");
        publisher = publish;
        file = publish ? MemoryMappedFile.CreateNew(name, Length) :
            MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.ReadWrite);
        try { view = file.CreateViewAccessor(0, Length, MemoryMappedFileAccess.ReadWrite); }
        catch { file.Dispose(); throw; }
    }

    private static int Offset(int slot, int lane) => slot is >= 0 and < Slots
        ? Size * (1 + slot * 2 + lane) : throw new ArgumentOutOfRangeException(nameof(slot));

    private T Read<T>(int at) where T : unmanaged => Read<T>(at, out _);

    private T Read<T>(int at, out bool torn) where T : unmanaged
    {
        torn = false;
        // A read that straddles the publisher's stamp is not evidence that the
        // host left. Re-read current bytes, never reuse an older room or pose.
        for (int attempt = 0; attempt < 3; ++attempt)
        {
            long before = view.ReadInt64(at);
            if (before <= 0) return default;
            if ((before & 1) == 0)
            {
                Thread.MemoryBarrier();
                view.Read(at + 8, out T value);
                Thread.MemoryBarrier();
                if (view.ReadInt64(at) == before) return value;
            }
            Thread.SpinWait(24);
        }
        torn = true;
        return default;
    }

    // Only the external controller uses this when attaching a new reader.
    // The host and all live action checks still sample without waiting. A
    // complete but stale, closed or full room never gets a second chance.
    internal Room ReadOpeningRoom()
    {
        if (publisher) throw new InvalidOperationException("Reader only");
        long start = Environment.TickCount64;
        for (int retry = 0; ; retry++)
        {
            var room = Read<Room>(0, out bool torn);
            if (!torn || retry == 6 || Environment.TickCount64 - start >= 65) return room;
            Thread.Sleep(5);
        }
    }

    private void Write<T>(int at, T value, bool host) where T : unmanaged
    {
        if (host != publisher) throw new InvalidOperationException("Wrong map owner");
        long next = checked((view.ReadInt64(at) & ~1L) + 2);
        view.Write(at, next - 1);
        Thread.MemoryBarrier();
        view.Write(at + 8, ref value);
        Thread.MemoryBarrier();
        view.Write(at, next);
    }

    internal Room ReadRoom() => Read<Room>(0);
    internal void Publish(Room room) => Write(0, room, true);
    internal void Choose(SeatChoice choice) => Write(SeatRequest, choice, false);
    internal SeatChoice Choice() => Read<SeatChoice>(SeatRequest);
    internal void Answer(SeatReceipt receipt) => Write(SeatReply, receipt, true);
    internal SeatReceipt Answered() => Read<SeatReceipt>(SeatReply);
    internal void Bind(int slot, Registration actor) => Write(Offset(slot, 0), actor, false);
    internal Registration Requested(int slot) => Read<Registration>(Offset(slot, 0));
    internal void Publish(int slot, Pose pose) => Write(Offset(slot, 1), pose, true);
    internal Pose ReadPose(int slot) => Read<Pose>(Offset(slot, 1));
    public void Dispose() { view.Dispose(); file.Dispose(); }
}
