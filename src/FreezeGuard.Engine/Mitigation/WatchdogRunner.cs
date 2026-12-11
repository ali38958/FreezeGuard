using System.Diagnostics;
using FreezeGuard.Core.Configuration;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Core.Storage;
using FreezeGuard.Engine.Native;
using Windows.Win32;
using Windows.Win32.System.Threading;

namespace FreezeGuard.Engine.Mitigation;

/// <summary>
/// Member 2: Crash-recovery &amp; mutual-supervision Watchdog (--watchdog &lt;enginePid&gt;).
/// 1) Waits on the Engine kernel process handle; if Engine crashes or is force-killed, immediately restores all journal entries.
/// 2) Checks Engine heartbeat channel so even a frozen/stalled Engine loop cannot trap throttled/suspended apps.
/// 3) Enforces 30s max Rescue suspension deadlines as a backup to Engine.
/// 4) If Engine died unexpectedly (not clean shutdown) and AutoRestartAfterCrash is enabled, relaunches FreezeGuard --tray
///    with a crash-loop guard (max 3 restarts in 5 minutes).
/// </summary>
public static class WatchdogRunner
{
    private static readonly TimeSpan HeartbeatStallThreshold = TimeSpan.FromSeconds(25);
    private const int MaxRestartsInWindow = 3;
    private static readonly TimeSpan RestartWindow = TimeSpan.FromMinutes(5);

    public static int RunWatchdogBlocking(
        int enginePid,
        RuntimePaths paths,
        CancellationToken cancellationToken = default,
        string? relaunchExecutablePath = null,
        bool allowRelaunch = false)
    {
        var journal = new WriteAheadJournal(paths.JournalPath, ownerPid: enginePid);
        var mutator = new Win32ProcessMutator();
        var history = new IncidentHistoryStore(paths.HistoryPath);
        var restorer = new JournalRestorer(journal, mutator, history);
        using var heartbeat = new EngineHeartbeatChannel(paths.BaseDirectory);

        if (enginePid <= 4)
        {
            restorer.RestoreAll("Watchdog invoked with invalid engine PID — restoring journal", ActionKind.WatchdogRecovery);
            return 1;
        }

        var hEngine = PInvoke.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, false, (uint)enginePid);
        if (hEngine.IsNull)
        {
            restorer.RestoreAll(
                $"Watchdog recovery: engine PID {enginePid} already exited before attach",
                ActionKind.WatchdogRecovery);
            TryRelaunchIfUnexpected(paths, relaunchExecutablePath, allowRelaunch, history, enginePid);
            return 0;
        }

        bool restoredStall = false;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var waitResult = PInvoke.WaitForSingleObject(hEngine, 500);
                if ((uint)waitResult != Win32Helpers.WAIT_TIMEOUT_CODE)
                {
                    restorer.RestoreAll(
                        $"Watchdog crash recovery: engine PID {enginePid} terminated unexpectedly",
                        ActionKind.WatchdogRecovery);

                    TryRelaunchIfUnexpected(paths, relaunchExecutablePath, allowRelaunch, history, enginePid);
                    return 0;
                }

                var now = DateTimeOffset.UtcNow;

                // Safety net: enforce 30s Rescue deadline even if Engine loop stalled
                restorer.ResumeExpiredSuspensions(now);

