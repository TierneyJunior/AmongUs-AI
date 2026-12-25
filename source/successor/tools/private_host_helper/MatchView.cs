#nullable enable
using System;
using System.Text.Json;
using System.Threading;

namespace EHR.PrivateHost;

// Private, read-only views for the PC 7489 match profile. References needed to address
// ordinary actions remain inside the managed runtime. No chat, account or debug state.
internal sealed record Encounter(int Id, uint Control, int Color, float X, float Y,
    float Distance, bool Ally, bool Targetable, bool Visible);
internal sealed record BodyMarker(int Id, int Color, float X, float Y, bool Reachable);
internal sealed record Voter(int Id, int Color, bool Dead, bool Disconnected, bool Reporter, bool Ally,
    uint Binding = 0, string NameKey = "");
// 0 = unchanged game, 1 = conversation, 2 = ballots without chat.
// The ballot has a separate, one-shot deadline. No settings object or
// option packet ever contains the sum of the two clocks.
internal sealed class BallotClock
{
    internal const int Duration = 75;
    private long until;
    private uint meeting;
    internal bool Started => until != 0;
    internal static bool Supported(int talk, int vote) =>
        talk is >= 0 and <= 300 && vote > 0 && vote <= 300 - talk;

    internal void Reset(uint number = 0)
    {
        meeting = number;
        until = 0;
    }

    internal int Phase(uint number, int stage) =>
        number == 0 || number != meeting || stage is < 1 or > 3 ? 0 :
        !Started ? 1 : stage == 1 ? 0 : 2;

    internal static bool Due(int talk, int vote, float elapsed, float step) =>
        Supported(talk, vote) && elapsed >= talk && float.IsFinite(elapsed) &&
        float.IsFinite(step) && step >= 0 && elapsed + Math.Min(.5f, step) >= talk + vote - .001f;

    internal bool Begin(uint number, int stage, long now, bool pending)
    {
        if (Started || !pending || stage is not (2 or 3) || Phase(number, stage) != 1 || now <= 0) return false;
        until = now + 1000L * Duration;
        return true;
    }

    internal float Remaining(long now) => !Started ? 0 : Math.Clamp((until - now) / 1000f, 0, Duration);

    // Keep the current voting HUD and its votes. For a shorter ordinary
    // timer, the second clock owns the countdown until the last native
    // interval. Expiry always returns control to normal end-of-vote logic.
    internal float VotingElapsed(int talk, int vote, long now) =>
        talk + Math.Max(.001f, vote - Remaining(now));

    // Bind a countdown to the exact set of locally registered seats. A
    // spare human joining or replacing a guest cannot inherit this mode.
    internal static bool LocalSeats(Room room, ReadOnlySpan<Registration> registrations)
    {
        if (room.Phase != RoomPhase.Countdown || room.Occupied is < 2 or > 15 ||
            room.Members.Count != room.Occupied) return false;
        Span<int> ids = stackalloc int[15];
        ids[0] = room.Host;
        int count = 1;
        foreach (var r in registrations)
        {
            if (!r.Valid(room, room.Tick)) continue;
            if (r.Match != 1 || count >= room.Occupied) return false;
            ids[count++] = r.Actor.Client;
        }
        return count == room.Occupied && RoomMembers.From(ids[..count]) == room.Members;
    }
}
internal sealed record Debate(uint Number, int Phase, float SecondsLeft, bool CanSpeak, bool CanVote,
    bool CanSkip, bool OwnVote, bool Emergency, Voter[] Players, int MessageLimit = 0, int BallotPhase = 0)
{
    internal bool OpenChat => CanSpeak && BallotPhase != 2;
    internal bool OpenBallot => CanVote && !OwnVote && BallotPhase != 1;

    internal static float Remaining(int talk, int vote, float elapsed, int displayed, long votingMs)
    {
        if (vote == 0) return 300;
        float left = Math.Max(0, talk + vote - elapsed);
        // EHR caches UpdateTimerText for both phases. At the transition the
        // last 1s of discussion may still be shown on a fresh voting HUD.
        // Use the configured deadline until this HUD has had time to update.
        return votingMs >= 500 && displayed > 0 ? Math.Min(left, displayed) : left;
    }
}
internal sealed record Station(int Id, int Room, float X, float Y, float Range, bool FromBelow, bool Reachable,
    int FromStep = 0, int ToStep = 0);
