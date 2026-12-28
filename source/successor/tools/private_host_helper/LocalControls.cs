using System;
using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using System.Threading;
using UnityEngine;

namespace EHR.PrivateHost;

// Unity callbacks only. Keep the control channel and UI state in managed code.
[SupportedOSPlatform("windows")]
public sealed class PrivateControls : MonoBehaviour
{
    public PrivateControls(IntPtr pointer) : base(pointer) { }
    public void Update() => PrivateHostPlugin.CheckMenus();
}

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private static ControlDesk panel;
    private static readonly HostFrameWindow hostFrames = new();
    internal static void CheckMenus()
    {
        if (map == null || panel == null) return;
        if (watchRoom && pulseCount < MaxPulses) hostFrames.Add(Time.unscaledDeltaTime);
        PlaceModeLabel(watchRoom && lastLocal.Phase == RoomPhase.Playing);
        try { panel.UpdateMenus(lastLocal, Environment.TickCount64); }
        catch (Exception ex)
        {
            long now = Environment.TickCount64;
            if (now < panel.LogAfter) return;
            panel.LogAfter = now + 10000;
            events?.LogWarning("EHR-AI menu: " + ex);
        }
    }

    // Private one-game mapping. A command is two integers, bound to a
    // lobby and a short clock window. Never accept a text command or path.
    private sealed partial class ControlDesk : IDisposable
    {
        private MemoryMappedFile file;
        private MemoryMappedViewAccessor lane;
        private long sequence, sentAt, now, latest, ack, seenSession;
        private int stage, active, pending, capacity, occupied, free, batch, model, pace, seconds, mask;
        private int brains, voices, voiceFlags, lobbyIndex, meetingIndex;
        private string lobbyModel = "Off", meetingModel = "Off";
        private int returnSeconds = -1;
        private const int RecapCount = 10, ControlsSize = 232 + RecapCount * sizeof(int);
        private readonly int[] debrief = new int[RecapCount];
        private bool lobby, busy, problem, rejected, ended;
        public long LogAfter;
        private const int Paused = 2, Running = 3, Stopped = 5, Failed = 6;
        private bool Live => stage is Paused or Running && !ended && now - latest is >= 0 and < 1400;
        private bool Waiting => sequence != ack && now - sentAt < 1400;
        private bool CanEdit => Live && !Waiting && !busy;
        private bool CanManage => CanEdit && lobby && pending == 0 && batch == 0;
        internal bool ReadyForQuiet(Room room) => seenSession == room.Session &&
            stage == Running && !ended && !busy && batch == 0 && pending == 0 &&
            active > 0 && room.Occupied == active + 1 && room.Tick - latest is >= 0 and < 1400;
        private enum Command { AddRun = 1, Pause, Resume, Remove, Clear, Seats, Pace, Stop, Model,
                               LobbyVoice, MeetingVoice, Remember }
        internal ControlDesk(Guid run)
        {
            file = MemoryMappedFile.CreateNew(@"Local\EhrAiControls3-" + Environment.ProcessId + "-" +
                run.ToString("N"), ControlsSize);
            try { lane = file.CreateViewAccessor(); }
            catch { file.Dispose(); throw; }
        }

        public void Dispose()
        {
            lane.Dispose();
            file.Dispose();
            ReleaseMenus();
        }

        private void Read(Room room)
        {
            long stamp = lane.ReadInt64(64);
            if (stamp <= 0 || (stamp & 1) != 0 || stamp == lastStamp) return;
            Thread.MemoryBarrier();
            long tick = lane.ReadInt64(72), accepted = lane.ReadInt64(80), sessionId = lane.ReadInt64(88);
            Span<int> values = stackalloc int[22];
            for (int i = 0; i < values.Length; ++i) values[i] = lane.ReadInt32(96 + 4 * i);
            // Two short, inert inventory labels. No markup, file paths or
            // game text. Only numeric selections can be sent back.
            Span<char> display = stackalloc char[48];
            for (int i = 0; i < display.Length; ++i)
            {
                char c = (char)lane.ReadByte(184 + i);
                if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9'
                      or ' ' or ':' or '-' or '_' or '.' or '/' or '\0')) return;
                display[i] = c;
            }
            Span<int> recap = stackalloc int[RecapCount];
            for (int i = 0; i < recap.Length; i++)
            {
                recap[i] = lane.ReadInt32(232 + 4 * i);
                if (recap[i] is < 0 or >= 1000000) return;
            }
            if (recap[1] > 14 || recap[6] > Math.Min(recap[1], recap[3]) ||
                recap[7] > recap[4] || recap[9] > recap[8]) return;
            Thread.MemoryBarrier();
            // Final records are immutable in this per-launch mapping. A host
            // may return from results long after the last worker has exited.
            // Never re-enable a live control with a stale record.
            if (stamp != lane.ReadInt64(64) || values[0] != 3 || tick <= 0 || tick < latest || tick > now ||
                (now - tick > 1400 && values[1] < Stopped) || values[16] is < -4 or > 100 ||
                values[1] is < 0 or > Failed || values[3] is < 0 or > 14 || values[4] is < 0 or > 14 ||
                values[5] is < 0 or > 15 || values[6] is < 0 or > 15 || values[7] is < 0 or > 14 ||
                values[8] is < 0 or > 14 || values[10] < 0 || values[10] >= BrainName.Length || values[11] is < 0 or > 2 ||
                values[12] is < 0 or > 7200 || values[15] is < 0 or > 16383 ||
                values[17] is < 1 or > 31 || (values[17] & 1) != 1 || values[18] is < 0 or > 16 ||
                values[19] is < 0 or > 63 || values[20] < -1 || values[20] >= values[18] ||
                values[21] < -1 || values[21] >= values[18]) return;
            recap.CopyTo(debrief);
            lastStamp = stamp;
            latest = tick;
            ack = accepted;
            seenSession = sessionId;
            stage = values[1];
            lobby = values[2] == 1 && room.Phase == RoomPhase.Lobby && room.Session == sessionId;
            active = values[3];
            pending = values[4];
            capacity = values[5];
            occupied = values[6];
            free = values[7];
            batch = values[8];
#if EHR_DROPIN
            if (lobby) this.display.Read(capacity, occupied, active, pending, batch, joinGoal);
#endif
            busy = values[9] == 1;
            model = values[10];
            pace = values[11];
            seconds = values[12];
            rejected = values[13] == 1;
            problem = values[14] == 1;
            mask = values[15];
            returnSeconds = values[16];
            brains = values[17];
            voices = values[18];
            voiceFlags = values[19];
            lobbyIndex = values[20];
            meetingIndex = values[21];
            UpdateName(ref lobbyModel, display[..24]);
            UpdateName(ref meetingModel, display[24..]);
            if (stage >= Stopped) ended = true;
        }

        private long lastStamp;
        private static void UpdateName(ref string name, ReadOnlySpan<char> text)
        {
            int stop = text.IndexOf('\0');
            if (stop >= 0) text = text[..stop];
            if (!text.SequenceEqual(name.AsSpan())) name = new string(text);
        }

        private void Send(Command command, int amount = 0)
        {
            if (!Live || Waiting && command is not (Command.Pause or Command.Stop)) return;
            sequence += 2;
            sentAt = now;
            lane.Write(0, sequence - 1);
            Thread.MemoryBarrier();
            lane.Write(8, now);
            lane.Write(16, seenSession);
            lane.Write(24, 3L);
            lane.Write(32, (int)command);
            lane.Write(36, amount);
            Thread.MemoryBarrier();
            lane.Write(0, sequence);
            events?.LogInfo("AI crew control " + command + " " + amount);
        }
    }
}
