using System.IO.MemoryMappedFiles;
using EHR.LightweightPeer;

namespace EHR.LightweightTransport;

// Test-only one-way observation from the same Windows user's cooperating Local host.
// No files, raw packets, remote control API or exported coordinates. This is a trusted
// VM test fixture, not authentication of other software running as that user.
internal sealed record LobbyStepSample(long Tick, int Client, byte Player, uint Control, uint Transform,
    ushort Sequence, float X, float Y, bool Settled)
{
    public override string ToString() => "Local lobby step observation";
    internal bool Fresh => Environment.TickCount64 - Tick is >= 0 and <= 150;
    internal bool InArea => float.IsFinite(X) && float.IsFinite(Y)
        && X is >= -2.1f and <= -1.15f && Y is >= 2.25f and <= 2.65f;

    internal static LobbyStepSample? Read(int hostPid)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var map = MemoryMappedFile.OpenExisting(@"Local\EhrWalk2-" + hostPid, MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, 48, MemoryMappedFileAccess.Read);
            long generation = view.ReadInt64(0);
            if (generation <= 0 || (generation & 1) != 0) return null;
            Thread.MemoryBarrier();
            // V2 observer reports 1 for a clear step or 2 for a verified 250 ms stop.
            int state = view.ReadInt32(40);
            var sample = new LobbyStepSample(view.ReadInt64(8), view.ReadInt32(16), view.ReadByte(20),
                view.ReadUInt32(24), view.ReadUInt32(28), view.ReadUInt16(22), view.ReadSingle(32), view.ReadSingle(36),
                state == 2);
            bool clear = state is 1 or 2 && view.ReadInt32(44) == hostPid;
            Thread.MemoryBarrier();
            return clear && generation == view.ReadInt64(0) && sample.Fresh ? sample : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
}

