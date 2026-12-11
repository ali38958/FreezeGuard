using System.Diagnostics;
using FreezeGuard.Core.Configuration;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Core.Storage;
using FreezeGuard.Engine.Mitigation;
using FreezeGuard.Engine.Monitoring;
using FreezeGuard.Engine.Native;
using Windows.Win32;
using Windows.Win32.Foundation;
using Xunit;

namespace FreezeGuard.Tests;

public sealed class EarlyWarningAndWatchdogTests : IDisposable
{
    private readonly string _tempDir;
    private readonly List<Process> _spawned = [];

    public EarlyWarningAndWatchdogTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "FreezeGuardWatchdogTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void EarlyWarningEvaluator_TriggersAfter3sSustainedBreach_AndRecoversAfter15sCalm()
    {
        var evaluator = new EarlyWarningEvaluator();
        var config = new GuardConfig(); // 85% CPU, 15% RAM, 50ms overshoot, 3s sustain, 15s calm
        var t0 = DateTimeOffset.UtcNow;

        // t=0s: High CPU 90%, not yet 3s -> Not alerted
        var a0 = evaluator.Evaluate(MakeSnap(t0, cpu: 90.0, availRamPct: 40.0, overshoot: 5.0), config);
        Assert.False(a0.IsAlerted);

        // t=2.5s: Still < 3.0s -> Not alerted
        var a1 = evaluator.Evaluate(MakeSnap(t0.AddSeconds(2.5), cpu: 92.0, availRamPct: 40.0, overshoot: 5.0), config);
        Assert.False(a1.IsAlerted);

        // t=3.1s: >= 3.0s -> ALERTED!
        var a2 = evaluator.Evaluate(MakeSnap(t0.AddSeconds(3.1), cpu: 91.0, availRamPct: 40.0, overshoot: 5.0), config);
        Assert.True(a2.IsAlerted);
        Assert.True(a2.ActiveTriggers.HasFlag(AlertTriggerFlags.HighCpu));

        // t=10.0s (6.9s calm): Alert remains active until full 15s calm elapses
        var a3 = evaluator.Evaluate(MakeSnap(t0.AddSeconds(10.0), cpu: 20.0, availRamPct: 50.0, overshoot: 2.0), config);
        Assert.True(a3.IsAlerted);

        // t=25.5s (15.5s continuous calm): Alert clears!
        var a4 = evaluator.Evaluate(MakeSnap(t0.AddSeconds(25.5), cpu: 18.0, availRamPct: 52.0, overshoot: 2.0), config);
        Assert.False(a4.IsAlerted);
        Assert.True(a4.CalmSeconds >= 15.0);
    }

    [Fact]
    public async Task ForceKillEngine_WhileThrottlingAndSuspended_WatchdogImmediatelyRestoresAndResumesAll()
    {
        // Acceptance Tests #1 and #4:
        // - "Force-kill the engine while it is throttling: all values are restored."
        // - "Suspended processes resume after 30 s, or when the engine is killed."
        var paths = new RuntimePaths(_tempDir);
        using var simulatedEngine = SpawnSleeper();
        using var victimHog = SpawnSleeper();

        var hVictim = new HANDLE(victimHog.Handle);
        Assert.True(Win32Helpers.TryGetProcessStartTimeTicks(hVictim, out long victimStartTicks));

        var safety = new ProcessSafetyPolicy(enginePid: simulatedEngine.Id);
        var journal = new WriteAheadJournal(paths.JournalPath, ownerPid: simulatedEngine.Id);
        var mutator = new Win32ProcessMutator();
        var restorer = new JournalRestorer(journal, mutator);
        var rescue = new RescueCoordinator(safety, journal, mutator, restorer);

        // 1. Capture baseline & throttle victimHog to BelowNormal + EcoQoS + Affinity
        Assert.True(mutator.TryCaptureBaseline(victimHog.Id, victimStartTicks, out var baseline, out _));
        var identity = new ProcessIdentity(victimHog.Id, victimStartTicks, "CpuBombSim.exe", @"D:\Tools\CpuBombSim.exe");
        journal.WriteAheadPrepare(identity, baseline, e =>
        {
            e.CurrentThrottleStage = MitigationStage.Stage3_LeaveOneCoreFree;
            e.LastReason = "Acceptance test throttling";
        });
        Assert.True(mutator.TryApplyStage1(victimHog.Id, victimStartTicks, out _, out _, out _));
        Assert.True(mutator.TryApplyStage3LeaveOneCoreFree(victimHog.Id, victimStartTicks, out _, out _, out _));
        Assert.Equal(Win32ProcessMutator.BELOW_NORMAL_PRIORITY, PInvoke.GetPriorityClass(hVictim));

        // 2. Also Rescue-suspend victimHog!
        var hogSample = new ProcessSample(
            identity, 80.0, 100 * 1024 * 1024, 90 * 1024 * 1024, 0, 0, 0, 1,
            IsForeground: false, IsProtected: false, ProtectionReason: null,
            Profile: AppProfileMode.Normal, RoleState: ProcessRoleState.ThrottledStage3);
        var suspendRecs = rescue.SuspendSelectedHogs([hogSample], "Hung UI test", durationSeconds: 30);
        Assert.Single(suspendRecs);
        Assert.True(suspendRecs[0].Succeeded);

        // 3. Start Watchdog watching simulatedEngine.Id in background task
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var watchdogTask = Task.Run(() => WatchdogRunner.RunWatchdogBlocking(simulatedEngine.Id, paths, cts.Token));

        await Task.Delay(150);

        // 4. FORCE-KILL the simulated Engine while victimHog is throttled & suspended!
        simulatedEngine.Kill();
        int exitCode = await watchdogTask;

        Assert.Equal(0, exitCode);

        // 5. Verify Watchdog automatically resumed victimHog, restored Normal priority & full Affinity, and cleared journal!
        Assert.False(victimHog.HasExited, "Victim hog must still be running (never killed)");
        Assert.Equal(baseline.OriginalPriorityClass, PInvoke.GetPriorityClass(hVictim));
        Assert.Equal(baseline.OriginalAffinityMask, ReadProcessAffinity(hVictim));
        Assert.Empty(journal.GetEntries());
    }

    private static unsafe ulong ReadProcessAffinity(HANDLE hProcess)
    {
        nuint procAff = 0, sysAff = 0;
        Assert.True(PInvoke.GetProcessAffinityMask(hProcess, &procAff, &sysAff));
        return procAff;
    }

    private Process SpawnSleeper()
    {
        var p = Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 30\"",
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        _spawned.Add(p);
        return p;
    }

    private static SystemSnapshot MakeSnap(DateTimeOffset ts, double cpu, double availRamPct, double overshoot)
        => new(
            TimestampUtc: ts,
            TotalCpuPercent: cpu,
            TotalPhysicalRamBytes: 16UL * 1024 * 1024 * 1024,
            AvailablePhysicalRamBytes: (ulong)(16UL * 1024 * 1024 * 1024 * (availRamPct / 100.0)),
            AvailableRamPercent: availRamPct,
            SchedulerOvershootMs: overshoot,
            ForegroundPid: 1234,
            ForegroundAppName: "App.exe",
            ForegroundCpuPercent: 5.0,
            EngineState: GuardEngineState.Calm,
            CurrentPollIntervalMs: 2000,
            Processes: []);

    public void Dispose()
    {
        foreach (var p in _spawned)
        {
            try { if (!p.HasExited) p.Kill(); } catch { }
            p.Dispose();
        }
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
