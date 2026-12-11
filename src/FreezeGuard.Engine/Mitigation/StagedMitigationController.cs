using FreezeGuard.Core.Configuration;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Core.Storage;

namespace FreezeGuard.Engine.Mitigation;

/// <summary>
/// Member 2: Orchestrates target selection, Dry-Run vs. Live staged throttling,
/// Foreground Boost, instant un-throttling on focus switch, user-approved Headroom, and 15s calm auto-restore.
/// </summary>
public sealed class StagedMitigationController
{
    private readonly ProcessSafetyPolicy _safetyPolicy;
    private readonly WriteAheadJournal _journal;
    private readonly IProcessMutator _mutator;
    private readonly JournalRestorer _restorer;
    private readonly IncidentHistoryStore? _history;

    // Tracks last dry-run log per (UniqueKey, Stage) to prevent log spam at 500ms polling
    private readonly Dictionary<string, DateTimeOffset> _dryRunCooldowns = [];
    // Tracks temporary per-process cooldowns after a user Undo so FreezeGuard doesn't immediately re-throttle
    private readonly Dictionary<string, DateTimeOffset> _undoSuppressUntilUtc = [];
    private readonly object _suppressSync = new();
    // Minimum gap before escalating the same process from Stage 1 -> Stage 2 -> Stage 3
    private readonly TimeSpan _stageEscalationDelay;

    public bool AllowMultiStageEscalation { get; set; } = true;

    public void SuppressProcessTemporarily(int pid, long startTimeUtcTicks, TimeSpan duration)
    {
        if (pid <= 0) return;
        string key = $"{pid}:{startTimeUtcTicks}";
        lock (_suppressSync)
        {
            _undoSuppressUntilUtc[key] = DateTimeOffset.UtcNow.Add(duration);
        }
    }

    private bool IsTemporarilySuppressed(string uniqueKey, DateTimeOffset now)
    {
        lock (_suppressSync)
        {
            if (!_undoSuppressUntilUtc.TryGetValue(uniqueKey, out var until))
                return false;
            if (now >= until)
            {
                _undoSuppressUntilUtc.Remove(uniqueKey);
                return false;
            }
            return true;
        }
    }

    public StagedMitigationController(
        ProcessSafetyPolicy safetyPolicy,
        WriteAheadJournal journal,
        IProcessMutator mutator,
        JournalRestorer restorer,
        IncidentHistoryStore? history = null,
        TimeSpan? stageEscalationDelay = null)
    {
        _safetyPolicy = safetyPolicy;
        _journal = journal;
        _mutator = mutator;
        _restorer = restorer;
        _history = history;
        _stageEscalationDelay = stageEscalationDelay ?? TimeSpan.FromSeconds(2.0);
    }