// A panel is not a set of targetable encounters. Never include a player
// number, position, name, faction, role, movement vector or target handle.
internal sealed record CameraImage(string Corridor, int[] Suits, int[] Bodies);
internal sealed record CameraConsole(Station? Desk, bool Watching, byte Release, CameraImage[]? Images);
internal readonly record struct Lens(float X, float Y, float HalfHeight, float Aspect)
{
    // Require the middle of the visible suit to be comfortably within the
    // actual feed. Discard all partially clipped and indeterminate shapes.
    internal bool Contains(float x, float y) =>
        X is > -24 and < 20 && Y is > -20 and < 8 && HalfHeight is >= .6f and <= 7 &&
        Aspect is >= .45f and <= 3 && Math.Abs(x - X) < HalfHeight * Math.Min(Aspect, 1.6f) - .32f &&
        Math.Abs(y - Y) < HalfHeight - .4f;
}
internal sealed record Duty(int Id, int Index, int Type, int Steps, int StartRoom, bool Done, Station[] Stops,
    int[] Sequence, int Use = 0);
internal sealed record Crisis(int System, Station[] Stops, int State, float Remaining);
internal sealed record Passage(int Id, float X, float Y, float Range, bool Reachable, bool Allowed, int[] Links);
internal sealed record RoomLimit(float Left, float Right, float Bottom, float Top)
{
    internal bool Within(float x, float y) => x >= Left && x <= Right && y >= Bottom && y <= Top;
}
internal sealed record WalkSurface(float X, float Y, int Sequence, int Axes, float Speed,
    int Stable, int Queue, int DurationMs, string Floor = "", float FixedSeconds = .02f,
    int Lengths = 0, int Separating = 0, RoomLimit? Restricted = null, int Approach = 0,
    bool Parked = false)
{
    internal const int MaxTenths = 12;
    internal int FinalHundredths(int bit)
    {
        int shift = bit switch { 1 => 0, 2 => 4, 4 => 8, 8 => 12, _ => -1 };
        if (shift < 0 || Restricted != null || Approach is <= 0 or > 65535 ||
            ((Axes | Separating) & bit) != 0 || ((Lengths >> shift) & 15) != 0) return 0;
        int n = (Approach >> shift) & 15;
        return n is >= 2 and <= 9 ? n : 0;
    }
    // Axes remains the permission for three tenths. The four low nibbles
    // in Lengths specify independent clearances for left, right, down, up.
    internal int Clear(int bit)
    {
        int shift = bit switch { 1 => 0, 2 => 4, 4 => 8, 8 => 12, _ => -1 };
        if (shift < 0) return 0;
        if (Lengths == 0) return (Axes & bit) == bit ? 3 : 0;
        int n = (Lengths >> shift) & 15;
        return n <= MaxTenths && (n >= 3) == ((Axes & bit) != 0) ? n : 0;
    }
}
internal static class FloorGrid
{
    internal const int Width = 168, Height = 104, Cells = Width * Height;
    internal const float Unit = .25f, Left = -23, Bottom = -19;
    internal static float X(int cell) => Left + cell % Width * Unit;
    internal static float Y(int cell) => Bottom + cell / Width * Unit;
    internal static int Cell(float x, float y) =>
        Math.Clamp((int)Math.Round((x - Left) / Unit), 0, Width - 1) +
        Width * Math.Clamp((int)Math.Round((y - Bottom) / Unit), 0, Height - 1);
    internal static bool Open(byte[] bits, int cell) => cell >= 0 && cell < Cells &&
        bits.Length == Cells / 8 && (bits[cell / 8] & (1 << (cell % 8))) != 0;
    // A chart can span the role intro and play only if the actual feet and
    // static collision layers agree. Tolerance is well below one grid cell.
    internal static bool SameFootprint(float x, float y, float padding, int mask,
        float liveX, float liveY, float livePadding, int liveMask) =>
        mask != 0 && mask == liveMask && Math.Abs(x - liveX) <= .02f &&
        Math.Abs(y - liveY) <= .02f && Math.Abs(padding - livePadding) <= .02f;
}
internal sealed record TeamMember(int Id, int Color);
internal sealed record PersonalOptions(float Kill, float Engineer, float VentDuration, float Shift, float ShiftDuration,
    float Phantom, float PhantomDuration, float Protect, bool Pets, bool GhostTasks,
    float VitalDelay, float VitalBattery, float TrackDelay, float TrackDuration, float TrackCooldown,
    float JudgeThreshold, float SpiritCooldown);
