using System.Diagnostics;
using FreezeGuard.Core.Configuration;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Core.Storage;
using FreezeGuard.Engine.Diagnostics;
using FreezeGuard.Engine.Mitigation;
using FreezeGuard.Engine.Monitoring;

namespace FreezeGuard.Engine;

public sealed record EngineTickState(
    SystemSnapshot Snapshot,
    PressureAlert Alert,
    GuardConfig Config,
    IReadOnlyList<HangDiagnosis> ActiveHangs,
    IReadOnlyList<JournalEntry> ActiveJournalEntries,
    int SuspendedCount,
    double RescueRemainingSeconds);

/// <summary>
/// Central thread-safe coordinator connecting Monitoring (Member 1), Mitigation/Watchdog/Rescue (Member 2),
/// Hang Doctor (Member 3), and Incident History/UI (Member 4).
/// </summary>
public sealed class FreezeGuardHost : IDisposable
{
    public RuntimePaths Paths { get; }
    public ConfigStore ConfigStore { get; }
    public IncidentHistoryStore History { get; }
    public ChildToolRegistry ToolRegistry { get; }
    public ProcessSafetyPolicy SafetyPolicy { get; }
    public WriteAheadJournal Journal { get; }
    public Win32ProcessMutator Mutator { get; }
    public JournalRestorer Restorer { get; }
    public RescueCoordinator Rescue { get; }
    public HangDoctorService HangDoctor { get; }

    private readonly Win32SystemSampler _sampler;
    private readonly SchedulerLatencyProbe _probe;
    private readonly EarlyWarningEvaluator _evaluator;
    private readonly StagedMitigationController _mitigation;

    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private Task? _loopTask;
    private Process? _watchdogProcess;
    private volatile bool _isPaused;
    private bool _disposed;

    public bool IsPaused => _isPaused;
    public EngineTickState? LatestState { get; private set; }

    public event Action<EngineTickState>? StateUpdated;
    public event Action<ActionRecord>? ActionLogged;

    public FreezeGuardHost(RuntimePaths paths)
    {
        Paths = paths;
        ConfigStore = new ConfigStore(paths.ConfigPath);
        History = new IncidentHistoryStore(paths.HistoryPath);
        History.RecordAdded += r => ActionLogged?.Invoke(r);

        ToolRegistry = new ChildToolRegistry(paths.ActiveToolsPath);
        SafetyPolicy = new ProcessSafetyPolicy(Environment.ProcessId);
        Journal = new WriteAheadJournal(paths.JournalPath, Environment.ProcessId);
        Mutator = new Win32ProcessMutator();
        Restorer = new JournalRestorer(Journal, Mutator, History);
        Rescue = new RescueCoordinator(SafetyPolicy, Journal, Mutator, Restorer, History);
        HangDoctor = new HangDoctorService(Environment.ProcessId, new WaitChainAnalyzer(), History);

        _sampler = new Win32SystemSampler(SafetyPolicy, ToolRegistry);
        _probe = new SchedulerLatencyProbe(() => ConfigStore.Current.GetEffectiveThresholds().ProbeSleepMs);
        _evaluator = new EarlyWarningEvaluator();
        _mitigation = new StagedMitigationController(SafetyPolicy, Journal, Mutator, Restorer, History);
    }

    public void Start(string? currentExecutablePath = null)
    {
        // 1. Recover any leftover changes from a previous crash/reboot
        Restorer.RestoreAll("Startup journal verification & recovery");

        // 2. Launch detached crash-recovery Watchdog (--watchdog <enginePid>)
        string exe = currentExecutablePath ?? Environment.ProcessPath ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(exe) &&
            File.Exists(exe) &&
            Path.GetFileName(exe).StartsWith("FreezeGuard", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                _watchdogProcess = WatchdogRunner.SpawnDetachedWatchdog(Environment.ProcessId, exe, Paths.BaseDirectory);
                if (_watchdogProcess is not null)
                {
                    SafetyPolicy.RegisterGuardianPid(_watchdogProcess.Id);
                }
            }
            catch
            {
            }
        }