    public IReadOnlyList<ActionRecord> EvaluateCycle(
        SystemSnapshot snapshot,
        PressureAlert alert,
        GuardConfig config)
    {
        var actions = new List<ActionRecord>();
        var now = snapshot.TimestampUtc;
        var thresholds = config.GetEffectiveThresholds();

        // 0. Always resume any expired 30s Rescue suspensions first
        var expiredResumes = _restorer.ResumeExpiredSuspensions(now);
        if (expiredResumes.Count > 0)
            actions.AddRange(expiredResumes);

        if (snapshot.EngineState == GuardEngineState.Paused)
            return actions;

        var activeJournal = _journal.GetActiveEntriesMap();
        var procByKey = snapshot.Processes.ToDictionary(p => p.Identity.UniqueKey, StringComparer.Ordinal);

        // 1. CRITICAL SAFETY: If any throttled process became the foreground app, immediately restore it!
        //    Also restore any previously foreground-boosted app that is NO LONGER in the foreground.
        foreach (var entry in activeJournal.Values)
        {
            if (procByKey.TryGetValue(entry.UniqueKey, out var liveSample))
            {
                if (liveSample.IsForeground && entry.CurrentThrottleStage != MitigationStage.None)
                {
                    var rec = _restorer.RestoreSingle(
                        entry.Pid,
                        entry.StartTimeUtcTicks,
                        "Process moved to foreground — foreground app is never throttled",
                        ActionKind.RestoreProcess);
                    if (rec is not null)
                        actions.Add(rec);
                    continue;
                }

                if (!liveSample.IsForeground && entry.IsForegroundBoosted)
                {
                    var rec = _restorer.RestoreSingle(
                        entry.Pid,
                        entry.StartTimeUtcTicks,
                        "Process left foreground — reverting Foreground Boost",
                        ActionKind.ForegroundRestore);
                    if (rec is not null)
                        actions.Add(rec);
                }
            }
            else if (!entry.IsSuspended)
            {
                // Process exited naturally; clean up stale journal record safely
                _journal.RemoveEntry(entry.Pid, entry.StartTimeUtcTicks);
            }
        }

        // Refresh active journal snapshot after foreground transitions
        activeJournal = _journal.GetActiveEntriesMap();

        // 2. Foreground Boost (Team Feature #1): Boost active app when under load OR when app profile == Boost
        if (config.EnableForegroundBoost)
        {
            var fgSample = snapshot.Processes.FirstOrDefault(p => p.Identity.Pid == snapshot.ForegroundPid)
                           ?? snapshot.Processes.FirstOrDefault(p => p.IsForeground);

            if (fgSample is not null &&
                _safetyPolicy.CanForegroundBoost(fgSample) &&
                (alert.IsAlerted || fgSample.Profile == AppProfileMode.Boost))
            {
                bool alreadyBoosted = activeJournal.TryGetValue(fgSample.Identity.UniqueKey, out var fgEntry) &&
                                      (fgEntry.IsForegroundBoosted || fgEntry.IsHeadroomLimited);
                if (!alreadyBoosted)
                {
                    var boostRec = ApplyOrSimulateForegroundBoost(fgSample, alert, config.DryRun, now);
                    if (boostRec is not null)
                        actions.Add(boostRec);
                }
            }
        }

        // 3. If NOT alerted: check if calm duration >= CalmRestoreSeconds (15s default) to undo background throttles
        if (!alert.IsAlerted)
        {
            if (alert.CalmSeconds >= thresholds.CalmRestoreSeconds)
            {
                foreach (var entry in activeJournal.Values)
                {
                    if (entry.IsSuspended)
                        continue; // Rescue has its own 30s timer / manual resume
                    if (entry.IsForegroundBoosted &&
                        procByKey.TryGetValue(entry.UniqueKey, out var fgLive) &&
                        fgLive.IsForeground &&
                        fgLive.Profile == AppProfileMode.Boost)
                    {
                        continue; // Keep explicit Boost profile active while in foreground
                    }

                    if (entry.CurrentThrottleStage != MitigationStage.None ||
                        entry.IsHeadroomLimited ||
                        entry.IsForegroundBoosted)
                    {
                        var rec = _restorer.RestoreSingle(
                            entry.Pid,
                            entry.StartTimeUtcTicks,
                            $"System calm for {alert.CalmSeconds:F1}s (>= {thresholds.CalmRestoreSeconds:F0}s threshold)",
                            ActionKind.RestoreProcess);
                        if (rec is not null)
                            actions.Add(rec);
                    }
                }
            }

            return actions;
        }

        // 4. System IS Alerted -> Select background targets
        activeJournal = _journal.GetActiveEntriesMap();
        var targets = SelectBackgroundTargets(snapshot, alert, thresholds);

        foreach (var target in targets)
        {
            if (IsTemporarilySuppressed(target.Identity.UniqueKey, now))
                continue;

            activeJournal.TryGetValue(target.Identity.UniqueKey, out var existingEntry);
            if (existingEntry?.IsSuspended == true)
                continue;

            var currentStage = existingEntry?.CurrentThrottleStage ?? MitigationStage.None;
            MitigationStage nextStage;

            if (currentStage == MitigationStage.None)
            {
                nextStage = MitigationStage.Stage1_BelowNormalAndEcoQoS;
            }
            else if (!AllowMultiStageEscalation)
            {
                continue;
            }
            else if (existingEntry is not null && (now - existingEntry.LastUpdatedUtc) < _stageEscalationDelay)
            {
                continue; // Wait briefly for current stage to take effect before escalating
            }
            else if (currentStage == MitigationStage.Stage1_BelowNormalAndEcoQoS)
            {
                nextStage = MitigationStage.Stage2_LowMemoryPriority;
            }
            else if (currentStage == MitigationStage.Stage2_LowMemoryPriority)
            {
                nextStage = MitigationStage.Stage3_LeaveOneCoreFree;
            }
            else
            {
                continue; // Already at Stage 3 max mitigation
            }

            string targetReason = BuildTargetReason(target, alert, thresholds);
            var rec = ApplyOrSimulateThrottleStage(target, nextStage, targetReason, config.DryRun, now);
            if (rec is not null)
                actions.Add(rec);
        }

        return actions;
    }

