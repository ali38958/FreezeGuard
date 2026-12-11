using System.Diagnostics;
using FreezeGuard.Core.Configuration;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Core.Services;
using FreezeGuard.Core.Storage;
using FreezeGuard.Engine.Mitigation;
using FreezeGuard.Engine.Monitoring;
using FreezeGuard.Engine.Native;
using Windows.Win32;
using Windows.Win32.Foundation;
using Xunit;

namespace FreezeGuard.Tests;

public sealed class TrustAndAvailabilityTests : IDisposable
{
    private readonly string _tempDir;

    public TrustAndAvailabilityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "FreezeGuardTrustTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void LearningModeEvaluator_TracksRemainingTime_SimulatedCount_AndCompletion()
    {
        var t0 = DateTimeOffset.UtcNow.AddHours(-10);
        var cfg = new GuardConfig
        {
            LearningModeEnabled = true,
            LearningModeHours = 48,
            LearningStartedUtc = t0
        };

        var hist = new List<ActionRecord>
        {
            MakeAction(ActionKind.ThrottleStage1, isDryRun: true, "CpuBomb.exe", ts: t0.AddHours(2)),
            MakeAction(ActionKind.ThrottleStage2, isDryRun: true, "CpuBomb.exe", ts: t0.AddHours(3)),
            MakeAction(ActionKind.ThrottleStage1, isDryRun: false, "Other.exe", ts: t0.AddHours(4))
        };

        var during = LearningModeEvaluator.Evaluate(cfg, hist, t0.AddHours(10));
        Assert.Equal(LearningState.Learning, during.State);
        Assert.Equal(2, during.SimulatedActions);
        Assert.True(during.Remaining.TotalHours > 37);

        var done = LearningModeEvaluator.Evaluate(cfg, hist, t0.AddHours(49));
        Assert.Equal(LearningState.ReadyForDecision, done.State);
        Assert.Equal(TimeSpan.Zero, done.Remaining);
        Assert.Equal(2, done.SimulatedActions);
    }

    [Fact]
    public void ImpactTracker_ComputesTimeToRelief_AndPostReliefOvershoot()
    {
        var tracker = new ImpactTracker(Path.Combine(_tempDir, "episodes.jsonl"));
        var t0 = DateTimeOffset.UtcNow;

        var alertOn = new PressureAlert(true, AlertTriggerFlags.HighCpu, 3.1, 0, "CPU > 85%", false, null);
        var alertOff = new PressureAlert(false, AlertTriggerFlags.None, 0, 15.2, "Calm", false, null);

        var actLive = MakeAction(ActionKind.ThrottleStage1, isDryRun: false, "Encoder.exe", ts: t0.AddSeconds(0.5));

        tracker.RecordTick(MakeSnap(t0, cpu: 92, overshoot: 75), alertOn, []);
        tracker.RecordTick(MakeSnap(t0.AddSeconds(0.5), cpu: 88, overshoot: 65), alertOn, [actLive]);
        tracker.RecordTick(MakeSnap(t0.AddSeconds(2.5), cpu: 60, overshoot: 12), alertOn, []);
        tracker.RecordTick(MakeSnap(t0.AddSeconds(18.0), cpu: 20, overshoot: 3), alertOff, []);

        var episodes = tracker.GetEpisodes();
        Assert.Single(episodes);
        Assert.True(episodes[0].WasLive);
        Assert.Equal(75, episodes[0].PeakOvershootMs);
        Assert.Equal(2.5, episodes[0].TimeToReliefSeconds);

        var summary = tracker.Summarize([actLive]);
        Assert.Equal(1, summary.LiveIncidents);
        Assert.Equal(1, summary.MitigationsApplied);
        Assert.Equal(2.5, summary.MedianTimeToReliefSeconds);
        Assert.Contains("relief in 2.5s", summary.Headline);
    }

