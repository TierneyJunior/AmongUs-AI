using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Security.Cryptography;
using System.Runtime.Versioning;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private static Guid localRun;
    private static int requested;
    private static volatile string localHint = "Open Edit and click the AI helmet to start.";

    // Only the host can open Edit, and Current() requires a fresh private Local room.
    private static void BeginLocal(bool profiles)
    {
        if (Interlocked.Exchange(ref requested, 1) != 0) return;
        localHint = "Starting local AI...";
        var run = localRun;
        new Thread(() => Attach(run, profiles)) { IsBackground = true, Name = "EHR AI startup" }.Start();
    }

    private static void Attach(Guid run, bool profiles)
    {
        try
        {
            var root = Path.Combine(BepInEx.Paths.GameRootPath, "EHR-AI");
            var entry = Path.Combine(root, "attach.py");
            using var embedded = typeof(PrivateHostPlugin).Assembly.GetManifestResourceStream("Attach.py");
            using var disk = File.OpenRead(entry);
            using var sha = SHA256.Create();
            if (Convert.ToHexString(sha.ComputeHash(embedded)) != Convert.ToHexString(sha.ComputeHash(disk)))
                throw new InvalidDataException("Controller version differs");
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var python = Path.Combine(local, "Programs", "Python", "Python313", "python.exe");
            if (!File.Exists(python)) python = Path.Combine(programs, "Python313", "python.exe");
            if (!File.Exists(python) || !File.Exists(Path.Combine(programs, "dotnet", "dotnet.exe")))
            {
                localHint = "Run EHR-AI / Setup.cmd, then restart the game.";
                return;
            }
            var start = new ProcessStartInfo(python) {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root
            };
            start.Environment["PATH"] = Path.Combine(programs, "dotnet") + ";" + Environment.SystemDirectory;
            foreach (var arg in new[] { "-I", "-S", "-B", "-X", "utf8", entry, Environment.ProcessId.ToString(),
                                        run.ToString("D"), profiles ? "profiles" : "normal" })
                start.ArgumentList.Add(arg);
            using var child = Process.Start(start);
            localHint = profiles ? "Finish Crew setup to continue." : "Checking the local game and AI files...";
            child.WaitForExit();
            localHint = child.ExitCode switch {
                0 => "Restart Among Us for a new AI session.",
                10 => "Check the AI ZIP and game version.",
                11 => "Run EHR-AI / Setup.cmd and restart.",
                12 => "Another AI session is active.",
                13 => "Free memory or disk space, then restart.",
                _ => "Check the AI session log, then restart."
            };
        }
        catch (Exception ex)
        {
            localHint = "Check EHR-AI files and restart Among Us.";
            events?.LogWarning("EHR AI startup: " + ex.GetType().Name + " " + ex.Message);
        }
    }
}