    /// <summary>
    /// Team Feature #2: User-approved Headroom action leaving 1 logical core free on a saturating foreground app.
    /// Never executed without explicit user confirmation.
    /// </summary>
    public ActionRecord? ApplyUserApprovedHeadroom(ProcessSample foregroundApp, bool isDryRun)
    {
        string reason = $"User approved Headroom: foreground app {foregroundApp.DisplayName} using {foregroundApp.CpuPercent:F1}% CPU";
        var now = DateTimeOffset.UtcNow;

        if (isDryRun)
        {
            var dryRec = new ActionRecord(
                Id: Guid.NewGuid(),
                TimestampUtc: now,
                Kind: ActionKind.HeadroomLimit,
                IsDryRun: true,
                Pid: foregroundApp.Identity.Pid,
                ProcessStartTimeUtcTicks: foregroundApp.Identity.StartTimeUtcTicks,
                ProcessName: foregroundApp.DisplayName,
                Summary: $"[Dry-Run] Would reserve 1 logical core for Windows on {foregroundApp.DisplayName} (PID {foregroundApp.Identity.Pid})",
                Reason: reason,
                BeforeState: "All Cores",
                AfterState: "1 Core Reserved",
                Succeeded: true);
            _history?.Append(dryRec);
            return dryRec;
        }

        if (!_mutator.TryCaptureBaseline(
                foregroundApp.Identity.Pid,
                foregroundApp.Identity.StartTimeUtcTicks,
                out var baseline,
                out var capErr))
        {
            return null;
        }

        _journal.WriteAheadPrepare(foregroundApp.Identity, baseline, e =>
        {
            e.IsHeadroomLimited = true;
            e.LastReason = reason;
        });

        bool ok = _mutator.TryApplyStage3LeaveOneCoreFree(
            foregroundApp.Identity.Pid,
            foregroundApp.Identity.StartTimeUtcTicks,
            out var before,
            out var after,
            out var err);

        var rec = new ActionRecord(
            Id: Guid.NewGuid(),
            TimestampUtc: now,
            Kind: ActionKind.HeadroomLimit,
            IsDryRun: false,
            Pid: foregroundApp.Identity.Pid,
            ProcessStartTimeUtcTicks: foregroundApp.Identity.StartTimeUtcTicks,
            ProcessName: foregroundApp.DisplayName,
            Summary: ok
                ? $"Reserved 1 core for Windows on foreground {foregroundApp.DisplayName} (PID {foregroundApp.Identity.Pid})"
                : $"Headroom affinity update failed on {foregroundApp.DisplayName}: {err}",
            Reason: reason,
            BeforeState: before,
            AfterState: after,
            Succeeded: ok,
            ErrorMessage: err);

        _history?.Append(rec);
        return rec;
    }

    private List<ProcessSample> SelectBackgroundTargets(
        SystemSnapshot snapshot,
        PressureAlert alert,
        GuardThresholds thresholds)
    {
        var selected = new Dictionary<string, ProcessSample>(StringComparer.Ordinal);
        var eligibleBg = snapshot.Processes.Where(_safetyPolicy.CanThrottle).ToList();

        bool cpuOrLatencyAlert =
            alert.ActiveTriggers.HasFlag(AlertTriggerFlags.HighCpu) ||
            alert.ActiveTriggers.HasFlag(AlertTriggerFlags.SchedulerOvershoot);

        if (cpuOrLatencyAlert)
        {
            foreach (var p in eligibleBg)
            {
                double hogThreshold = p.Profile switch
                {
                    AppProfileMode.Restrain => Math.Max(10.0, thresholds.BackgroundHogCpuPercent * 0.6),
                    AppProfileMode.Boost => Math.Min(60.0, thresholds.BackgroundHogCpuPercent * 1.5),
                    _ => thresholds.BackgroundHogCpuPercent
                };

                if (p.CpuPercent > hogThreshold)
                {
                    selected[p.Identity.UniqueKey] = p;
                }
            }
        }

        if (alert.ActiveTriggers.HasFlag(AlertTriggerFlags.LowMemory))
        {
            // Spec: "or the largest working set when RAM is low"
            var largestRamHog = eligibleBg
                .Where(p => p.WorkingSetBytes >= 32L * 1024 * 1024) // Ignore tiny <32MB background helpers
                .OrderByDescending(p => p.Profile == AppProfileMode.Restrain ? p.WorkingSetBytes * 2 : p.WorkingSetBytes)
                .FirstOrDefault();

            if (largestRamHog is not null)
            {
                selected[largestRamHog.Identity.UniqueKey] = largestRamHog;
            }
        }

        return selected.Values.ToList();
    }

