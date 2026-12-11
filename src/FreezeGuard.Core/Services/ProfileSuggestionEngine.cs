using FreezeGuard.Core.Configuration;
using FreezeGuard.Core.Contracts;

namespace FreezeGuard.Core.Services;

/// <summary>
/// Inspects recent incident history and suggests helpful per-app profiles
/// (e.g., Restrain repeat background CPU hogs, Ignore apps the user frequently undoes).
/// </summary>
public static class ProfileSuggestionEngine
{
    public static IReadOnlyList<ProfileSuggestion> Analyze(
        IReadOnlyList<ActionRecord> history,
        GuardConfig config,
        int minThrottleEvents = 3,
        int minUndoEvents = 2)
    {
        var suggestions = new List<ProfileSuggestion>();
        var cutoff = DateTimeOffset.UtcNow.AddDays(-7);

        var recent = history.Where(r => r.TimestampUtc >= cutoff && r.Pid > 0 && !string.IsNullOrWhiteSpace(r.ProcessName)).ToList();

        // 1. If user undid actions on an app repeatedly -> suggest Ignore
        var undoGroups = recent
            .Where(r => r.Kind == ActionKind.UserUndo)
            .GroupBy(r => NormalizeDisplayName(r.ProcessName), StringComparer.OrdinalIgnoreCase);

        foreach (var g in undoGroups)
        {
            int count = g.Count();
            if (count < minUndoEvents) continue;

            if (config.GetProfileForProcess(g.Key) == AppProfileMode.Ignore)
                continue;

            suggestions.Add(new ProfileSuggestion(
                AppName: g.Key,
                Suggested: AppProfileMode.Ignore,
                EventCount: count,
                Reason: $"You undid actions on {g.Key} {count} times this week. Set profile to Ignore so FreezeGuard leaves it untouched?"));
        }

        // 2. If an app repeatedly triggered Stage 1/2/3 throttling -> suggest Restrain
        var throttleGroups = recent
            .Where(r => r.Kind is ActionKind.ThrottleStage1 or ActionKind.ThrottleStage2 or ActionKind.ThrottleStage3)
            .GroupBy(r => NormalizeDisplayName(r.ProcessName), StringComparer.OrdinalIgnoreCase);

        foreach (var g in throttleGroups)
        {
            int count = g.Count();
            if (count < minThrottleEvents) continue;

            var existing = config.GetProfileForProcess(g.Key);
            if (existing is AppProfileMode.Restrain or AppProfileMode.Ignore or AppProfileMode.Boost)
                continue;

            if (suggestions.Any(s => string.Equals(s.AppName, g.Key, StringComparison.OrdinalIgnoreCase)))
                continue;

            suggestions.Add(new ProfileSuggestion(
                AppName: g.Key,
                Suggested: AppProfileMode.Restrain,
                EventCount: count,
                Reason: $"{g.Key} triggered {count} CPU/RAM alerts in the last 7 days. Set profile to Restrain so FreezeGuard reacts sooner?"));
        }

        return suggestions
            .OrderByDescending(s => s.EventCount)
            .Take(5)
            .ToList();
    }

    private static string NormalizeDisplayName(string raw)
    {
        // Strip simulator tag if formatted as "FreezeGuard.exe [CpuBomb]"
        int tagStart = raw.IndexOf('[');
        if (tagStart >= 0)
        {
            int tagEnd = raw.IndexOf(']', tagStart);
            if (tagEnd > tagStart + 1)
                return raw[(tagStart + 1)..tagEnd].Trim();
        }
        return GuardConfig.NormalizeAppName(raw);
    }
}
