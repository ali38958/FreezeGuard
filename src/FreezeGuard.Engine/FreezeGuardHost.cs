using System.Diagnostics;
using FreezeGuard.Core.Configuration;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Core.Services;
using FreezeGuard.Core.Storage;
using FreezeGuard.Engine.Diagnostics;
using FreezeGuard.Engine.Mitigation;
using FreezeGuard.Engine.Monitoring;
using FreezeGuard.Engine.Native;
using Microsoft.Win32;

namespace FreezeGuard.Engine;

public sealed record EngineTickState(
    SystemSnapshot Snapshot,
    PressureAlert Alert,
    GuardConfig Config,
    SystemContextSnapshot Context,
    LearningStatus Learning,
    ImpactSummary Impact,
    IReadOnlyList<ProfileSuggestion> Suggestions,
    IReadOnlyList<HangDiagnosis> ActiveHangs,
    IReadOnlyList<JournalEntry> ActiveJournalEntries,
    int SuspendedCount,
    double RescueRemainingSeconds,
    DateTimeOffset? PausedUntilUtc);

/// <summary>
/// Central thread-safe coordinator connecting Monitoring (Member 1), Mitigation/Watchdog/Rescue (Member 2),
/// Hang Doctor (Member 3), and Impact/Trust/History/UI (Member 4).
/// </summary>
public sealed class FreezeGuardHost : IDisposable
{
    public RuntimePaths Paths { get; }
    public ConfigStore ConfigStore { get; }
    public IncidentHistoryStore History { get; }
    public ImpactTracker ImpactTracker { get; }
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
    private readonly EngineHeartbeatChannel _heartbeat;

    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private readonly Dictionary<string, DateTimeOffset> _toastCooldowns = new(StringComparer.OrdinalIgnoreCase);

    private Task? _loopTask;
    private Process? _watchdogProcess;
    private string? _hostExePath;
    private bool _allowWatchdogRelaunch = true;
    private volatile bool _isPaused;
    private DateTimeOffset? _pausedUntilUtc;
    private ContextMode _lastContextMode = ContextMode.Work;
    private bool _notifiedLearningComplete;
    private bool _lifecycleHooked;
    private bool _disposed;

    public bool IsPaused => _isPaused;
    public DateTimeOffset? PausedUntilUtc => _pausedUntilUtc;
    public EngineTickState? LatestState { get; private set; }

    public event Action<EngineTickState>? StateUpdated;
    public event Action<ActionRecord>? ActionLogged;
    public event Action<ToastRequest>? ToastRequested;

    public FreezeGuardHost(RuntimePaths paths)
    {
        Paths = paths;
        ConfigStore = new ConfigStore(paths.ConfigPath);
        History = new IncidentHistoryStore(paths.HistoryPath);
        History.RecordAdded += r => ActionLogged?.Invoke(r);

        ImpactTracker = new ImpactTracker(paths.EpisodesPath);
        ToolRegistry = new ChildToolRegistry(paths.ActiveToolsPath);
        SafetyPolicy = new ProcessSafetyPolicy(Environment.ProcessId);
        Journal = new WriteAheadJournal(paths.JournalPath, Environment.ProcessId);
        Mutator = new Win32ProcessMutator();
        Restorer = new JournalRestorer(Journal, Mutator, History);
        Rescue = new RescueCoordinator(SafetyPolicy, Journal, Mutator, Restorer, History);
        HangDoctor = new HangDoctorService(Environment.ProcessId, new WaitChainAnalyzer(), History);

        _sampler = new Win32SystemSampler(SafetyPolicy, ToolRegistry);
        _probe = new SchedulerLatencyProbe(() => ConfigStore.Snapshot().GetEffectiveThresholds().ProbeSleepMs);
        _evaluator = new EarlyWarningEvaluator();
        _mitigation = new StagedMitigationController(SafetyPolicy, Journal, Mutator, Restorer, History);
        _heartbeat = new EngineHeartbeatChannel(paths.BaseDirectory);
    }