    private ActionRecord? ApplyOrSimulateThrottleStage(
        ProcessSample target,
        MitigationStage stage,
        string reason,
        bool isDryRun,
        DateTimeOffset now)
    {
        var kind = stage switch
        {
            MitigationStage.Stage1_BelowNormalAndEcoQoS => ActionKind.ThrottleStage1,
            MitigationStage.Stage2_LowMemoryPriority => ActionKind.ThrottleStage2,
            _ => ActionKind.ThrottleStage3
        };

        string stageDesc = stage switch
        {
            MitigationStage.Stage1_BelowNormalAndEcoQoS => "BelowNormal priority + EcoQoS",
            MitigationStage.Stage2_LowMemoryPriority => "Low memory priority",
            _ => "CPU affinity (1 logical core reserved)"
        };

        if (isDryRun)
        {
            string dryKey = $"{target.Identity.UniqueKey}:{stage}";
            if (_dryRunCooldowns.TryGetValue(dryKey, out var lastLog) &&
                (now - lastLog) < TimeSpan.FromSeconds(10))
            {
                return null;
            }
            _dryRunCooldowns[dryKey] = now;

            var dryRec = new ActionRecord(
                Id: Guid.NewGuid(),
                TimestampUtc: now,
                Kind: kind,
                IsDryRun: true,
                Pid: target.Identity.Pid,
                ProcessStartTimeUtcTicks: target.Identity.StartTimeUtcTicks,
                ProcessName: target.DisplayName,
                Summary: $"[Dry-Run] Would apply {stageDesc} to {target.DisplayName} (PID {target.Identity.Pid})",
                Reason: reason,
                BeforeState: target.RoleState.ToString(),
                AfterState: stageDesc,
                Succeeded: true);

            _history?.Append(dryRec);
            return dryRec;
        }

        // LIVE MODE: Capture baseline -> Write-Ahead to Journal -> Execute Win32 Mutation
        if (!_mutator.TryCaptureBaseline(
                target.Identity.Pid,
                target.Identity.StartTimeUtcTicks,
                out var baseline,
                out var capErr))
        {
            return null;
        }

        var previousStage = _journal.TryGetEntry(target.Identity.Pid, target.Identity.StartTimeUtcTicks, out var prevEntry)
            ? prevEntry?.CurrentThrottleStage ?? MitigationStage.None
            : MitigationStage.None;

        _journal.WriteAheadPrepare(target.Identity, baseline, e =>
        {
            e.CurrentThrottleStage = stage;
            e.LastReason = reason;
        });

        string before, after;
        string? err;
        bool ok = stage switch
        {
            MitigationStage.Stage1_BelowNormalAndEcoQoS =>
                _mutator.TryApplyStage1(target.Identity.Pid, target.Identity.StartTimeUtcTicks, out before, out after, out err),
            MitigationStage.Stage2_LowMemoryPriority =>
                _mutator.TryApplyStage2(target.Identity.Pid, target.Identity.StartTimeUtcTicks, out before, out after, out err),
            _ =>
                _mutator.TryApplyStage3LeaveOneCoreFree(target.Identity.Pid, target.Identity.StartTimeUtcTicks, out before, out after, out err)
        };

        if (!ok)
        {
            // Rollback stage flag in journal if mutation was rejected (e.g. access denied)
            if (previousStage == MitigationStage.None)
                _journal.RemoveEntry(target.Identity.Pid, target.Identity.StartTimeUtcTicks);
            else
                _journal.UpdateExistingEntry(target.Identity.Pid, target.Identity.StartTimeUtcTicks, e => e.CurrentThrottleStage = previousStage);
        }

        var rec = new ActionRecord(
            Id: Guid.NewGuid(),
            TimestampUtc: now,
            Kind: kind,
            IsDryRun: false,
            Pid: target.Identity.Pid,
            ProcessStartTimeUtcTicks: target.Identity.StartTimeUtcTicks,
            ProcessName: target.DisplayName,
            Summary: ok
                ? $"Applied {stageDesc} to {target.DisplayName} (PID {target.Identity.Pid})"
                : $"Failed {stageDesc} on {target.DisplayName} (PID {target.Identity.Pid}): {err}",
            Reason: reason,
            BeforeState: before,
            AfterState: after,
            Succeeded: ok,
            ErrorMessage: err);

        _history?.Append(rec);
        return rec;
    }