// Separate, position-free diagnostic for the private Skeld intro. A sequence
// comparison cannot restore an invalidated pose or authorize a write.
internal sealed record SkeldCursorSample(long Tick, int Client, byte Player, uint Control,
    uint Transform, ushort LobbySequence, ushort CurrentSequence)
{
    public override string ToString() => "Local Skeld cursor observation";

    internal LanCursorComparison Compare(ushort received)
    {
        if (received == CurrentSequence) return LanCursorComparison.Current;
        if (received == LobbySequence) return LanCursorComparison.LobbyOnly;
        return unchecked((ushort)(received - CurrentSequence)) switch
        {
            1 => LanCursorComparison.OneAhead,
            ushort.MaxValue => LanCursorComparison.OneBehind,
            32768 => LanCursorComparison.Different,
            < 32768 => LanCursorComparison.Ahead,
            _ => LanCursorComparison.Behind
        };
    }

    internal static SkeldCursorSample? Read(int hostPid)
    {
        if (!OperatingSystem.IsWindows() || hostPid <= 0) return null;
        try
        {
            using var map = MemoryMappedFile.OpenExisting(@"Local\EhrSkeldCursor1-" + hostPid, MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, 40, MemoryMappedFileAccess.Read);
            long generation = view.ReadInt64(0);
            if (generation <= 0 || (generation & 1) != 0) return null;
            Thread.MemoryBarrier();
            if (view.ReadInt32(36) != hostPid || view.ReadUInt16(32) != 1) return null;
            var sample = new SkeldCursorSample(view.ReadInt64(8), view.ReadInt32(16), view.ReadByte(20),
                view.ReadUInt32(24), view.ReadUInt32(28), view.ReadUInt16(22), view.ReadUInt16(34));
            Thread.MemoryBarrier();
            return generation == view.ReadInt64(0) ? sample : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (ArgumentException) { return null; }
    }
}

// Private two-seat Skeld test. One guest-only observation, scoped to a trusted
// same-user host. The PID routes the mapping and does not authenticate it.
internal enum LobbyPlacement : byte { Unchanged = 1, SingleSnap = 2 }

// V2 is published only while the host verifies each of this guest's original
// task instances at step zero, incomplete, in sequential ID order. The high
// bit confirms a known first room for selected multi-stage tasks.
internal sealed class InitialTaskSample
{
    private readonly byte[] entries;
    internal uint? SurveyedRooms { get; }
    internal InitialTaskSample(ReadOnlySpan<byte> values, uint? surveyedRooms = null)
    {
        entries = values.ToArray();
        SurveyedRooms = surveyedRooms;
    }
    internal bool ValidRooms(uint inside) => SurveyedRooms is uint surveyed
        ? entries.Length is >= 1 and <= 30 && surveyed < (1u << entries.Length) && (inside & ~surveyed) == 0
        : inside == 0;
    internal bool SameAs(InitialTaskSample? other) => other != null && SurveyedRooms == other.SurveyedRooms
        && entries.AsSpan().SequenceEqual(other.entries);
    internal bool ConfirmedRoom(int i) => (entries[i] & 128) != 0;
    internal bool Matches(IReadOnlyList<OfflineOwnTaskAssignmentEntry> tasks)
    {
        if (entries.Length is < 1 or > 30 || tasks.Count != entries.Length) return false;
        for (int i = 0; i < entries.Length; ++i)
        {
            var task = tasks[i];
            if (task.TaskId != i || task.MapTaskIndex >= 30 || (entries[i] & 127) != task.MapTaskIndex
                || task.CatalogueType == null || ConfirmedRoom(i) && task.CatalogueType is not
                    (OfflineSkeldTaskType.FuelEngines or OfflineSkeldTaskType.DivertPower or OfflineSkeldTaskType.EmptyChute
                     or OfflineSkeldTaskType.EmptyGarbage or OfflineSkeldTaskType.AlignEngineOutput)) return false;
        }
        return true;
    }
}

// V10 host observation, supplied only at a settled stop inside an own
// starting room. Target is projected into body coordinates using this actor's
// true-position offset. Proximity does not grant the right to use a console.
internal sealed record SkeldConsoleTarget(byte Task, float X, float Y, float Radius, bool BelowOnly)
{
    public override string ToString() => "Own console approach";
    internal bool Valid(SkeldStepSample s) => s.Stopped && s.InStartRoom(Task)
        && X is > -23 and < 19 && Y is > -19 and < 7 && Radius is >= 0.25f and <= 3f
        && Gap(s) <= 8;
    internal double Gap(SkeldStepSample s) => Math.Sqrt((X - s.X) * (X - s.X) + (Y - s.Y) * (Y - s.Y));
    internal bool InRange(SkeldStepSample s) => Valid(s) && Gap(s) + 0.03 <= Radius
        && (!BelowOnly || s.Y + 0.03f < Y);
    internal bool Matches(SkeldConsoleTarget? other) => other != null && Task == other.Task
        && Radius == other.Radius && BelowOnly == other.BelowOnly
        && Math.Abs(X - other.X) <= 0.005f && Math.Abs(Y - other.Y) <= 0.005f;
}

// V13. Class tags are independent of map indices and TaskTypes. Known classes
// identify only a candidate input path. Never infer a visible panel or a click.
internal enum SkeldPanel : byte
{
    Unknown = 0,
    MedScanMinigame = 1,
    CardSlideGame = 2,
    CourseMinigame = 3,
    SimonSaysGame = 4,
    WeaponsMinigame = 5,
    ShieldMinigame = 6,
    NavigationMinigame = 7,
    LeafMinigame = 8,
    SweepMinigame = 9,
    UnlockManifoldsMinigame = 10,
    SampleMinigame = 11,
    AlignGame = 12,
    EmptyGarbageMinigame = 13,
    RefuelStage = 14,
    DivertPowerMetagame = 15,
}

internal enum SkeldInputPreview
{
    None,
    ObserveScan,
    TakeCard,
    LocateCourseStart,
    ObserveSequence,
    FindAsteroid,
    FindUnlitShield,
    LocateCrosshair,
    FindLeaf,
    ObserveSpinner,
    FindFirstButton,
    LocateStartButton,
    LocateHandle,
    LocateLever,
    LocateFuelButton,
    LocateSlider,
}

// A host-assisted, ordinary task candidate, never a Use result. Match the
// actor's received assignment independently before retaining any evidence.
internal sealed record SkeldTaskOffer(byte Task, byte MapIndex, OfflineSkeldTaskType Type, SkeldPanel Panel)
{
    public override string ToString() => "Own task candidate";
    // Match all three sources before choosing an input adapter. Discard
    // the preview locally. It contains neither a target nor a puzzle answer.
    internal SkeldInputPreview Preview() => (Type, MapIndex, Panel) switch
    {
        (OfflineSkeldTaskType.SubmitScan, 4, SkeldPanel.MedScanMinigame)
            => SkeldInputPreview.ObserveScan,
        (OfflineSkeldTaskType.SwipeCard, 0, SkeldPanel.CardSlideGame)
            => SkeldInputPreview.TakeCard,
        (OfflineSkeldTaskType.ChartCourse, 12, SkeldPanel.CourseMinigame)
            => SkeldInputPreview.LocateCourseStart,
        (OfflineSkeldTaskType.StartReactor, 7, SkeldPanel.SimonSaysGame)
            => SkeldInputPreview.ObserveSequence,
        (OfflineSkeldTaskType.ClearAsteroids, 2, SkeldPanel.WeaponsMinigame)
            => SkeldInputPreview.FindAsteroid,
        (OfflineSkeldTaskType.PrimeShields, 18, SkeldPanel.ShieldMinigame)
            => SkeldInputPreview.FindUnlitShield,
        (OfflineSkeldTaskType.StabilizeSteering, 16, SkeldPanel.NavigationMinigame)
            => SkeldInputPreview.LocateCrosshair,
        (OfflineSkeldTaskType.CleanO2Filter, 13, SkeldPanel.LeafMinigame)
            => SkeldInputPreview.FindLeaf,
        (OfflineSkeldTaskType.CalibrateDistributor, 11, SkeldPanel.SweepMinigame)
            => SkeldInputPreview.ObserveSpinner,
        (OfflineSkeldTaskType.UnlockManifolds, 14, SkeldPanel.UnlockManifoldsMinigame)
            => SkeldInputPreview.FindFirstButton,
        (OfflineSkeldTaskType.InspectSample, 5, SkeldPanel.SampleMinigame)
            => SkeldInputPreview.LocateStartButton,
        (OfflineSkeldTaskType.AlignEngineOutput, 3, SkeldPanel.AlignGame)
            => SkeldInputPreview.LocateHandle,
        (OfflineSkeldTaskType.EmptyChute, 8, SkeldPanel.EmptyGarbageMinigame)
            => SkeldInputPreview.LocateLever,
        (OfflineSkeldTaskType.EmptyGarbage, 9, SkeldPanel.EmptyGarbageMinigame)
            => SkeldInputPreview.LocateLever,
        (OfflineSkeldTaskType.FuelEngines, 6, SkeldPanel.RefuelStage)
            => SkeldInputPreview.LocateFuelButton,
        (OfflineSkeldTaskType.DivertPower, >= 21 and <= 28, SkeldPanel.DivertPowerMetagame)
            => SkeldInputPreview.LocateSlider,
        _ => SkeldInputPreview.None
    };
    internal bool Matches(SkeldStepSample s, IReadOnlyList<OfflineOwnTaskAssignmentEntry> entries) =>
        s.TaskTrial && s.LongRoute && s.Stopped && s.ConsoleTarget is { } target
        && Task == target.Task && target.InRange(s) && MapIndex < 30 && Task < entries.Count
        && entries[Task] == new OfflineOwnTaskAssignmentEntry(Task, MapIndex, Type)
        && s.InitialTasks?.Matches(entries) == true;
}

internal sealed record SkeldStepSample(long Tick, int Client, byte Player, uint Control, uint Transform,
    ushort Initial, ushort BeforeSpawn, ushort Placed, ushort Current, float X, float Y, bool Stopped,
    LobbyPlacement Placement)
{
    public override string ToString() => "Local Skeld step observation";
    internal byte ClearMask { get; init; }
    internal InitialTaskSample? InitialTasks { get; init; }
    internal bool TerminalHold { get; init; }
    // V3 and later publish a count of settled segments. The
    // controller fills in the course locally, never from the shared view.
    internal int? SettledSteps { get; init; }
    internal bool Strides { get; init; }
    internal bool FollowCourse { get; init; }
    internal bool MultiWaypoint { get; init; }
    internal bool ExtendedCourse { get; init; }
    internal bool ConsoleTrial { get; init; }
    internal bool LongRoute { get; init; }
    internal bool TaskTrial { get; init; }
    internal SkeldTaskOffer? Offer { get; init; }
    // V11 byte 95. Only additional axes swept for one final 0.10-unit step.
    internal byte FinalStepMask { get; init; }
    internal SkeldConsoleTarget? ConsoleTarget { get; init; }
    // V9 and later. Bits refer to the original assignment order of this actor.
    internal uint InsideRooms { get; init; }
    internal bool InStartRoom(uint task) => task < 30 && (InsideRooms & (1u << (int)task)) != 0;
    internal int StepLimit => GroupSize > 0 && Strides ? TransportOperationPolicy.MaxCourseSteps :
        LongRoute ? TransportOperationPolicy.MaxLongRouteSteps :
        ExtendedCourse ? TransportOperationPolicy.MaxExtendedSteps :
        MultiWaypoint ? TransportOperationPolicy.MaxWaypointSteps :
        FollowCourse ? TransportOperationPolicy.MaxCourseSteps : 3;
    internal int SampleCount => Strides ? PeerCodec.StrideSamples : PeerCodec.LobbyStepSamples;
    internal LocalSkeldRoute.Course? Course { get; init; }
    internal StepHeading Heading { get; init; } = StepHeading.Left;
    internal bool Valid(long now) => Tick > 0 && now - Tick is >= 0 and <= 150
        && (!TerminalHold || Stopped && InitialTasks != null)
        && (!Strides || SettledSteps.HasValue)
        && (!FollowCourse || Strides)
        && (!MultiWaypoint || FollowCourse)
        && (!ExtendedCourse || MultiWaypoint)
        && (InitialTasks?.SurveyedRooms == null || ExtendedCourse)
        && (InitialTasks?.ValidRooms(InsideRooms) ?? InsideRooms == 0)
        && (!ConsoleTrial || InitialTasks?.SurveyedRooms != null)
        && (!LongRoute || ConsoleTrial)
        && (!TaskTrial || LongRoute)
        && (Offer == null || TaskTrial && Offer.MapIndex < 30 && ConsoleTarget is { } offered
            && Offer.Task == offered.Task && offered.InRange(this))
        && (FinalStepMask == 0 || LongRoute && ConsoleTarget != null && FinalStepMask <= 15
            && (FinalStepMask & ClearMask) == 0 && !ConsoleTarget.InRange(this))
        && (ConsoleTarget == null || ConsoleTrial && ConsoleTarget.Valid(this))
        && (MultiWaypoint && Stopped ? X is > -23 and < 19 && Y is > -19 and < 7
            : (FollowCourse || GroupSize > 0 && Strides) && Stopped ? X is > -5.5f and < 5.5f && Y is > -3.5f and < 6
            : X is > -3 and < 3 && Y is > -3 and < 6)
        && Control != 0 && Transform != 0
        && (Placement == LobbyPlacement.Unchanged && BeforeSpawn == Initial
            || Placement == LobbyPlacement.SingleSnap && unchecked((ushort)(BeforeSpawn - Initial)) == 1)
        && unchecked((ushort)(Placed - BeforeSpawn)) == 2
        && (SettledSteps is int steps
            ? steps >= 0 && steps <= StepLimit && Stopped == (steps > 0) && InitialTasks != null && !TerminalHold
                && unchecked((ushort)(Current - Placed)) == steps * SampleCount
            : unchecked((ushort)(Current - Placed)) == (Stopped ? PeerCodec.LobbyStepSamples : 0));

    internal static SkeldStepSample? Read(int pid) => ReadMapping(pid, @"Local\EhrSkeldStep2-" + pid);

    internal static SkeldStepSample? ReadPair(int pid, int slot) => slot is 1 or 2
        ? ReadMapping(pid, @"Local\EhrPairStep1-" + pid + "-" + slot) : null;

    internal static SkeldStepSample? ReadRoute(int pid, int slot) => slot is 1 or 2
        ? ReadMapping(pid, @"Local\EhrPairRoute1-" + pid + "-" + slot, route: true) : null;

    internal int GroupSize { get; init; }
    internal static SkeldStepSample? ReadGroupCourse(int pid, int slot, int guests) =>
        guests is >= 1 and <= 14 && slot >= 1 && slot <= guests
        ? ReadMapping(pid, @"Local\EhrGroupRoute2-" + pid + "-" + guests + "-" + slot,
            route: true, initial: true, sequence: true, strides: true, groupSize: guests) : null;
    internal static SkeldStepSample? ReadGroup(int pid, int slot, int guests) =>
        guests is >= 1 and <= 14 && slot >= 1 && slot <= guests
            ? ReadMapping(pid, @"Local\EhrGroupRoute1-" + pid + "-" + guests + "-" + slot,
                route: true, initial: true, groupSize: guests) : null;

    internal static SkeldStepSample? ReadInitialRoute(int pid, int slot) => slot is 1 or 2
        ? ReadMapping(pid, @"Local\EhrPairRoute2-" + pid + "-" + slot, route: true, initial: true) : null;

    internal static SkeldStepSample? ReadSequence(int pid, int slot) => slot is 1 or 2
        ? ReadMapping(pid, @"Local\EhrPairRoute3-" + pid + "-" + slot, route: true, initial: true, sequence: true) : null;

    internal static SkeldStepSample? ReadStrides(int pid, int slot) => slot is 1 or 2
        ? ReadMapping(pid, @"Local\EhrPairRoute4-" + pid + "-" + slot, route: true, initial: true, sequence: true, strides: true) : null;

    internal static SkeldStepSample? ReadCourse(int pid, int slot) => slot is 1 or 2
        ? ReadMapping(pid, @"Local\EhrPairRoute5-" + pid + "-" + slot, route: true, initial: true,
            sequence: true, strides: true, course: true) : null;

    internal static SkeldStepSample? ReadTaskOffer(int pid, int slot) => slot is 1 or 2
        ? ReadMapping(pid, @"Local\EhrPairRoute13-" + pid + "-" + slot, route: true, initial: true,
            sequence: true, strides: true, course: true, multi: true, extended: true, taskRoom: true,
            console: true, longRoute: true, taskTrial: true) : null;

    internal static SkeldStepSample? ReadLongRoute(int pid, int slot) => slot is 1 or 2
        ? ReadMapping(pid, @"Local\EhrPairRoute11-" + pid + "-" + slot, route: true, initial: true,
            sequence: true, strides: true, course: true, multi: true, extended: true, taskRoom: true,
            console: true, longRoute: true) : null;

    internal static SkeldStepSample? ReadConsole(int pid, int slot) => slot is 1 or 2
        ? ReadMapping(pid, @"Local\EhrPairRoute10-" + pid + "-" + slot, route: true, initial: true,
            sequence: true, strides: true, course: true, multi: true, extended: true, taskRoom: true, console: true) : null;

    internal static SkeldStepSample? ReadTaskRoom(int pid, int slot) => slot is 1 or 2
        ? ReadMapping(pid, @"Local\EhrPairRoute9-" + pid + "-" + slot, route: true, initial: true,
            sequence: true, strides: true, course: true, multi: true, extended: true, taskRoom: true) : null;

    internal static SkeldStepSample? ReadExtended(int pid, int slot) => slot is 1 or 2
        ? ReadMapping(pid, @"Local\EhrPairRoute8-" + pid + "-" + slot, route: true, initial: true,
            sequence: true, strides: true, course: true, multi: true, extended: true) : null;

    internal static SkeldStepSample? ReadDetours(int pid, int slot) => slot is 1 or 2
        ? ReadMapping(pid, @"Local\EhrPairRoute7-" + pid + "-" + slot, route: true, initial: true,
            sequence: true, strides: true, course: true, multi: true) : null;

    internal static SkeldStepSample? ReadWaypoints(int pid, int slot) => slot is 1 or 2
        ? ReadMapping(pid, @"Local\EhrPairRoute6-" + pid + "-" + slot, route: true, initial: true,
            sequence: true, strides: true, course: true, multi: true) : null;

    private static SkeldStepSample? ReadMapping(int pid, string name, bool route = false, bool initial = false,
        bool sequence = false, bool strides = false, bool course = false, bool multi = false, bool extended = false, bool taskRoom = false,
        bool console = false, bool longRoute = false, bool taskTrial = false, int groupSize = 0)
    {
        if (!OperatingSystem.IsWindows() || pid <= 0) return null;
        try
        {
            using var map = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, taskTrial ? 112 : console ? 108 : taskRoom ? 93 : sequence ? 85 : initial ? 84 : 52, MemoryMappedFileAccess.Read);
            long generation = view.ReadInt64(0);
            if (generation <= 0 || (generation & 1) != 0) return null;
            Thread.MemoryBarrier();
            byte state = view.ReadByte(21);
            if (view.ReadInt32(48) != pid || state is not (1 or 2) && !(initial && state == 3)) return null;
            var sample = new SkeldStepSample(view.ReadInt64(8), view.ReadInt32(16), view.ReadByte(20),
                view.ReadUInt32(24), view.ReadUInt32(28), view.ReadUInt16(22), view.ReadUInt16(32),
                view.ReadUInt16(34), view.ReadUInt16(36), view.ReadSingle(40), view.ReadSingle(44), state is 2 or 3,
                (LobbyPlacement)view.ReadByte(38)) { ClearMask = route ? view.ReadByte(39) : (byte)0 };
            if (initial)
            {
                int count = view.ReadByte(52);
                if (count is < 1 or > 30 || view.ReadByte(53) != (groupSize > 0 ? (sequence ? 15 : 14) : taskTrial ? 13 : longRoute ? 11 : console ? 10 : taskRoom ? 9 : extended ? 8 : multi ? 6 : course ? 5 : strides ? 4 : sequence ? 3 : 2)) return null;
                byte[] values = new byte[count];
                if (view.ReadArray(54, values, 0, count) != count) return null;
                sample = sample with { GroupSize = groupSize, InitialTasks = new InitialTaskSample(values, taskRoom ? view.ReadUInt32(85) : null),
                    InsideRooms = taskRoom ? view.ReadUInt32(89) : 0, TerminalHold = state == 3,
                    SettledSteps = sequence ? view.ReadByte(84) : null, Strides = strides, FollowCourse = course,
                    MultiWaypoint = multi, ExtendedCourse = extended, ConsoleTrial = console, LongRoute = longRoute };
                if (console)
                {
                    int index = view.ReadByte(93), below = view.ReadByte(94);
                    if (index > count || below > 1) return null;
                    sample = sample with { FinalStepMask = view.ReadByte(95) };
                    if (index != 0)
                        sample = sample with { ConsoleTarget = new((byte)(index - 1), view.ReadSingle(96),
                            view.ReadSingle(100), view.ReadSingle(104), below == 1) };
                    if (taskTrial)
                    {
                        int task = view.ReadByte(108);
                        byte mapIndex = view.ReadByte(109), type = view.ReadByte(110);
                        var panel = (SkeldPanel)view.ReadByte(111);
                        if (!Enum.IsDefined(panel) || (task == 0 ? mapIndex != 0 || type != 0 || panel != SkeldPanel.Unknown :
                            state != 2 || task != index || mapIndex != (values[task - 1] & 127))) return null;
                        sample = sample with { TaskTrial = true, Offer = task == 0 ? null :
                            new((byte)(task - 1), mapIndex, (OfflineSkeldTaskType)type, panel) };
                    }
                }
            }
            Thread.MemoryBarrier();
            return generation == view.ReadInt64(0) && sample.Valid(Environment.TickCount64) ? sample : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (ArgumentException) { return null; }
    }
}

internal sealed partial class TransportController
{
    internal bool SkeldStepProbe { get; init; }
    internal bool SkeldStepAttempted { get { lock (sync) return current?.StepOrigin is not null; } }

    // The Ready actor is used solely for intro continuity. Authorize the
    // current actor only after any temporary disconnect flags have cleared.
    private bool StepSubject(Attempt a, ActorEpoch ready, ActorEpoch actor, SkeldStepSample s) =>
        a.OperationPolicy == TransportOperationPolicy.LocalIntro && a.GameCode == LanAdmissionProfile.GameCode
        && a.LocalReadyAttempted && a.LocalNameAttempted && a.OwnLabelReply && !a.PreexistingLabel
        && a.LocalColorAttempted && a.OwnColorReply && !a.ColorRevoked && s.Valid(clock.HostTick)
        && a.Protocol.LocalIntroRestored && a.Protocol.LocalIntroMatches(ready, completing: true)
        && a.Protocol.Snapshot.Actor == actor
        && a.Protocol.LocalIntroCursor() is { Revision: null } cursor && cursor.Sequence == s.Initial
        && a.Protocol.MatchesLocalWalker(s.Client, s.Player, s.Control, s.Transform, s.Initial);

    private static byte[] StepBody(Attempt a, SkeldStepSample s) =>
        PeerCodec.LocalWalkStep(a.GameCode, s.Transform, unchecked((ushort)(s.Current + 1)), s.X, s.Y, 0, s.Heading,
            initialRoute: s.InitialTasks != null, strideTenths: s.Strides ? s.Course!.Tenths : null);

    internal bool TryQueueSkeldStep(long epoch, ActorEpoch ready, SkeldStepSample s)
    {
        lock (sync)
        {
            var a = current;
            if (!SkeldStepProbe || !LocalReadyProbe || !LocalShipProbe || a is null || a.Epoch != epoch
                || !IsCurrentActive(a) || !a.Connected || !InLocalCountdown(a) || a.StepOrigin is not null
                || a.Inbound.Count != 0 || a.Outbound.Count != 0 || a.Sending || TemporalFailure(a) is not null
                || a.SendAttempts >= a.OperationPolicy.MaxSendAttempts || s.Stopped) return false;
            var actor = a.Protocol.Snapshot.Actor;
            if (!StepSubject(a, ready, actor, s)) return false;
            a.Outbound.Enqueue(new(StepBody(a, s), DeliveryKind.Unreliable, AdmissionKind.SkeldStep,
                actor.Round, a.OutputInvalidated.Task, Actor: actor, RequireNoPendingInbound: true,
                Step: s, ReadyActor: ready));
            return true;
        }
    }

    private bool StepConfirmed(Attempt a, ActorEpoch ready, SkeldStepSample? final) =>
        a.StepOrigin is { } origin && a.StepActor is ActorEpoch actor && final is { Stopped: true } s
        && StepSubject(a, ready, actor, s) && s.Tick - origin.Tick >= 250
        && s.Initial == origin.Initial && s.Placed == origin.Placed && s.Placement == origin.Placement
        && Math.Abs(s.X - origin.X + 0.1f) <= 0.01f && Math.Abs(s.Y - origin.Y) <= 0.01f;
}

internal sealed partial class TransportController
{
    internal bool LocalWalkProbe { get; init; }

    // Four fixed 0.1-unit left steps at most. The first measured position is the
    // origin for the whole walk. No direction, target or position from CLI/policy.
    private static bool WalkMatches(Attempt a, ActorEpoch actor, LobbyStepSample sample, TimeSpan now)
    {
        if (sample.Settled != (a.WalkAttempts == 4)
            || !sample.Fresh || !sample.InArea || !a.LocalNameAttempted || !a.OwnLabelReply
            || a.PreexistingLabel || a.LocalPoseRevision is not long rev || a.Protocol.LocalPoseCategory()?.Revision != rev
            || a.Protocol.LocalNameRequest(actor) is null
            || !a.Protocol.MatchesLocalWalker(sample.Client, sample.Player, sample.Control, sample.Transform,
                unchecked((ushort)(sample.Sequence - PeerCodec.LobbyStepSamples * a.WalkAttempts)))) return false;
        if (a.WalkStart is not { } origin)
            return a.WalkAttempts == 0 && Math.Abs(sample.X + 1.35f) <= 0.12f;
        return sample.Tick > a.LastWalkTick && now - a.LastWalkTime >= TimeSpan.FromMilliseconds(225)
            && Math.Abs(sample.X - (origin.X - 0.1f * a.WalkAttempts)) <= 0.035f
            && Math.Abs(sample.Y - origin.Y) <= 0.025f;
    }

    private static byte[] WalkBody(Attempt a, LobbyStepSample sample)
    {
        var origin = a.WalkStart ?? sample;
        return PeerCodec.LocalWalkStep(a.GameCode, sample.Transform, unchecked((ushort)(sample.Sequence + 1)),
            origin.X, origin.Y, a.WalkAttempts);
    }

    internal bool TryLocalWalk(long epoch, ActorEpoch actor, LobbyStepSample sample, int completed)
    {
        lock (sync)
        {
            var a = current;
            if (!LocalWalkProbe || !LocalNameProbe || !LocalAdmissionProbe || a is null || a.Epoch != epoch
                || !IsCurrentActive(a) || !a.Connected || a.OperationPolicy != TransportOperationPolicy.Probe
                || a.GameCode != LanAdmissionProfile.GameCode || a.WalkAttempts != completed || completed is < 0 or > 4
                || a.Inbound.Count != 0 || a.Outbound.Count != 0 || a.Sending || TemporalFailure(a) is not null
                || !WalkMatches(a, actor, sample, clock.Now)) return false;
            if (completed == 4) return true; // Only a matching host observation, never a fifth send.
            if (a.SendAttempts >= a.OperationPolicy.MaxSendAttempts) return false;
            a.Outbound.Enqueue(new(WalkBody(a, sample), DeliveryKind.Unreliable, AdmissionKind.LocalWalk,
                actor.Round, a.OutputInvalidated.Task, Actor: actor, RequireNoPendingInbound: true, Walk: sample));
            return true;
        }
    }
}