    public void Start(string? currentExecutablePath = null, bool allowWatchdogRelaunch = true)
    {
        _allowWatchdogRelaunch = allowWatchdogRelaunch;

        // Clear any leftover clean-exit marker from an earlier run
        try { if (File.Exists(Paths.CleanShutdownPath)) File.Delete(Paths.CleanShutdownPath); } catch { }

        // Initialize Learning Mode start clock once on first launch
        if (ConfigStore.Current.LearningModeEnabled && !ConfigStore.Current.LearningStartedUtc.HasValue)
        {
            ConfigStore.Update(c => c.LearningStartedUtc = DateTimeOffset.UtcNow);
        }

        // Keep the guardian's own background polling energy-efficient via Windows EcoQoS
        Win32Helpers.TryEnableSelfEcoQoS();

        // 1. Recover any leftover changes from a previous crash/reboot
        Restorer.RestoreAll("Startup journal verification & recovery");

        // 2. Launch detached crash-recovery Watchdog (--watchdog <enginePid>)
        _hostExePath = currentExecutablePath ?? Environment.ProcessPath ?? string.Empty;
        EnsureWatchdogRunning();

        // 3. Hook Windows sleep/resume, session lock, and logoff/shutdown events
        HookSystemLifecycleEvents();

        // 4. Start 50ms scheduler latency probe & main adaptive engine loop
        _probe.Start();
        _loopTask = Task.Run(EngineLoopAsync);
    }

    public void SetPaused(bool paused, TimeSpan? autoResumeAfter = null)
    {
        _isPaused = paused;
        _pausedUntilUtc = paused && autoResumeAfter.HasValue
            ? DateTimeOffset.UtcNow.Add(autoResumeAfter.Value)
            : null;
        if (paused)
        {
            _evaluator.Reset();
        }
        SignalWake();
    }

