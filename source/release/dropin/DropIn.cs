using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Diagnostics;
using System.Threading;
using System.Security.Cryptography;
using System.Runtime.Versioning;
using System.Collections.Generic;
using System.Text;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private static Guid localRun;
    private const int Idle = 0, Starting = 1, Connected = 2, Finished = 3, Attention = 4, Uncertain = 5;
    private static int launch;
    private static volatile string localStep = "Choose a crew";
    private static volatile string localHint = "Only you can add guests. Tell your friends first.";
    private static long startedAt;

    private sealed partial class ControlDesk
    {
        // Only after a confirmed exit. Rotate both channels on the game thread,
        // retaining the native tabs and invalidating all previous seat requests.
        private void NewChannels()
        {
            var run = Guid.NewGuid();
            var next = new SessionMap(run, Environment.ProcessId, true);
            MemoryMappedFile newFile = null;
            MemoryMappedViewAccessor newLane = null;
            try
            {
                newFile = MemoryMappedFile.CreateNew(@"Local\EhrAiControls3-" + Environment.ProcessId +
                                                     "-" + run.ToString("N"), ControlsSize);
                newLane = newFile.CreateViewAccessor();
                for (int i = 0; i < slots.Length; i++) slots[i].Reset();
            }
            catch { newLane?.Dispose(); newFile?.Dispose(); next.Dispose(); throw; }
            var previous = map;
            var oldFile = file;
            var oldLane = lane;
            localRun = run;
            map = next;
            file = newFile;
            lane = newLane;
            sequence = sentAt = latest = ack = seenSession = lastStamp = messageUntil = 0;
            stage = active = pending = mask = batch = oldBatch = model = joinGoal = 0;
            brains = voices = voiceFlags = free = occupied = capacity = seconds = 0;
            display = default;
            lobby = busy = problem = rejected = ended = false;
            returnSeconds = -1;
            Array.Clear(debrief, 0, debrief.Length);
            DisarmQuietVote();
            quietSession = 0;
            previous.Dispose();
            oldLane.Dispose();
            oldFile.Dispose();
        }

        private void BeginLocal(string mode)
        {
            if (!Current() || phase != RoomPhase.Lobby || lastLocal.Session <= 0 || MapClients.Blocker.Length > 0) return;
            int state = Volatile.Read(ref launch);
            if (state is not (Idle or Finished or Attention) ||
                Interlocked.CompareExchange(ref launch, Starting, state) != state) return;
            try
            {
                if (state != Idle) NewChannels();
                page = Page.Guests;
                localStep = "Checking files";
                localHint = "Checking the files in this game folder.";
                var run = localRun;
                long room = lastLocal.Session;
                startedAt = Environment.TickCount64;
                var styles = string.Concat(crewStyles);
                var flags = ((keepHistory ? 1 : 0) | (keepReplay ? 2 : 0)).ToString();
                string root = Path.Combine(BepInEx.Paths.GameRootPath, "EHR-AI");
                events?.LogInfo("Starting local crew " + mode);
                new Thread(() => Attach(root, run, room, mode, styles, flags))
                    { IsBackground = true, Name = "EHR AI startup" }.Start();
            }
            catch
            {
                localStep = "Session unavailable";
                localHint = "Try again in a fresh Local lobby.";
                Volatile.Write(ref launch, Attention);
            }
        }
    }

    // The controller, interpreter, native libraries and weights are all bound to
    // this plugin. Do the full read in a worker, never in a Unity callback.
    private static string Verify(string root)
    {
        using var embedded = typeof(PrivateHostPlugin).Assembly.GetManifestResourceStream("Payload.sha256");
        using var stream = new MemoryStream();
        embedded.CopyTo(stream);
        var bytes = stream.ToArray();
        using var sha = SHA256.Create();
        string pin = Convert.ToHexString(sha.ComputeHash(bytes));
        static void CheckPath(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Linked content");
        }
        CheckPath(root);
        var pins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in Encoding.ASCII.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length < 67 || line[64] != ' ' || line[65] != ' ') throw new InvalidDataException();
            string relative = line[66..];
            pins.Add(relative, line[..64]);
            for (int i = 0; i < relative.Length; i++) if (relative[i] == '/') directories.Add(relative[..i]);
        }
        pins.Add("Payload.sha256", pin);
        pins.Add("install.json", "");
        int total = pins.Count;
        if (total is < 202 or > 502) throw new InvalidDataException();
        var todo = new Stack<string>();
        todo.Push(root);
        while (todo.Count != 0)
        {
            foreach (var file in Directory.EnumerateFileSystemEntries(todo.Pop()))
            {
                CheckPath(file);
                string key = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (Directory.Exists(file))
                {
                    if (!directories.Remove(key)) throw new InvalidDataException();
                    todo.Push(file);
                    continue;
                }
                if (!pins.Remove(key, out var digest)) throw new InvalidDataException();
                using var content = File.OpenRead(file);
                bool model = key.Equals("Engine/Qwen3-4B-Instruct-2507-Q3_K_S.gguf", StringComparison.OrdinalIgnoreCase);
                if ((model ? content.Length != 1_886_997_600 : content.Length > 700_000_000) ||
                    digest.Length == 0 && content.Length > 1024)
                    throw new InvalidDataException();
                if (content.Length > 100_000_000) localStep = "Checking Qwen";
                else localStep = $"Checking files   {total - pins.Count} / {total}";
                if (digest.Length > 0 && !String.Equals(digest, Convert.ToHexString(sha.ComputeHash(content)),
                                                       StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
                if (Environment.TickCount64 - startedAt > 90000) throw new TimeoutException();
            }
        }
        if (pins.Count > 0) throw new FileNotFoundException();
        return pin.ToLowerInvariant();
    }

    private static void Attach(string root, Guid run, long room, string mode, string styles, string flags)
    {
        int finalState = Attention;
        try
        {
            var pin = Verify(root);
            var entry = Path.Combine(root, "attach.py");
            var engine = Path.Combine(root, "Engine");
            var net = Path.Combine(engine, "Net");
            var python = Path.Combine(engine, "Python");
            var start = new ProcessStartInfo(Path.Combine(python, "python.exe")) {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root
            };
            start.Environment.Clear();
            foreach (var key in new[] { "SystemRoot","WINDIR","SystemDrive","TEMP","TMP","USERPROFILE",
                                        "LOCALAPPDATA","APPDATA","ProgramData","HOMEDRIVE","HOMEPATH" })
            {
                string value = Environment.GetEnvironmentVariable(key);
                if (!String.IsNullOrEmpty(value)) start.Environment[key] = value;
            }
            start.Environment["PATH"] = net + ";" + Environment.SystemDirectory + ";" + python;
            start.Environment["DOTNET_ROOT"] = net;
            start.Environment["DOTNET_MULTILEVEL_LOOKUP"] = "0";
            start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            foreach (var arg in new[] { "-I", "-S", "-B", "-X", "utf8", entry, Environment.ProcessId.ToString(),
                                        run.ToString("D"), mode, styles, flags, pin, room.ToString() })
                start.ArgumentList.Add(arg);
            localStep = mode == "builtin" ? "Waking up Qwen" :
                        mode == "ollama" ? "Looking for local models" : "Joining your lobby";
            localHint = "Stay in the lobby. You choose when guests join.";
            using var child = Process.Start(start);
            if (child == null) throw new IOException();
            finalState = Uncertain;
            Volatile.Write(ref launch, Connected);
            // The controller has its own startup, game-exit and 2 hour limits.
            // Never start a duplicate or terminate a game we do not own.
            if (!child.WaitForExit(7400 * 1000)) throw new TimeoutException();
            var code = child.ExitCode;
            localStep = code switch {
                0 => "Session complete", 10 => "Files differ", 11 => "Engine unavailable",
                12 => "Crew already active", 13 => "Low resources", 14 => "Qwen unavailable",
                15 => "No Ollama model", 16 => "Lobby changed", 17 => "Different game version",
                _ => "Session interrupted"
            };
            localHint = code switch {
                0 => "You can start a new crew here.",
                10 or 11 => "Restore both folders from the same Windows ZIP.",
                12 => "End the other AI session, then try again.",
                13 => "Free 1.5 GB of memory and 768 MB of disk space.",
                14 => "Free 3.5 GB of memory or try Silent bots.",
                15 => "Choose Built-in AI. Everything it needs is included.",
                16 => "Host a Local Classic room and try again.",
                17 => "Use PC 7784 with EHR 8.1.2.",
                _ => "Quit this game before trying another session."
            };
            finalState = code == 0 ? Finished : code is >= 10 and <= 17 ? Attention : Uncertain;
            events?.LogInfo("AI crew process exit " + code);
        }
        catch (Exception ex)
        {
            localStep = finalState == Uncertain ? "Session interrupted" :
                ex is TimeoutException ? "File check timed out" : "Check installation";
            localHint = finalState == Uncertain ? "Quit this game before trying another session." :
                ex is TimeoutException ? "Try again when the disk is less busy." :
                "Extract both folders together from the same Windows ZIP.";
            events?.LogWarning("AI crew startup " + ex.GetType().Name);
        }
        finally { Volatile.Write(ref launch, finalState); }
    }
}
