using FreezeGuard.Core.Contracts;
using FreezeGuard.Core.Storage;

namespace FreezeGuard.Engine.Mitigation;

/// <summary>
/// Member 2: Restores all journaled process modifications idempotently.
/// Shared across: 15s calm restore, manual Restore All, normal Exit, --restore CLI,
/// --watchdog crash recovery, and Engine startup recovery.
/// </summary>
public sealed class JournalRestorer
{
    private readonly WriteAheadJournal _journal;
    private readonly IProcessMutator _mutator;
    private readonly IncidentHistoryStore? _history;

    public JournalRestorer(
        WriteAheadJournal journal,
        IProcessMutator mutator,
        IncidentHistoryStore? history = null)
    {
        _journal = journal;
        _mutator = mutator;
        _history = history;
    }

    public IReadOnlyList<ActionRecord> RestoreAll(string reason, ActionKind kind = ActionKind.RestoreAll)
    {
        var entries = _journal.GetEntries();
        if (entries.Count == 0)
            return [];

        var results = new List<ActionRecord>(entries.Count);
        var failedToKeep = new List<JournalEntry>();

        foreach (var entry in entries)
        {
            var outcome = _mutator.RestoreProcess(entry);
            if (outcome.Disposition == RestoreDisposition.Failed)
            {
                failedToKeep.Add(entry);
            }

            var rec = new ActionRecord(
                Id: Guid.NewGuid(),
                TimestampUtc: DateTimeOffset.UtcNow,
                Kind: kind,
                IsDryRun: false,
                Pid: entry.Pid,
                ProcessStartTimeUtcTicks: entry.StartTimeUtcTicks,
                ProcessName: entry.ProcessName,
                Summary: outcome.Summary,
                Reason: reason,
                BeforeState: DescribeModifiedEntry(entry),
                AfterState: outcome.Disposition == RestoreDisposition.Restored
                    ? $"Baseline ({Win32ProcessMutator.FormatPriority(entry.Baseline.OriginalPriorityClass)}, Affinity=0x{entry.Baseline.OriginalAffinityMask:X})"
                    : outcome.Disposition.ToString(),
                Succeeded: outcome.Disposition != RestoreDisposition.Failed,
                ErrorMessage: outcome.ErrorMessage);

            results.Add(rec);
            _history?.Append(rec);
        }

        _journal.ReplaceRemainingEntries(failedToKeep);
        return results;
    }

    public ActionRecord? RestoreSingle(int pid, long startTimeUtcTicks, string reason, ActionKind kind = ActionKind.RestoreProcess)
    {
        if (!_journal.TryGetEntry(pid, startTimeUtcTicks, out var entry) || entry is null)
            return null;

        var outcome = _mutator.RestoreProcess(entry);
        if (outcome.Disposition != RestoreDisposition.Failed)
        {
            _journal.RemoveEntry(pid, startTimeUtcTicks);
        }

        var rec = new ActionRecord(
            Id: Guid.NewGuid(),
            TimestampUtc: DateTimeOffset.UtcNow,
            Kind: kind,
            IsDryRun: false,
            Pid: entry.Pid,
            ProcessStartTimeUtcTicks: entry.StartTimeUtcTicks,
            ProcessName: entry.ProcessName,
            Summary: outcome.Summary,
            Reason: reason,
            BeforeState: DescribeModifiedEntry(entry),
            AfterState: outcome.Disposition == RestoreDisposition.Restored
                ? $"Baseline ({Win32ProcessMutator.FormatPriority(entry.Baseline.OriginalPriorityClass)})"
                : outcome.Disposition.ToString(),
            Succeeded: outcome.Disposition != RestoreDisposition.Failed,
            ErrorMessage: outcome.ErrorMessage);

        _history?.Append(rec);
        return rec;
    }

    /// <summary>
    /// Checks for any Rescue-suspended processes whose 30s deadline has expired and resumes them immediately.
    /// Called both by the Engine loop AND by the Watchdog loop!
    /// </summary>
    public IReadOnlyList<ActionRecord> ResumeExpiredSuspensions(DateTimeOffset nowUtc)
    {
        var entries = _journal.GetEntries();
        var resumed = new List<ActionRecord>();

        foreach (var entry in entries)
        {
            if (!entry.IsSuspended || !entry.ResumeDeadlineUtc.HasValue || nowUtc < entry.ResumeDeadlineUtc.Value)
                continue;

            bool ok = _mutator.TryResumeProcess(entry.Pid, entry.StartTimeUtcTicks, out var err);
            _journal.UpdateExistingEntry(entry.Pid, entry.StartTimeUtcTicks, e =>
            {
                e.IsSuspended = false;
                e.ResumeDeadlineUtc = null;
                e.LastReason = "30s Rescue auto-resume completed";
            });

            // If entry had no other active throttle stages/boosts, clean up the entry entirely
            if (entry.CurrentThrottleStage == MitigationStage.None &&
                !entry.IsForegroundBoosted &&
                !entry.IsHeadroomLimited)
            {
                _journal.RemoveEntry(entry.Pid, entry.StartTimeUtcTicks);
            }

            var rec = new ActionRecord(
                Id: Guid.NewGuid(),
                TimestampUtc: nowUtc,
                Kind: ActionKind.RescueResume,
                IsDryRun: false,
                Pid: entry.Pid,
                ProcessStartTimeUtcTicks: entry.StartTimeUtcTicks,
                ProcessName: entry.ProcessName,
                Summary: ok
                    ? $"Auto-resumed {entry.ProcessName} (PID {entry.Pid}) after Rescue window"
                    : $"Auto-resume skipped/ended for {entry.ProcessName} (PID {entry.Pid}): {err}",
                Reason: "Rescue 30 s maximum suspension limit reached",
                BeforeState: "Suspended",
                AfterState: "Running",
                Succeeded: true);

            resumed.Add(rec);
            _history?.Append(rec);
        }

        return resumed;
    }

    private static string DescribeModifiedEntry(JournalEntry e)
    {
        var parts = new List<string>();
        if (e.IsSuspended) parts.Add("Suspended");
        if (e.CurrentThrottleStage != MitigationStage.None) parts.Add(e.CurrentThrottleStage.ToString());
        if (e.IsForegroundBoosted) parts.Add("ForegroundBoosted");
        if (e.IsHeadroomLimited) parts.Add("HeadroomLimited");
        return parts.Count > 0 ? string.Join("+", parts) : "Modified";
    }
}
