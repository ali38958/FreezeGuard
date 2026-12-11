namespace FreezeGuard.Core.Contracts;

[Flags]
public enum AlertTriggerFlags
{
    None = 0,
    HighCpu = 1 << 0,
    LowMemory = 1 << 1,
    SchedulerOvershoot = 1 << 2,
    ForegroundCpuSaturation = 1 << 3
}

public sealed record PressureAlert(
    bool IsAlerted,
    AlertTriggerFlags ActiveTriggers,
    double SustainedSeconds,
    double CalmSeconds,
    string SummaryReason,
    bool HeadroomPromptEligible,
    ProcessSample? ForegroundSaturator);

public enum MitigationStage
{
    None = 0,
    Stage1_BelowNormalAndEcoQoS = 1,
    Stage2_LowMemoryPriority = 2,
    Stage3_LeaveOneCoreFree = 3
}

public enum ActionKind
{
    ThrottleStage1 = 0,
    ThrottleStage2 = 1,
    ThrottleStage3 = 2,
    ForegroundBoost = 3,
    ForegroundRestore = 4,
    HeadroomLimit = 5,
    RescueSuspend = 6,
    RescueResume = 7,
    RestoreProcess = 8,
    RestoreAll = 9,
    WatchdogRecovery = 10,
    HangDetected = 11,
    AlertStateChanged = 12,
    UserUndo = 13,
    ContextChanged = 14
}

public sealed record ActionRecord(
    Guid Id,
    DateTimeOffset TimestampUtc,
    ActionKind Kind,
    bool IsDryRun,
    int Pid,
    long ProcessStartTimeUtcTicks,
    string ProcessName,
    string Summary,
    string Reason,
    string BeforeState,
    string AfterState,
    bool Succeeded,
    string? ErrorMessage = null);

public sealed record JournalBaseline(
    uint OriginalPriorityClass,
    bool OriginalEcoQosEnabled,
    uint OriginalMemoryPriority,
    ulong OriginalAffinityMask,
    ulong OriginalMinWorkingSetBytes,
    ulong OriginalMaxWorkingSetBytes,
    uint OriginalWorkingSetFlags);

public sealed class JournalEntry
{
    public int Pid { get; set; }
    public long StartTimeUtcTicks { get; set; }
    public string ProcessName { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public DateTimeOffset FirstModifiedUtc { get; set; }
    public DateTimeOffset LastUpdatedUtc { get; set; }
    public JournalBaseline Baseline { get; set; } = new(0x00000020, false, 5, 0, 0, 0, 0);
    public MitigationStage CurrentThrottleStage { get; set; }
    public bool IsForegroundBoosted { get; set; }
    public bool IsHeadroomLimited { get; set; }
    public bool IsSuspended { get; set; }
    public DateTimeOffset? SuspendedAtUtc { get; set; }
    public DateTimeOffset? ResumeDeadlineUtc { get; set; }
    public string LastReason { get; set; } = string.Empty;

    public string UniqueKey => $"{Pid}:{StartTimeUtcTicks}";
}

public sealed class JournalDocument
{
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public int OwnerEnginePid { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<JournalEntry> Entries { get; set; } = [];
}
