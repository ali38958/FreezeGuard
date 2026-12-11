namespace FreezeGuard.Core.Contracts;

public enum GuardEngineState
{
    Calm = 0,
    Alerted = 1,
    Paused = 2
}

public enum AppProfileMode
{
    Normal = 0,
    Boost = 1,
    Restrain = 2,
    Ignore = 3
}

public enum GlobalGuardMode
{
    Light = 0,
    Balanced = 1,
    Aggressive = 2
}

public enum ProcessRoleState
{
    Normal = 0,
    Foreground = 1,
    ForegroundBoosted = 2,
    Protected = 3,
    Ignored = 4,
    ThrottledStage1 = 5,
    ThrottledStage2 = 6,
    ThrottledStage3 = 7,
    HeadroomLimited = 8,
    SuspendedRescue = 9
}

public sealed record ProcessIdentity(
    int Pid,
    long StartTimeUtcTicks,
    string Name,
    string ExecutablePath)
{
    public string UniqueKey => $"{Pid}:{StartTimeUtcTicks}";
}

public sealed record ProcessSample(
    ProcessIdentity Identity,
    double CpuPercent,
    long WorkingSetBytes,
    long PrivateBytes,
    uint PageFaultDelta,
    ulong IoBytesDelta,
    ulong IoOpsDelta,
    uint SessionId,
    bool IsForeground,
    bool IsProtected,
    string? ProtectionReason,
    AppProfileMode Profile,
    ProcessRoleState RoleState,
    string? ToolTag = null)
{
    public double WorkingSetMb => WorkingSetBytes / (1024.0 * 1024.0);
    public string DisplayName => string.IsNullOrWhiteSpace(ToolTag)
        ? Identity.Name
        : $"{Identity.Name} [{ToolTag}]";
}

public sealed record SystemSnapshot(
    DateTimeOffset TimestampUtc,
    double TotalCpuPercent,
    ulong TotalPhysicalRamBytes,
    ulong AvailablePhysicalRamBytes,
    double AvailableRamPercent,
    double SchedulerOvershootMs,
    int ForegroundPid,
    string ForegroundAppName,
    double ForegroundCpuPercent,
    GuardEngineState EngineState,
    int CurrentPollIntervalMs,
    IReadOnlyList<ProcessSample> Processes)
{
    public double TotalRamGb => TotalPhysicalRamBytes / (1024.0 * 1024.0 * 1024.0);
    public double AvailableRamGb => AvailablePhysicalRamBytes / (1024.0 * 1024.0 * 1024.0);
    public double AvailableRamMb => AvailablePhysicalRamBytes / (1024.0 * 1024.0);
}