internal sealed record VisibleSign(int Player, string Marks, bool Threat, bool Friendly, bool Designated,
    string Title, string Clue, string Badge = "");
internal sealed record InstrumentDisplay(int Serial, string Function, int Bearing, int[] Down, int Remaining);
internal sealed record RoleSignals(int Hooks, bool PetAttack, bool PetSkill, bool VoteSelect, bool Blocked,
    bool Necronomicon, int Done, int Total, string[] Cues, VisibleSign[] Signs,
    InstrumentDisplay Instrument, int[] Images, int JudgeBase, int Direction, int Region, int Restricted,
    int Timer, bool Hold, bool Overrule);
internal sealed record UseState(ushort VentSid, byte ScanRequest, byte ScanRelease, byte ScanCounter,
    bool Pet, float PetX, float PetY, long Speech, long Murder, uint LastTarget, int Sabotages,
    int Visuals, int ReactorHand, bool Judge, bool SelectMeeting, RoleSignals? Signals,
    int ArmedTarget = -1, string SpeechMark = "")
{
    // Only used inside the helper and managed client. A counted speech event
    // alone could be a mod notification borrowing the same speaker object.
    internal static string Mark(string text) => string.IsNullOrWhiteSpace(text) || text.Length > 128
        ? "" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(text.Trim())));
}
internal sealed record OwnPowers(string Role, string[] Modifiers, string Faction, string Basis,
    bool Tasks, bool Kill, bool Sabotage, bool Vent, bool Report, bool Pet, bool AbilityReady,
    float Charges, float Cooldown, float Range, bool Shifted, bool Invisible, bool Immobile,
    string Ghost, TeamMember[] Allies, string Notice, PersonalOptions Options);
// Only this guest's stationary playback buffer. This is never a walk
// permit, a task surface, or part of the model's player observation.
internal sealed record WaitingTail(ushort Sequence, short Count, float X, float Y)
{
    // Receiver sometimes keeps copies of the last position after playback stops.
    // A closed loop with one travelling point is NOT a stopped receiver.
    internal static bool AtRest(long heldMs, int count, float speedSquared, float transformGap,
        float maxDistance) =>
        heldMs >= 625 && count is >= 2 and <= MotionSample.RefillWindow &&
        speedSquared is >= 0 and <= .0001f && transformGap is >= 0 and < .01f &&
        maxDistance is >= 0 and <= .004f;
}

