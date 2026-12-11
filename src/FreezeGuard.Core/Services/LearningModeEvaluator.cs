using FreezeGuard.Core.Configuration;
using FreezeGuard.Core.Contracts;

namespace FreezeGuard.Core.Services;

/// <summary>
/// Evaluates first-run Learning Mode (simulate-only for N hours before asking the user to enable live protection).
/// Ensures FreezeGuard earns trust by showing what it would have done before altering any OS priority or affinity.
/// </summary>
public static class LearningModeEvaluator
{
    public static LearningStatus Evaluate(
        GuardConfig config,
        IReadOnlyList<ActionRecord> history,
        DateTimeOffset nowUtc)
    {
        if (!config.LearningModeEnabled)
        {
            return new LearningStatus(LearningState.Off, TimeSpan.Zero, 0, config.LearningModeHours);
        }

        var startedUtc = config.LearningStartedUtc ?? nowUtc;
        var window = TimeSpan.FromHours(Math.Clamp(config.LearningModeHours, 1, 24 * 14));
        var elapsed = nowUtc - startedUtc;
        var remaining = window - elapsed;

        int simulatedCount = history.Count(r =>
            r.IsDryRun &&
            r.TimestampUtc >= startedUtc &&
            r.Kind is ActionKind.ThrottleStage1 or ActionKind.ThrottleStage2 or ActionKind.ThrottleStage3 or ActionKind.ForegroundBoost);

        if (remaining <= TimeSpan.Zero)
        {
            return new LearningStatus(
                LearningState.ReadyForDecision,
                TimeSpan.Zero,
                simulatedCount,
                config.LearningModeHours);
        }

        return new LearningStatus(
            LearningState.Learning,
            remaining,
            simulatedCount,
            config.LearningModeHours);
    }

    public static string FormatStatusText(LearningStatus status) => status.State switch
    {
        LearningState.Learning =>
            $"Learning Mode ({FormatRemaining(status.Remaining)} left) — Simulating only; {status.SimulatedActions} action(s) previewed so far.",
        LearningState.ReadyForDecision =>
            $"Learning Period Complete ({status.TotalHours}h) — Previewed {status.SimulatedActions} mitigation(s). Ready to switch to Live Protection?",
        _ => "Live Protection Active"
    };

    private static string FormatRemaining(TimeSpan ts)
    {
        if (ts.TotalHours >= 1)
            return $"{(int)ts.TotalHours}h {ts.Minutes}m";
        return $"{Math.Max(1, (int)Math.Ceiling(ts.TotalMinutes))}m";
    }
}
