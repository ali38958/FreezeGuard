using System.Diagnostics;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Core.Storage;
using FreezeGuard.Engine.Native;
using Windows.Win32;
using Windows.Win32.System.Threading;

namespace FreezeGuard.Engine.Mitigation;

/// <summary>
/// Member 2: Crash-recovery Watchdog (--watchdog &lt;enginePid&gt;).
/// Waits on the Engine kernel process handle with zero polling overhead;
/// if the Engine is force-killed or crashes, immediately restores all journaled processes (including resuming any suspended hogs).
/// </summary>
public static class WatchdogRunner
{
    public static int RunWatchdogBlocking(int enginePid, RuntimePaths paths, CancellationToken cancellationToken = default)
    {
        var journal = new WriteAheadJournal(paths.JournalPath, ownerPid: enginePid);
        var mutator = new Win32ProcessMutator();
        var history = new IncidentHistoryStore(paths.HistoryPath);
        var restorer = new JournalRestorer(journal, mutator, history);

        if (enginePid <= 4)
        {
            restorer.RestoreAll("Watchdog invoked with invalid engine PID — restoring journal", ActionKind.WatchdogRecovery);
            return 1;
        }

        var hEngine = PInvoke.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, false, (uint)enginePid);
        if (hEngine.IsNull)
        {
            // Engine already died before Watchdog opened its handle!
            restorer.RestoreAll(
                $"Watchdog recovery: engine PID {enginePid} already exited before attach",
                ActionKind.WatchdogRecovery);
            return 0;
        }

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var waitResult = PInvoke.WaitForSingleObject(hEngine, 500);
                if ((uint)waitResult != Win32Helpers.WAIT_TIMEOUT_CODE)
                {
                    // Engine process exited or was force-killed (taskkill /F)!
                    // Note: On clean exit, Engine already cleared journal.json so RestoreAll is a fast empty no-op.
                    // On crash/force-kill, journal.json still has active entries and RestoreAll immediately reverts them all!
                    restorer.RestoreAll(
                        $"Watchdog crash recovery: engine PID {enginePid} terminated unexpectedly",
                        ActionKind.WatchdogRecovery);
                    return 0;
                }

                // Safety net: Even while Engine is alive, enforce the 30s Rescue deadline in case the Engine thread stalled!
                restorer.ResumeExpiredSuspensions(DateTimeOffset.UtcNow);
            }

            return 0;
        }
        finally
        {
            PInvoke.CloseHandle(hEngine);
        }
    }

    public static Process? SpawnDetachedWatchdog(int enginePid, string executablePath, string baseDir)
    {
        if (!File.Exists(executablePath))
            return null;

        var psi = new ProcessStartInfo
        {
            FileName = executablePath,
            Arguments = $"--watchdog {enginePid} --dir \"{baseDir.TrimEnd('\\')}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = baseDir
        };

        return Process.Start(psi);
    }
}