    [Fact]
    public void ProfileSuggestionEngine_RecommendsIgnoreOnUndos_AndRestrainOnRepeatThrottles()
    {
        var cfg = new GuardConfig();
        var history = new List<ActionRecord>
        {
            MakeAction(ActionKind.UserUndo, false, "MyCompiler.exe"),
            MakeAction(ActionKind.UserUndo, false, "MyCompiler.exe"),
            MakeAction(ActionKind.ThrottleStage1, false, "BackgroundIndexer.exe"),
            MakeAction(ActionKind.ThrottleStage2, false, "BackgroundIndexer.exe"),
            MakeAction(ActionKind.ThrottleStage1, false, "BackgroundIndexer.exe")
        };

        var suggestions = ProfileSuggestionEngine.Analyze(history, cfg);
        Assert.Contains(suggestions, s => s.AppName == "mycompiler.exe" && s.Suggested == AppProfileMode.Ignore);
        Assert.Contains(suggestions, s => s.AppName == "backgroundindexer.exe" && s.Suggested == AppProfileMode.Restrain);
    }

    [Fact]
    public void HangAdvisor_ExplainsEveryCategory_AndFormatsReport()
    {
        foreach (var cat in Enum.GetValues<HangCategory>())
        {
            var diag = new HangDiagnosis(
                DateTimeOffset.UtcNow, 0x100, "SampleApp", 1234, 999, "SampleApp.exe", 56,
                cat, cat == HangCategory.PossibleDeadlock, 12.0, 90.0, 11.0, 200_000, 400,
                "Sample headline", ["Evidence line 1"], []);

            var advice = HangAdvisor.Explain(diag);
            Assert.False(string.IsNullOrWhiteSpace(advice.Headline));
            Assert.False(string.IsNullOrWhiteSpace(advice.Detail));

            var text = HangAdvisor.BuildDiagnosticReportText(diag);
            Assert.Contains(diag.CategoryLabel, text);
            Assert.Contains("SampleApp", text);
        }
    }

    [Fact]
    public void ConfigStore_RecoversFromCorruptJsonWithBackup_AndHotReloadsExternalChange()
    {
        string cfgPath = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(cfgPath, "{ invalid json !!!");

        using var store = new ConfigStore(cfgPath, watchForExternalEdits: false);
        Assert.NotNull(store.StartupProblem);
        Assert.Equal(GlobalGuardMode.Balanced, store.Current.GlobalMode);

        // Verify .bad-* backup was kept for the user
        Assert.NotEmpty(Directory.GetFiles(_tempDir, "config.json.bad-*"));

        // External edit reload
        string updated = File.ReadAllText(cfgPath).Replace("\"Balanced\"", "\"Aggressive\"");
        File.WriteAllText(cfgPath, updated);
        Assert.True(store.ReloadFromDisk());
        Assert.Equal(GlobalGuardMode.Aggressive, store.Current.GlobalMode);
    }

    [Fact]
    public void IncidentHistoryStore_RotatesOversizedLogFiles()
    {
        string histPath = Path.Combine(_tempDir, "history.jsonl");
        var store = new IncidentHistoryStore(histPath, maxInMemory: 100, maxFileBytes: 4096, maxArchives: 2);

        for (int i = 0; i < 40; i++)
        {
            store.Append(MakeAction(ActionKind.ThrottleStage1, false, $"HeavyApp_{i}.exe"));
        }

        Assert.True(File.Exists(Path.Combine(_tempDir, "history.1.jsonl")), "Expected rotated archive history.1.jsonl");
    }

    [Fact]
    public void SystemContextMonitor_YieldsDuringGamingPresentationBattery_AndRespectsMidnightQuietHours()
    {
        var cfg = new GuardConfig
        {
            GlobalMode = GlobalGuardMode.Aggressive,
            AutoContextModes = true,
            ToastsEnabled = true,
            QuietHoursEnabled = true,
            QuietHoursStartMinute = 22 * 60,
            QuietHoursEndMinute = 7 * 60
        };

        var gamingCtx = new SystemContextSnapshot(ContextMode.Gaming, true, 3, false, false, 1.0);
        var (modeG, quietG, suppressHeadroomG, _) = SystemContextMonitor.ResolveEffectiveBehavior(gamingCtx, cfg);
        Assert.Equal(GlobalGuardMode.Light, modeG);
        Assert.True(quietG);
        Assert.True(suppressHeadroomG);

        var idleWorkCtx = new SystemContextSnapshot(ContextMode.Work, false, 5, false, false, 120.0);
        var (_, _, _, pollMs) = SystemContextMonitor.ResolveEffectiveBehavior(idleWorkCtx, cfg);
        Assert.Equal(5000, pollMs);

        Assert.True(SystemContextMonitor.IsWithinQuietHours(cfg, new DateTime(2026, 12, 11, 23, 30, 0)));
        Assert.True(SystemContextMonitor.IsWithinQuietHours(cfg, new DateTime(2026, 12, 11, 6, 45, 0)));
        Assert.False(SystemContextMonitor.IsWithinQuietHours(cfg, new DateTime(2026, 12, 11, 14, 0, 0)));
    }