        // 3. Start 50ms scheduler latency probe & main adaptive engine loop
        _probe.Start();
        _loopTask = Task.Run(EngineLoopAsync);
    }

    public void SetPaused(bool paused)
    {
        _isPaused = paused;
        if (paused)
        {
            _evaluator.Reset();
        }
        SignalWake();
    }

    public void SetDryRun(bool dryRun)
    {
        ConfigStore.Update(c => c.DryRun = dryRun);
        SignalWake();
    }

    public void SetGlobalMode(GlobalGuardMode mode)
    {
        ConfigStore.Update(c => c.GlobalMode = mode);
        SignalWake();
    }

    public void SetForegroundBoost(bool enabled)
    {
        ConfigStore.Update(c => c.EnableForegroundBoost = enabled);
        if (!enabled)
        {
            // Revert any active foreground boost immediately
            foreach (var e in Journal.GetEntries().Where(x => x.IsForegroundBoosted))
            {
                Restorer.RestoreSingle(e.Pid, e.StartTimeUtcTicks, "Foreground Boost disabled by user", ActionKind.ForegroundRestore);
            }
        }
        SignalWake();
    }

    public void SetAppProfile(string processName, AppProfileMode profile)
    {
        ConfigStore.Update(c => c.SetProfileForProcess(processName, profile));
        if (profile == AppProfileMode.Ignore)
        {
            string norm = GuardConfig.NormalizeAppName(processName);
            foreach (var e in Journal.GetEntries())
            {
                if (string.Equals(GuardConfig.NormalizeAppName(e.ProcessName), norm, StringComparison.OrdinalIgnoreCase))
                {
                    Restorer.RestoreSingle(e.Pid, e.StartTimeUtcTicks, $"App profile changed to Ignore ({processName})");
                }
            }
        }
        SignalWake();
    }

    public IReadOnlyList<ActionRecord> RestoreAllNow(string reason = "Manual Restore All triggered by user")
    {
        _evaluator.Reset();
        var res = Restorer.RestoreAll(reason, ActionKind.RestoreAll);
        SignalWake();
        return res;
    }

    public ActionRecord? ApproveHeadroomForCurrentSaturator()
    {
        var state = LatestState;
        var fg = state?.Alert.ForegroundSaturator;
        if (fg is null)
            return null;

        var rec = _mitigation.ApplyUserApprovedHeadroom(fg, ConfigStore.Current.DryRun);
        SignalWake();
        return rec;
    }

    public void DismissHeadroomForCurrentSaturator()
    {
        var fg = LatestState?.Alert.ForegroundSaturator;
        if (fg is not null)
        {
            _evaluator.DismissHeadroomPrompt(fg.Identity);
            SignalWake();
        }
    }

    public IReadOnlyList<ActionRecord> ExecuteUserRescue(
        IReadOnlyList<ProcessSample> selectedHogs,
        string hangContextReason,
        int durationSeconds = 30)
    {
        var recs = Rescue.SuspendSelectedHogs(
            selectedHogs,
            hangContextReason,
            durationSeconds,
            ConfigStore.Current.DryRun);
        SignalWake();
        return recs;
    }

    public IReadOnlyList<ActionRecord> ResumeRescueNow()
    {
        var recs = Rescue.ResumeAllSuspendedNow("User resumed Rescue early");
        SignalWake();
        return recs;
    }

    private void SignalWake()
    {
        if (_wakeSignal.CurrentCount == 0)
        {
            try { _wakeSignal.Release(); } catch { }
        }
    }

    private async Task EngineLoopAsync()
    {
        var token = _cts.Token;

        // Initial warmup baseline sample
        _ = _sampler.Sample(ConfigStore.Current, 0.0, GuardEngineState.Calm, 2000, Journal.GetActiveEntriesMap());
        await Task.Delay(250, token).ConfigureAwait(false);

        bool prevAlerted = false;

        while (!token.IsCancellationRequested)
        {
            try
            {
                var cfg = ConfigStore.Current;
                var thresholds = cfg.GetEffectiveThresholds();
                bool paused = _isPaused;

                var engineState = paused
                    ? GuardEngineState.Paused
                    : (_evaluator.IsAlerted ? GuardEngineState.Alerted : GuardEngineState.Calm);

                int pollMs = engineState == GuardEngineState.Alerted
                    ? thresholds.AlertSampleIntervalMs
                    : thresholds.CalmSampleIntervalMs;

                double overshootMs = _probe.ConsumePeakOvershootMs();
                var journalMap = Journal.GetActiveEntriesMap();

                var snapshot = _sampler.Sample(cfg, overshootMs, engineState, pollMs, journalMap);
                var alert = paused
                    ? new PressureAlert(false, AlertTriggerFlags.None, 0, 0, "Protection paused", false, null)
                    : _evaluator.Evaluate(snapshot, cfg);

                // Update engineState immediately if alert just tripped on this tick
                if (!paused && alert.IsAlerted != prevAlerted)
                {
                    prevAlerted = alert.IsAlerted;
                    pollMs = alert.IsAlerted ? thresholds.AlertSampleIntervalMs : thresholds.CalmSampleIntervalMs;
                    snapshot = snapshot with
                    {
                        EngineState = alert.IsAlerted ? GuardEngineState.Alerted : GuardEngineState.Calm,
                        CurrentPollIntervalMs = pollMs
                    };

                    History.Append(new ActionRecord(
                        Id: Guid.NewGuid(),
                        TimestampUtc: snapshot.TimestampUtc,
                        Kind: ActionKind.AlertStateChanged,
                        IsDryRun: cfg.DryRun,
                        Pid: 0,
                        ProcessStartTimeUtcTicks: 0,
                        ProcessName: "System",
                        Summary: alert.IsAlerted
                            ? $"Entered ALERTED state (sampling accelerated to {pollMs} ms)"
                            : $"Returned to CALM state (sampling relaxed to {pollMs} ms)",
                        Reason: alert.SummaryReason,
                        BeforeState: alert.IsAlerted ? "Calm (2000ms)" : "Alerted (500ms)",
                        AfterState: alert.IsAlerted ? $"Alerted ({pollMs}ms)" : $"Calm ({pollMs}ms)",
                        Succeeded: true));
                }

                _ = _mitigation.EvaluateCycle(snapshot, alert, cfg);
                var hangs = HangDoctor.ScanHungWindows(snapshot, thresholds);

                var entriesList = Journal.GetEntries();
                var (suspCount, remSec) = Rescue.GetActiveRescueStatus();

                // If active Rescue countdown is running, refresh every 500ms so countdown banner & 30s auto-resume are crisp
                if (suspCount > 0)
                    pollMs = Math.Min(pollMs, 500);

                var tickState = new EngineTickState(
                    Snapshot: snapshot,
                    Alert: alert,
                    Config: cfg,
                    ActiveHangs: hangs,
                    ActiveJournalEntries: entriesList,
                    SuspendedCount: suspCount,
                    RescueRemainingSeconds: remSec);

                LatestState = tickState;
                StateUpdated?.Invoke(tickState);

                await _wakeSignal.WaitAsync(pollMs, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Never allow an unexpected transient exception to kill the guardian loop
                try { await Task.Delay(500, token).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    public void ShutdownAndRestore()
    {
        if (_disposed) return;
        _cts.Cancel();
        SignalWake();

        if (_loopTask is not null)
        {
            try { _loopTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
        }

        // Restore all journaled processes cleanly before exit so Watchdog observes an empty journal
        Restorer.RestoreAll("FreezeGuard clean shutdown restore");
        _probe.Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        ShutdownAndRestore();
        _disposed = true;
        _wakeSignal.Dispose();
        _cts.Dispose();
        _watchdogProcess?.Dispose();
    }
}