    public void PauseFor(TimeSpan duration) => SetPaused(true, duration);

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
            foreach (var e in Journal.GetEntries().Where(x => x.IsForegroundBoosted))
            {
                Restorer.RestoreSingle(e.Pid, e.StartTimeUtcTicks, "Foreground Boost disabled by user", ActionKind.ForegroundRestore);
            }
        }
        SignalWake();
    }

    public void ApplyLearningDecision(bool enableLiveProtection)
    {
        ConfigStore.Update(c =>
        {
            c.LearningModeEnabled = false;
            c.DryRun = !enableLiveProtection;
        });
        _notifiedLearningComplete = true;
        SignalWake();
    }

    public void ExtendLearningMode(int extraHours = 24)
    {
        ConfigStore.Update(c =>
        {
            c.LearningModeEnabled = true;
            c.LearningStartedUtc = DateTimeOffset.UtcNow;
            c.LearningModeHours = Math.Clamp(extraHours, 1, 24 * 14);
        });
        _notifiedLearningComplete = false;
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

    public void PanicRestoreAndPause(string source = "Global Panic Hotkey (Ctrl+Alt+Shift+F)")
    {
        _ = RestoreAllNow($"PANIC STOP: {source}");
        SetPaused(true);
        EmitToast(
            new ToastRequest(
                ToastKind.Info,
                "FreezeGuard Panic Stop",
                "All modified processes restored to original baseline and protection paused.",
                0,
                0,
                "System",
                IsCritical: true),
            suppressToasts: false);
    }

    public ActionRecord? UndoAction(ActionRecord action)
    {
        if (action.Pid <= 0)
            return null;

        ActionRecord? undone = Restorer.RestoreSingle(
            action.Pid,
            action.ProcessStartTimeUtcTicks,
            $"User clicked Undo on {action.Kind}",
            ActionKind.UserUndo);

        if (undone is null)
        {
            // Process may already have been restored or action was simulated — log explicit UserUndo for suggestions & history
            undone = new ActionRecord(
                Id: Guid.NewGuid(),
                TimestampUtc: DateTimeOffset.UtcNow,
                Kind: ActionKind.UserUndo,
                IsDryRun: action.IsDryRun,
                Pid: action.Pid,
                ProcessStartTimeUtcTicks: action.ProcessStartTimeUtcTicks,
                ProcessName: action.ProcessName,
                Summary: $"User undid {action.Kind} for {action.ProcessName} (PID {action.Pid})",
                Reason: "User clicked Undo",
                BeforeState: action.AfterState,
                AfterState: "Original Baseline",
                Succeeded: true);
            History.Append(undone);
        }

        // Prevent immediate re-throttling of the same process for 90 seconds
        _mitigation.SuppressProcessTemporarily(action.Pid, action.ProcessStartTimeUtcTicks, TimeSpan.FromSeconds(90));
        SignalWake();
        return undone;
    }

    public void NeverTouchApp(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return;

        string cleanName = ExtractCleanAppName(processName);
        SetAppProfile(cleanName, AppProfileMode.Ignore);
    }

    public ActionRecord? ApproveHeadroomForCurrentSaturator()
    {
        var state = LatestState;
        var fg = state?.Alert.ForegroundSaturator;
        if (fg is null)
            return null;

        var rec = _mitigation.ApplyUserApprovedHeadroom(fg, state!.Config.DryRun);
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
            ConfigStore.Snapshot().DryRun);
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

        _ = _sampler.Sample(ConfigStore.Snapshot(), 0.0, GuardEngineState.Calm, 2000, Journal.GetActiveEntriesMap());
        await Task.Delay(250, token).ConfigureAwait(false);

        bool prevAlerted = false;

        while (!token.IsCancellationRequested)
        {
            try
            {
                var now = DateTimeOffset.UtcNow;
                _heartbeat.Beat(Environment.ProcessId, now);
                EnsureWatchdogRunning();

                // Auto-resume timed Pause (e.g. "Pause 1h" from Tray Flyout)
                if (_isPaused && _pausedUntilUtc.HasValue && now >= _pausedUntilUtc.Value)
                {
                    _isPaused = false;
                    _pausedUntilUtc = null;
                }

                var rawCfg = ConfigStore.Snapshot();
                var historyAll = History.GetAll();
                var learning = LearningModeEvaluator.Evaluate(rawCfg, historyAll, now);
                bool forceSimulation = learning.State != LearningState.Off;

                var context = SystemContextMonitor.ReadCurrentContext();
                var (effectiveMode, suppressToasts, suppressHeadroom, calmIntervalMs) =
                    SystemContextMonitor.ResolveEffectiveBehavior(context, rawCfg);

                if (rawCfg.AutoContextModes && context.Mode != _lastContextMode)
                {
                    var prevMode = _lastContextMode;
                    _lastContextMode = context.Mode;
                    History.Append(new ActionRecord(
                        Id: Guid.NewGuid(),
                        TimestampUtc: now,
                        Kind: ActionKind.ContextChanged,
                        IsDryRun: rawCfg.DryRun || forceSimulation,
                        Pid: 0,
                        ProcessStartTimeUtcTicks: 0,
                        ProcessName: "System",
                        Summary: $"Auto-Context switched to {context.Label} mode",
                        Reason: $"Windows state: notification={context.NotificationState}, batterySaver={context.BatterySaver}, idle={context.IdleSeconds:F0}s",
                        BeforeState: prevMode.ToString(),
                        AfterState: $"{context.Mode} (Effective Guard: {effectiveMode})",
                        Succeeded: true));
                }

                var tickCfg = rawCfg.CloneForTick(effectiveMode, forceSimulation, suppressHeadroom);
                var thresholds = tickCfg.GetEffectiveThresholds();
                bool paused = _isPaused;

                var engineState = paused
                    ? GuardEngineState.Paused
                    : (_evaluator.IsAlerted ? GuardEngineState.Alerted : GuardEngineState.Calm);

                int pollMs = engineState == GuardEngineState.Alerted
                    ? thresholds.AlertSampleIntervalMs
                    : calmIntervalMs;

                double overshootMs = _probe.ConsumePeakOvershootMs();
                var journalMap = Journal.GetActiveEntriesMap();

                var snapshot = _sampler.Sample(tickCfg, overshootMs, engineState, pollMs, journalMap);
                var alert = paused
                    ? new PressureAlert(false, AlertTriggerFlags.None, 0, 0, "Protection paused", false, null)
                    : _evaluator.Evaluate(snapshot, tickCfg);

                if (!paused && alert.IsAlerted != prevAlerted)
                {
                    prevAlerted = alert.IsAlerted;
                    pollMs = alert.IsAlerted ? thresholds.AlertSampleIntervalMs : calmIntervalMs;
                    snapshot = snapshot with
                    {
                        EngineState = alert.IsAlerted ? GuardEngineState.Alerted : GuardEngineState.Calm,
                        CurrentPollIntervalMs = pollMs
                    };

                    History.Append(new ActionRecord(
                        Id: Guid.NewGuid(),
                        TimestampUtc: snapshot.TimestampUtc,
                        Kind: ActionKind.AlertStateChanged,
                        IsDryRun: tickCfg.DryRun,
                        Pid: 0,
                        ProcessStartTimeUtcTicks: 0,
                        ProcessName: "System",
                        Summary: alert.IsAlerted
                            ? $"Entered ALERTED state (sampling accelerated to {pollMs} ms)"
                            : $"Returned to CALM state (sampling relaxed to {pollMs} ms)",
                        Reason: alert.SummaryReason,
                        BeforeState: alert.IsAlerted ? $"Calm ({calmIntervalMs}ms)" : $"Alerted ({thresholds.AlertSampleIntervalMs}ms)",
                        AfterState: alert.IsAlerted ? $"Alerted ({pollMs}ms)" : $"Calm ({pollMs}ms)",
                        Succeeded: true));
                }

                var cycleActions = _mitigation.EvaluateCycle(snapshot, alert, tickCfg);
                var hangs = HangDoctor.ScanHungWindows(snapshot, thresholds);

                ImpactTracker.RecordTick(snapshot, alert, cycleActions);

                // Refresh history/impact/suggestions after cycle actions
                var updatedHistory = History.GetAll();
                var impact = ImpactTracker.Summarize(updatedHistory, TimeSpan.FromDays(7));
                var suggestions = ProfileSuggestionEngine.Analyze(updatedHistory, rawCfg);

                MaybeEmitActionToasts(cycleActions, hangs, alert, learning, suppressToasts);

                var entriesList = Journal.GetEntries();
                var (suspCount, remSec) = Rescue.GetActiveRescueStatus();
                if (suspCount > 0)
                    pollMs = Math.Min(pollMs, 500);

                var tickState = new EngineTickState(
                    Snapshot: snapshot,
                    Alert: alert,
                    Config: tickCfg,
                    Context: context,
                    Learning: learning,
                    Impact: impact,
                    Suggestions: suggestions,
                    ActiveHangs: hangs,
                    ActiveJournalEntries: entriesList,
                    SuspendedCount: suspCount,
                    RescueRemainingSeconds: remSec,
                    PausedUntilUtc: _pausedUntilUtc);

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
                try { await Task.Delay(500, token).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    private void MaybeEmitActionToasts(
        IReadOnlyList<ActionRecord> cycleActions,
        IReadOnlyList<HangDiagnosis> hangs,
        PressureAlert alert,
        LearningStatus learning,
        bool suppressToasts)
    {
        if (suppressToasts)
            return;

        if (learning.State == LearningState.ReadyForDecision && !_notifiedLearningComplete)
        {
            _notifiedLearningComplete = true;
            EmitToast(
                new ToastRequest(
                    ToastKind.Learning,
                    "FreezeGuard Learning Period Complete",
                    $"Previewed {learning.SimulatedActions} mitigation(s). Open Dashboard to enable Live Protection.",
                    0, 0, "System", IsCritical: true),
                suppressToasts: false);
            return;
        }

        // Prioritize Hang Doctor alerts
        if (hangs.Count > 0)
        {
            var h = hangs[0];
            var advice = HangAdvisor.Explain(h);
            EmitToast(
                new ToastRequest(
                    ToastKind.Hang,
                    $"Not Responding: {h.CategoryLabel}",
                    $"{h.WindowTitle} — {advice.Headline}",
                    h.Pid,
                    h.ProcessStartTimeUtcTicks,
                    h.ProcessName,
                    IsCritical: false),
                suppressToasts: false);
            return;
        }

        // Notify once per process/cooldown when a live mitigation runs
        var throttleAct = cycleActions.FirstOrDefault(a =>
            !a.IsDryRun &&
            a.Succeeded &&
            a.Kind is ActionKind.ThrottleStage1 or ActionKind.ThrottleStage2 or ActionKind.ThrottleStage3);

        if (throttleAct is not null)
        {
            string shortMsg = $"{throttleAct.ProcessName} was heavy in the background — eased ({throttleAct.AfterState}).";
            EmitToast(
                new ToastRequest(
                    ToastKind.Mitigation,
                    "FreezeGuard Protected Responsiveness",
                    shortMsg,
                    throttleAct.Pid,
                    throttleAct.ProcessStartTimeUtcTicks,
                    throttleAct.ProcessName,
                    IsCritical: false),
                suppressToasts: false);
            return;
        }

        if (alert.HeadroomPromptEligible && alert.ForegroundSaturator is { } fg)
        {
            EmitToast(
                new ToastRequest(
                    ToastKind.Headroom,
                    "Active App Saturating CPU",
                    $"{fg.DisplayName} is using {fg.CpuPercent:F0}% CPU. Leave 1 core free for Windows?",
                    fg.Identity.Pid,
                    fg.Identity.StartTimeUtcTicks,
                    fg.DisplayName,
                    IsCritical: false),
                suppressToasts: false);
        }
    }

    private void EmitToast(ToastRequest request, bool suppressToasts)
    {
        if (suppressToasts && !request.IsCritical)
            return;

        string key = $"{request.Kind}:{request.ProcessName}";
        var now = DateTimeOffset.UtcNow;
        lock (_toastCooldowns)
        {
            if (!request.IsCritical &&
                _toastCooldowns.TryGetValue(key, out var last) &&
                (now - last) < TimeSpan.FromSeconds(45))
            {
                return;
            }
            _toastCooldowns[key] = now;
        }

        ToastRequested?.Invoke(request);
    }

    private void EnsureWatchdogRunning()
    {
        if (string.IsNullOrWhiteSpace(_hostExePath) ||
            !File.Exists(_hostExePath) ||
            !Path.GetFileName(_hostExePath).StartsWith("FreezeGuard", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (_watchdogProcess is not null)
        {
            try
            {
                if (!_watchdogProcess.HasExited)
                    return;
            }
            catch
            {
            }
            _watchdogProcess.Dispose();
            _watchdogProcess = null;
        }

        try
        {
            _watchdogProcess = WatchdogRunner.SpawnDetachedWatchdog(
                Environment.ProcessId,
                _hostExePath,
                Paths.BaseDirectory,
                _allowWatchdogRelaunch);

            if (_watchdogProcess is not null)
            {
                SafetyPolicy.RegisterGuardianPid(_watchdogProcess.Id);
            }
        }
        catch
        {
        }
    }

    private void HookSystemLifecycleEvents()
    {
        if (_lifecycleHooked)
            return;
        _lifecycleHooked = true;

        try
        {
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.SessionEnding += OnSessionEnding;
        }
        catch
        {
        }
    }

    private void UnhookSystemLifecycleEvents()
    {
        if (!_lifecycleHooked)
            return;
        _lifecycleHooked = false;

        try
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.SessionEnding -= OnSessionEnding;
        }
        catch
        {
        }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            RestoreAllNow("Windows entering sleep/suspend — restoring all modified processes cleanly");
        }
        else if (e.Mode == PowerModes.Resume)
        {
            _evaluator.Reset();
            SignalWake();
        }
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.ConsoleDisconnect)
        {
            RestoreAllNow($"Windows session transition ({e.Reason}) — restoring modified processes");
        }
        else if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.RemoteConnect or SessionSwitchReason.ConsoleConnect)
        {
            _evaluator.Reset();
            SignalWake();
        }
    }

    private void OnSessionEnding(object sender, SessionEndingEventArgs e)
    {
        WriteCleanShutdownMarker();
        RestoreAllNow($"Windows {e.Reason} — restoring all modified processes");
    }

    private void WriteCleanShutdownMarker()
    {
        try
        {
            File.WriteAllText(Paths.CleanShutdownPath, DateTimeOffset.UtcNow.ToString("O"));
        }
        catch
        {
        }
    }

    private static string ExtractCleanAppName(string raw)
    {
        int start = raw.IndexOf('[');
        if (start >= 0)
        {
            int end = raw.IndexOf(']', start);
            if (end > start + 1)
                return raw[(start + 1)..end].Trim();
        }
        return GuardConfig.NormalizeAppName(raw);
    }

    public void ShutdownAndRestore()
    {
        if (_disposed) return;

        WriteCleanShutdownMarker();
        UnhookSystemLifecycleEvents();

        _cts.Cancel();
        SignalWake();

        if (_loopTask is not null)
        {
            try { _loopTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
        }

        Restorer.RestoreAll("FreezeGuard clean shutdown restore");
        _probe.Dispose();
        _heartbeat.Dispose();
        ConfigStore.Dispose();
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
