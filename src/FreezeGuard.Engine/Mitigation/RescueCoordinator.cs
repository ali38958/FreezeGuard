using FreezeGuard.Core.Contracts;
using FreezeGuard.Core.Storage;

namespace FreezeGuard.Engine.Mitigation;

/// <summary>
/// Member 2: User-approved Rescue suspension of background hogs (at most 30 s, auto-resumed & journaled).
/// Protected processes and the foreground app are strictly excluded.
/// </summary>
public sealed class RescueCoordinator
{
    public const int HardMaxSuspendSeconds = 30;

    private readonly ProcessSafetyPolicy _safetyPolicy;
    private readonly WriteAheadJournal _journal;
    private readonly IProcessMutator _mutator;
    private readonly JournalRestorer _restorer;
    private readonly IncidentHistoryStore? _history;

    public RescueCoordinator(
        ProcessSafetyPolicy safetyPolicy,
        WriteAheadJournal journal,
        IProcessMutator mutator,
        JournalRestorer restorer,
        IncidentHistoryStore? history = null)
    {
        _safetyPolicy = safetyPolicy;
        _journal = journal;
        _mutator = mutator;
        _restorer = restorer;
        _history = history;
    }

    public IReadOnlyList<ActionRecord> SuspendSelectedHogs(
        IEnumerable<ProcessSample> selectedHogs,
        string hangContextReason,
        int durationSeconds = HardMaxSuspendSeconds,
        bool isDryRun = false)
    {
        int clampedSeconds = Math.Clamp(durationSeconds, 1, HardMaxSuspendSeconds);
        var now = DateTimeOffset.UtcNow;
        var deadline = now.AddSeconds(clampedSeconds);
        var records = new List<ActionRecord>();

        foreach (var hog in selectedHogs)
        {
            // Never suspend protected processes or the foreground app
            if (!_safetyPolicy.CanThrottle(hog))
                continue;

            string reason = $"User-approved Rescue ({clampedSeconds}s max): {hangContextReason}";

            if (isDryRun)
            {
                var dryRec = new ActionRecord(
                    Id: Guid.NewGuid(),
                    TimestampUtc: now,
                    Kind: ActionKind.RescueSuspend,
                    IsDryRun: true,
                    Pid: hog.Identity.Pid,
                    ProcessStartTimeUtcTicks: hog.Identity.StartTimeUtcTicks,
                    ProcessName: hog.DisplayName,
                    Summary: $"[Dry-Run] Would suspend {hog.DisplayName} (PID {hog.Identity.Pid}) for {clampedSeconds}s",
                    Reason: reason,
                    BeforeState: "Running",
                    AfterState: $"Suspended ({clampedSeconds}s max)",
                    Succeeded: true);
                records.Add(dryRec);
                _history?.Append(dryRec);
                continue;
            }

            if (!_mutator.TryCaptureBaseline(hog.Identity.Pid, hog.Identity.StartTimeUtcTicks, out var baseline, out var capErr))
                continue;

            // Write-ahead journal BEFORE suspending so Watchdog can ALWAYS resume even if Engine is force-killed!
            _journal.WriteAheadPrepare(hog.Identity, baseline, e =>
            {
                e.IsSuspended = true;
                e.SuspendedAtUtc = now;
                e.ResumeDeadlineUtc = deadline;
                e.LastReason = reason;
            });

            bool ok = _mutator.TrySuspendProcess(hog.Identity.Pid, hog.Identity.StartTimeUtcTicks, out var err);
            if (!ok)
            {
                // Revert suspension flag immediately if NtSuspendProcess failed
                _journal.UpdateExistingEntry(hog.Identity.Pid, hog.Identity.StartTimeUtcTicks, e =>
                {
                    e.IsSuspended = false;
                    e.ResumeDeadlineUtc = null;
                });
            }

            var rec = new ActionRecord(
                Id: Guid.NewGuid(),
                TimestampUtc: now,
                Kind: ActionKind.RescueSuspend,
                IsDryRun: false,
                Pid: hog.Identity.Pid,
                ProcessStartTimeUtcTicks: hog.Identity.StartTimeUtcTicks,
                ProcessName: hog.DisplayName,
                Summary: ok
                    ? $"Rescue suspended {hog.DisplayName} (PID {hog.Identity.Pid}) for {clampedSeconds}s (auto-resumes at {deadline.ToLocalTime():HH:mm:ss})"
                    : $"Rescue suspend failed for {hog.DisplayName} (PID {hog.Identity.Pid}): {err}",
                Reason: reason,
                BeforeState: "Running",
                AfterState: ok ? $"Suspended ({clampedSeconds}s max)" : "Running",
                Succeeded: ok,
                ErrorMessage: err);

            records.Add(rec);
            _history?.Append(rec);
        }

        return records;
    }

    public IReadOnlyList<ActionRecord> ResumeAllSuspendedNow(string reason = "User clicked Resume Now")
    {
        var entries = _journal.GetEntries().Where(e => e.IsSuspended).ToList();
        var records = new List<ActionRecord>(entries.Count);
        var now = DateTimeOffset.UtcNow;

        foreach (var entry in entries)
        {
            bool ok = _mutator.TryResumeProcess(entry.Pid, entry.StartTimeUtcTicks, out var err);
            _journal.UpdateExistingEntry(entry.Pid, entry.StartTimeUtcTicks, e =>
            {
                e.IsSuspended = false;
                e.ResumeDeadlineUtc = null;
                e.LastReason = reason;
            });

            if (entry.CurrentThrottleStage == MitigationStage.None &&
                !entry.IsForegroundBoosted &&
                !entry.IsHeadroomLimited)
            {
                _journal.RemoveEntry(entry.Pid, entry.StartTimeUtcTicks);
            }

            var rec = new ActionRecord(
                Id: Guid.NewGuid(),
                TimestampUtc: now,
                Kind: ActionKind.RescueResume,
                IsDryRun: false,
                Pid: entry.Pid,
                ProcessStartTimeUtcTicks: entry.StartTimeUtcTicks,
                ProcessName: entry.ProcessName,
                Summary: ok
                    ? $"Resumed {entry.ProcessName} (PID {entry.Pid})"
                    : $"Resume ended for {entry.ProcessName} (PID {entry.Pid}): {err}",
                Reason: reason,
                BeforeState: "Suspended",
                AfterState: "Running",
                Succeeded: true);

            records.Add(rec);
            _history?.Append(rec);
        }

        return records;
    }

    public (int SuspendedCount, double MaxRemainingSeconds) GetActiveRescueStatus()
    {
        var now = DateTimeOffset.UtcNow;
        var suspended = _journal.GetEntries().Where(e => e.IsSuspended).ToList();
        if (suspended.Count == 0)
            return (0, 0.0);

        double maxRem = 0.0;
        foreach (var s in suspended)
        {
            if (s.ResumeDeadlineUtc.HasValue)
            {
                double rem = (s.ResumeDeadlineUtc.Value - now).TotalSeconds;
                if (rem > maxRem) maxRem = rem;
            }
        }
        return (suspended.Count, Math.Max(0.0, maxRem));
    }
}
