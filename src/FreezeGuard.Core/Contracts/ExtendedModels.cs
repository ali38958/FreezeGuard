using FreezeGuard.Core.Configuration;

namespace FreezeGuard.Core.Contracts;

public enum ContextMode
{
    Work = 0,
    Gaming = 1,
    Presentation = 2,
    BatterySaver = 3
}

/// <summary>What Windows says the user is doing right now (fullscreen game, presentation, battery saver, idle...).</summary>
public sealed record SystemContextSnapshot(
    ContextMode Mode,
    bool IsQuiet,
    int NotificationState,
    bool BatterySaver,
    bool OnBattery,
    double IdleSeconds)
{
    public static SystemContextSnapshot Default { get; } = new(ContextMode.Work, false, 5, false, false, 0);

    public string Label => Mode switch
    {
        ContextMode.Gaming => "Gaming",
        ContextMode.Presentation => "Presentation",
        ContextMode.BatterySaver => "Battery saver",
        _ => "Work"
    };
}

public enum LearningState
{
    Off = 0,
    Learning = 1,
    ReadyForDecision = 2
}

public sealed record LearningStatus(LearningState State, TimeSpan Remaining, int SimulatedActions, int TotalHours);

public enum ToastKind
{
    Mitigation = 0,
    Hang = 1,
    Headroom = 2,
    Learning = 3,
    Info = 4
}

public sealed record ToastRequest(
    ToastKind Kind,
    string Title,
    string Body,
    int Pid,
    long ProcessStartTimeUtcTicks,
    string ProcessName,
    bool IsCritical);

public sealed record IncidentEpisode(
    Guid Id,
    DateTimeOffset StartUtc,
    DateTimeOffset? EndUtc,
    string Trigger,
    double PeakCpuPercent,
    double PeakOvershootMs,
    double MinAvailableRamPercent,
    int MitigationsApplied,
    int MitigationsSimulated,
    double? TimeToReliefSeconds,
    double PostReliefAvgOvershootMs,
    bool Resolved)
{
    public double DurationSeconds => EndUtc.HasValue ? Math.Max(0, (EndUtc.Value - StartUtc).TotalSeconds) : 0;
    public bool WasLive => MitigationsApplied > 0;
}

public sealed record ImpactSummary(
    int Incidents,
    int LiveIncidents,
    int SimulatedIncidents,
    double? MedianTimeToReliefSeconds,
    double? AvgPeakOvershootMs,
    double? AvgPostReliefOvershootMs,
    int MitigationsApplied,
    int MitigationsSimulated,
    int HangsDiagnosed,
    int Rescues,
    int WatchdogRecoveries,
    int UserUndos,
    double TotalAlertedSeconds,
    string Headline);

public sealed record ProfileSuggestion(string AppName, AppProfileMode Suggested, int EventCount, string Reason);

public enum HangRecommendedAction
{
    WaitAndWatch = 0,
    TryRescue = 1,
    CloseOrRestartApp = 2,
    FreeMemory = 3
}

public sealed record HangAdvice(string Headline, string Detail, HangRecommendedAction Recommended);