    [Fact]
    public void WriteAheadJournal_MigratesV1SchemaToV2Seamlessly()
    {
        string jPath = Path.Combine(_tempDir, "journal.json");
        File.WriteAllText(jPath, """
            {
              "schemaVersion": 1,
              "ownerEnginePid": 4444,
              "entries": [
                {
                  "pid": 8888,
                  "startTimeUtcTicks": 123456789,
                  "processName": "LegacyHog.exe",
                  "currentThrottleStage": "Stage1_BelowNormalAndEcoQoS"
                }
              ]
            }
            """);

        var journal = new WriteAheadJournal(jPath);
        var doc = journal.ReadDocument();
        Assert.Equal(JournalDocument.CurrentSchemaVersion, doc.SchemaVersion);
        Assert.Single(doc.Entries);
        Assert.Equal("LegacyHog.exe", doc.Entries[0].ProcessName);
    }

    [Fact]
    public async Task RescueCoordinator_ClampsMax30s_AndAutoResumesSuspendedProcessOnTimer()
    {
        using var target = Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 30\"",
            UseShellExecute = false,
            CreateNoWindow = true
        })!;

        try
        {
            var h = new HANDLE(target.Handle);
            Assert.True(Win32Helpers.TryGetProcessStartTimeTicks(h, out long startTicks));

            var safety = new ProcessSafetyPolicy(Environment.ProcessId);
            var journal = new WriteAheadJournal(Path.Combine(_tempDir, "rescue_journal.json"));
            var mutator = new Win32ProcessMutator();
            var restorer = new JournalRestorer(journal, mutator);
            var rescue = new RescueCoordinator(safety, journal, mutator, restorer);

            var sample = new ProcessSample(
                new ProcessIdentity(target.Id, startTicks, "powershell.exe", ""),
                40.0, 64L << 20, 60L << 20, 0, 0, 0, 1,
                false, false, null, AppProfileMode.Normal, ProcessRoleState.Normal);

            // Clamps >= 90s down to HardMaxSuspendSeconds (30s)
            var clamped = rescue.SuspendSelectedHogs([sample], "Clamp test", durationSeconds: 90);
            Assert.Single(clamped);
            var entry = journal.GetEntries().Single();
            Assert.True(entry.IsSuspended);
            Assert.True((entry.ResumeDeadlineUtc!.Value - entry.SuspendedAtUtc!.Value).TotalSeconds <= 30.1);

            // Resume now, then test 1-second timer auto-resume end to end
            rescue.ResumeAllSuspendedNow("Reset before 1s timer check");
            Assert.Empty(journal.GetEntries());

            var oneSec = rescue.SuspendSelectedHogs([sample], "1s timer check", durationSeconds: 1);
            Assert.Single(oneSec);
            await Task.Delay(1200);

            var resumed = restorer.ResumeExpiredSuspensions(DateTimeOffset.UtcNow);
            Assert.Single(resumed);
            Assert.Equal(ActionKind.RescueResume, resumed[0].Kind);
            Assert.False(target.HasExited);
            Assert.Empty(journal.GetEntries());
        }
        finally
        {
            try { if (!target.HasExited) target.Kill(); } catch { }
            target.Dispose();
        }
    }

    [Fact]
    public async Task Watchdog_DetectsStalledEngineHeartbeat_AndRestoresJournalWhileEngineAlive()
    {
        using var simEngine = Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 30\"",
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        using var victim = Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 30\"",
            UseShellExecute = false,
            CreateNoWindow = true
        })!;

        try
        {
            var paths = new RuntimePaths(_tempDir);
            var hVictim = new HANDLE(victim.Handle);
            Assert.True(Win32Helpers.TryGetProcessStartTimeTicks(hVictim, out long victimStartTicks));

            var journal = new WriteAheadJournal(paths.JournalPath, ownerPid: simEngine.Id);
            var mutator = new Win32ProcessMutator();
            Assert.True(mutator.TryCaptureBaseline(victim.Id, victimStartTicks, out var baseline, out _));

            journal.WriteAheadPrepare(
                new ProcessIdentity(victim.Id, victimStartTicks, "powershell.exe", ""),
                baseline,
                e => e.CurrentThrottleStage = MitigationStage.Stage1_BelowNormalAndEcoQoS);
            Assert.True(mutator.TryApplyStage1(victim.Id, victimStartTicks, out _, out _, out _));
            Assert.Equal(Win32ProcessMutator.BELOW_NORMAL_PRIORITY, PInvoke.GetPriorityClass(hVictim));

            // Simulate a frozen engine whose heartbeat stopped updating 30 seconds ago (engine stays alive holding MMF open)
            using var hb = new EngineHeartbeatChannel(_tempDir);
            hb.Beat(simEngine.Id, DateTimeOffset.UtcNow.AddSeconds(-30));

            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1200));
            await Task.Run(() => WatchdogRunner.RunWatchdogBlocking(simEngine.Id, paths, cts.Token));

            // Even though simEngine never exited, Watchdog detected the stale heartbeat and restored victim!
            Assert.False(simEngine.HasExited);
            Assert.Equal(Win32ProcessMutator.NORMAL_PRIORITY, PInvoke.GetPriorityClass(hVictim));
            Assert.Empty(journal.GetEntries());
        }
        finally
        {
            try { if (!simEngine.HasExited) simEngine.Kill(); } catch { }
            try { if (!victim.HasExited) victim.Kill(); } catch { }
            simEngine.Dispose();
            victim.Dispose();
        }
    }

    [Fact]
    public void StagedMitigation_RespectsTemporaryUndoSuppressionCooldown()
    {
        using var victim = Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 20\"",
            UseShellExecute = false,
            CreateNoWindow = true
        })!;

        try
        {
            var h = new HANDLE(victim.Handle);
            Assert.True(Win32Helpers.TryGetProcessStartTimeTicks(h, out long startTicks));

            var safety = new ProcessSafetyPolicy(Environment.ProcessId);
            var journal = new WriteAheadJournal(Path.Combine(_tempDir, "undo_journal.json"));
            var mutator = new Win32ProcessMutator();
            var restorer = new JournalRestorer(journal, mutator);
            var controller = new StagedMitigationController(safety, journal, mutator, restorer);

            var cfg = new GuardConfig { DryRun = false, EnableForegroundBoost = false, LearningModeEnabled = false };
            var alert = new PressureAlert(true, AlertTriggerFlags.HighCpu, 3.5, 0, "CPU > 85%", false, null);
            var sample = new ProcessSample(
                new ProcessIdentity(victim.Id, startTicks, "powershell.exe", ""),
                60.0, 128L << 20, 120L << 20, 0, 0, 0, 1,
                false, false, null, AppProfileMode.Normal, ProcessRoleState.Normal);
            var snap = new SystemSnapshot(
                DateTimeOffset.UtcNow, 92.0, 16UL << 30, 8UL << 30, 50.0, 10.0,
                999999, "Code.exe", 5.0, GuardEngineState.Alerted, 500, [sample]);

            // Suppress victim for 60s (as UndoAction does) -> EvaluateCycle MUST NOT throttle it
            controller.SuppressProcessTemporarily(victim.Id, startTicks, TimeSpan.FromSeconds(60));
            var acts = controller.EvaluateCycle(snap, alert, cfg);
            Assert.DoesNotContain(acts, a => a.Kind == ActionKind.ThrottleStage1);
            Assert.Equal(Win32ProcessMutator.NORMAL_PRIORITY, PInvoke.GetPriorityClass(h));
        }
        finally
        {
            try { if (!victim.HasExited) victim.Kill(); } catch { }
            victim.Dispose();
        }
    }

    private static ActionRecord MakeAction(ActionKind kind, bool isDryRun, string procName, DateTimeOffset? ts = null)
        => new(Guid.NewGuid(), ts ?? DateTimeOffset.UtcNow, kind, isDryRun, 4242, 12345, procName,
            $"{kind} on {procName}", "Reason", "Normal", "BelowNormal", true);

    private static SystemSnapshot MakeSnap(DateTimeOffset ts, double cpu, double overshoot)
        => new(ts, cpu, 16UL << 30, 8UL << 30, 50.0, overshoot, 100, "Code.exe", 5.0, GuardEngineState.Alerted, 500, []);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