internal sealed record MatchView(long Tick, long Round, uint Ship, int Phase, int Host,
    Identity Actor, long Revision, long Life, uint Physics, bool Dead, bool Ready, bool InVent,
    int Inside, string Area, int Color, float X, float Y, WalkSurface? Walk, OwnPowers? Powers,
    Encounter[] Nearby, BodyMarker[] Bodies, Duty[] Tasks, Passage[] Vents, Crisis[] Alarms,
    Station? Button, Debate? Meeting, bool CanSabotage, int Reported, int Errors, UseState? Uses = null,
    CameraConsole? Cameras = null, WaitingTail? Waiting = null)
{
    internal bool Valid(Room room, Identity id, long now) =>
        Tick > 0 && now >= Tick && now - Tick <= 600 && Actor == id && id.Valid(room.Host) &&
        Host == room.Host && Phase == (int)room.Phase && Ship == room.Ship && Round == room.Round &&
        RoomMatches(room) && Revision > 0 && Life > 0 && Physics > 0 &&
        X is > -60 and < 60 && Y is > -60 and < 60 &&
        Nearby is { Length: <= 14 } && Bodies is { Length: <= 15 } && Tasks is { Length: <= 30 } &&
        Vents is { Length: <= 32 } && Alarms is { Length: <= 8 } &&
        (Powers == null || Powers.Modifiers is { Length: <= 64 } && Powers.Allies is { Length: <= 14 }) &&
        (Meeting == null || room.Phase == RoomPhase.Meeting && Meeting.Number != 0 &&
            Meeting.BallotPhase is >= 0 and <= 2 && Meeting.Players is { Length: > 0 and <= 15 });

    private static bool RoomMatches(Room room) =>
        room.Phase is RoomPhase.Playing or RoomPhase.Meeting && room.Ship > 0 && room.Round > 0;
}

internal sealed partial class SessionMap
{
    // One publisher and a bounded per-recipient page. Odd stamps mean a write is in progress.
    private const int PageBytes = 32768;
    private static int Page(int slot) => slot is >= 0 and < Slots
        ? Size * (1 + 2 * Slots) + slot * PageBytes : throw new ArgumentOutOfRangeException(nameof(slot));
    private readonly long[] readVersions = new long[Slots];
    private readonly MatchView?[] readCache = new MatchView?[Slots];
    private static readonly JsonSerializerOptions Format = new() { MaxDepth = 10 };

    internal void PublishMatch(int slot, MatchView? snapshot)
    {
        if (!publisher) throw new InvalidOperationException("Publisher only");
        int offset = Page(slot);
        if (snapshot == null) { view.Write(offset, 0L); return; }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, Format);
        if (bytes.Length > PageBytes - 16)
        {
            view.Write(offset, 0L);
            throw new InvalidOperationException("Private view exceeds page");
        }
        // The revision must survive clearing a page, including after a new binding.
        long stamp = checked((view.ReadInt64(offset + 8) & ~1L) + 2);
        view.Write(offset, stamp - 1);
        Thread.MemoryBarrier();
        view.Write(offset + 8, stamp);
        view.WriteArray(offset + 16, bytes, 0, bytes.Length);
        Thread.MemoryBarrier();
        view.Write(offset, (stamp << 16) | (long)(bytes.Length << 1));
    }

    internal MatchView? ReadMatch(int slot)
    {
        int offset = Page(slot);
        for (int attempt = 0; attempt < 3; ++attempt)
        {
            long stamp = view.ReadInt64(offset);
            if (stamp <= 0) return null;
            if ((stamp & 1) != 0) { Thread.SpinWait(32); continue; }
            if (readVersions[slot] == stamp) return readCache[slot];
            int size = (int)((stamp & 65535L) >> 1);
            if (size <= 0 || size > PageBytes - 16) return null;
            Thread.MemoryBarrier();
            var bytes = new byte[size];
            if (view.ReadArray(offset + 16, bytes, 0, size) != size) return null;
            Thread.MemoryBarrier();
            if (view.ReadInt64(offset) != stamp) continue;
            var state = JsonSerializer.Deserialize<MatchView>(bytes, Format);
            readCache[slot] = state;
            readVersions[slot] = stamp;
            return state;
        }
        return null;
    }
}
