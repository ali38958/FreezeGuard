namespace FreezeGuard.Core.Contracts;

public enum HangCategory
{
    Busy = 0,
    WaitingOnDisk = 1,
    LowMemory = 2,
    PossibleDeadlock = 3,
    Unknown = 4
}

public static class HangCategoryExtensions
{
    public static string ToDisplayLabel(this HangCategory category) => category switch
    {
        HangCategory.Busy => "Busy",
        HangCategory.WaitingOnDisk => "Waiting on disk",
        HangCategory.LowMemory => "Low memory",
        HangCategory.PossibleDeadlock => "Possible deadlock",
        _ => "Unknown"
    };
}

public sealed record WaitChainNodeRecord(
    int Index,
    string ObjectType,
    string ObjectName,
    uint ProcessId,
    uint ThreadId,
    string WaitStatus,
    uint WaitTimeMs,
    int ContextSwitches);

public sealed record HangDiagnosis(
    DateTimeOffset DetectedAtUtc,
    long WindowHandle,
    string WindowTitle,
    int Pid,
    long ProcessStartTimeUtcTicks,
    string ProcessName,
    uint UiThreadId,
    HangCategory Category,
    bool IsWaitChainCycle,
    double ProcessCpuPercent,
    double SystemCpuPercent,
    double AvailableRamPercent,
    ulong IoBytesPerSec,
    uint PageFaultsPerSec,
    string HeadlineSummary,
    IReadOnlyList<string> EvidenceLines,
    IReadOnlyList<WaitChainNodeRecord> WaitChainNodes)
{
    public string CategoryLabel => Category.ToDisplayLabel();
}