                // Heartbeat stall detection: if Engine loop hasn't pulsed for > 25s while active entries exist, restore immediately
                if (heartbeat.TryReadLastBeat(out int beatPid, out var lastBeatUtc) &&
                    beatPid == enginePid &&
                    (now - lastBeatUtc) > HeartbeatStallThreshold)
                {
                    if (!restoredStall && journal.GetEntries().Count > 0)
                    {
                        restoredStall = true;
                        restorer.RestoreAll(
                            $"Watchdog stall recovery: engine PID {enginePid} heartbeat silent for {(now - lastBeatUtc).TotalSeconds:F0}s",
                            ActionKind.WatchdogRecovery);
                    }
                }
                else
                {
                    restoredStall = false;
                }
            }

            return 0;
        }
        finally
        {
            PInvoke.CloseHandle(hEngine);
        }
    }

    public static Process? SpawnDetachedWatchdog(
        int enginePid,
        string executablePath,
        string baseDir,
        bool allowRelaunch = true)
    {
        if (!File.Exists(executablePath))
            return null;

        string dirArg = baseDir.TrimEnd('\\');
        string exeArg = Path.GetFullPath(executablePath);
        string relaunchFlag = allowRelaunch ? $"--relaunch-exe \"{exeArg}\"" : "--no-relaunch";

        var psi = new ProcessStartInfo
        {
            FileName = exeArg,
            Arguments = $"--watchdog {enginePid} --dir \"{dirArg}\" {relaunchFlag}",
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = baseDir
        };

        return Process.Start(psi);
    }

    private static void TryRelaunchIfUnexpected(
        RuntimePaths paths,
        string? relaunchExecutablePath,
        bool allowRelaunch,
        IncidentHistoryStore history,
        int oldEnginePid)
    {
        if (!allowRelaunch || string.IsNullOrWhiteSpace(relaunchExecutablePath) || !File.Exists(relaunchExecutablePath))
            return;

        // Clean shutdown marker means the user clicked "Exit & Restore All" or Windows is logging off.
        if (File.Exists(paths.CleanShutdownPath))
        {
            try { File.Delete(paths.CleanShutdownPath); } catch { }
            return;
        }

        try
        {
            var cfgStore = new ConfigStore(paths.ConfigPath, watchForExternalEdits: false);
            if (!cfgStore.Current.AutoRestartAfterCrash)
                return;

            // Crash-loop guard: track recent auto-restarts in a lightweight timestamp file
            string stampPath = Path.Combine(paths.BaseDirectory, "watchdog_restarts.txt");
            var now = DateTimeOffset.UtcNow;
            var recent = new List<DateTimeOffset>();
            if (File.Exists(stampPath))
            {
                foreach (var line in File.ReadAllLines(stampPath))
                {
                    if (DateTimeOffset.TryParse(line, out var dt) && (now - dt) < RestartWindow)
                        recent.Add(dt);
                }
            }

            if (recent.Count >= MaxRestartsInWindow)
            {
                history.Append(new ActionRecord(
                    Id: Guid.NewGuid(),
                    TimestampUtc: now,
                    Kind: ActionKind.WatchdogRecovery,
                    IsDryRun: false,
                    Pid: oldEnginePid,
                    ProcessStartTimeUtcTicks: 0,
                    ProcessName: "FreezeGuard.exe",
                    Summary: "Watchdog skipped auto-restart (crash-loop guard: >= 3 restarts in 5 min)",
                    Reason: "Protection against rapid crash loops",
                    BeforeState: "Exited",
                    AfterState: "Stopped",
                    Succeeded: false));
                return;
            }

            recent.Add(now);
            File.WriteAllLines(stampPath, recent.Select(d => d.ToString("O")));

            var psi = new ProcessStartInfo
            {
                FileName = relaunchExecutablePath,
                Arguments = $"--tray --dir \"{paths.BaseDirectory.TrimEnd('\\')}\"",
                UseShellExecute = false,
                WorkingDirectory = paths.BaseDirectory
            };
            var relaunched = Process.Start(psi);

            history.Append(new ActionRecord(
                Id: Guid.NewGuid(),
                TimestampUtc: now,
                Kind: ActionKind.WatchdogRecovery,
                IsDryRun: false,
                Pid: relaunched?.Id ?? 0,
                ProcessStartTimeUtcTicks: 0,
                ProcessName: "FreezeGuard.exe",
                Summary: $"Watchdog auto-restarted FreezeGuard --tray (new PID {relaunched?.Id}) after engine PID {oldEnginePid} exited unexpectedly",
                Reason: "Mutual supervision / high availability",
                BeforeState: $"Dead (PID {oldEnginePid})",
                AfterState: $"Running in Tray (PID {relaunched?.Id})",
                Succeeded: relaunched is not null));
        }
        catch
        {
        }
    }
}