    private ActionRecord? ApplyOrSimulateForegroundBoost(
        ProcessSample fg,
        PressureAlert alert,
        bool isDryRun,
        DateTimeOffset now)
    {
        string reason = fg.Profile == AppProfileMode.Boost
            ? $"Foreground app has Boost profile ({fg.DisplayName})"
            : $"Protecting active foreground app under load ({alert.SummaryReason})";

        if (isDryRun)
        {
            string dryKey = $"{fg.Identity.UniqueKey}:FgBoost";
            if (_dryRunCooldowns.TryGetValue(dryKey, out var last) &&
                (now - last) < TimeSpan.FromSeconds(15))
            {
                return null;
            }
            _dryRunCooldowns[dryKey] = now;

            var dryRec = new ActionRecord(
                Id: Guid.NewGuid(),
                TimestampUtc: now,
                Kind: ActionKind.ForegroundBoost,
                IsDryRun: true,
                Pid: fg.Identity.Pid,
                ProcessStartTimeUtcTicks: fg.Identity.StartTimeUtcTicks,
                ProcessName: fg.DisplayName,
                Summary: $"[Dry-Run] Would boost foreground {fg.DisplayName} (PID {fg.Identity.Pid}) to AboveNormal + min working set",
                Reason: reason,
                BeforeState: "Normal",
                AfterState: "AboveNormal + SoftMinWS",
                Succeeded: true);
            _history?.Append(dryRec);
            return dryRec;
        }

        if (!_mutator.TryCaptureBaseline(fg.Identity.Pid, fg.Identity.StartTimeUtcTicks, out var baseline, out _))
            return null;

        _journal.WriteAheadPrepare(fg.Identity, baseline, e =>
        {
            e.IsForegroundBoosted = true;
            e.LastReason = reason;
        });

        bool ok = _mutator.TryApplyForegroundBoost(
            fg.Identity.Pid,
            fg.Identity.StartTimeUtcTicks,
            fg.WorkingSetBytes,
            out var before,
            out var after,
            out var err);

        if (!ok)
        {
            _journal.RemoveEntry(fg.Identity.Pid, fg.Identity.StartTimeUtcTicks);
            return null;
        }

        var rec = new ActionRecord(
            Id: Guid.NewGuid(),
            TimestampUtc: now,
            Kind: ActionKind.ForegroundBoost,
            IsDryRun: false,
            Pid: fg.Identity.Pid,
            ProcessStartTimeUtcTicks: fg.Identity.StartTimeUtcTicks,
            ProcessName: fg.DisplayName,
            Summary: $"Boosted foreground {fg.DisplayName} (PID {fg.Identity.Pid}) -> {after}",
            Reason: reason,
            BeforeState: before,
            AfterState: after,
            Succeeded: true);

        _history?.Append(rec);
        return rec;
    }

    private static string BuildTargetReason(
        ProcessSample target,
        PressureAlert alert,
        GuardThresholds thresholds)
    {
        var reasons = new List<string>(2) { alert.SummaryReason };
        if (alert.ActiveTriggers.HasFlag(AlertTriggerFlags.LowMemory) && target.CpuPercent <= thresholds.BackgroundHogCpuPercent)
        {
            reasons.Add($"bg memory hog ({target.WorkingSetMb:F0} MB working set)");
        }
        else
        {
            reasons.Add($"bg hog using {target.CpuPercent:F1}% CPU (> {thresholds.BackgroundHogCpuPercent:F0}% limit)");
        }
        return string.Join(" | ", reasons);
    }
}
