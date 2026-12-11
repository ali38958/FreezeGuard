using System.Text;
using FreezeGuard.Core.Contracts;

namespace FreezeGuard.Core.Services;

/// <summary>
/// Translates low-level Win32 Wait Chain Traversal &amp; process metrics from HangDiagnosis
/// into clear plain-English guidance and recommended user actions.
/// </summary>
public static class HangAdvisor
{
    public static HangAdvice Explain(HangDiagnosis diag) => diag.Category switch
    {
        HangCategory.WaitingOnDisk => new HangAdvice(
            Headline: "Waiting on disk — likely to recover once the I/O queue clears.",
            Detail: $"{diag.ProcessName} is blocked performing synchronous disk/file operations ({diag.IoBytesPerSec / 1024.0:F1} KB/s). Pausing heavy background hogs with Rescue can free disk bandwidth, or wait a moment for the write to flush.",
            Recommended: HangRecommendedAction.WaitAndWatch),

        HangCategory.PossibleDeadlock => new HangAdvice(
            Headline: "Circular wait detected — two or more threads are waiting on each other.",
            Detail: $"Windows Wait Chain Traversal confirmed a deadlock cycle on {diag.ProcessName}. Throttling background apps will not break an internal lock cycle; copy the diagnostic report for debugging or restart this app after saving any open work elsewhere.",
            Recommended: HangRecommendedAction.CloseOrRestartApp),

        HangCategory.LowMemory => new HangAdvice(
            Headline: "Low memory paging stall — Windows is thrashing the pagefile.",
            Detail: $"Only {diag.AvailableRamPercent:F1}% physical RAM is free while {diag.ProcessName} took {diag.PageFaultsPerSec} page faults/s. Use Rescue to temporarily pause large background RAM hogs and give this app breathing room.",
            Recommended: HangRecommendedAction.FreeMemory),

        HangCategory.Busy => new HangAdvice(
            Headline: diag.SystemCpuPercent > 80.0
                ? "CPU contention — system load is starving the UI thread."
                : "UI thread is busy running heavy work on the main thread.",
            Detail: diag.SystemCpuPercent > 80.0
                ? $"Total CPU is at {diag.SystemCpuPercent:F1}% (overshoot {diag.SystemCpuPercent:F0}% load). Use Rescue to suspend background CPU hogs for up to 30 seconds so the UI can catch up."
                : $"{diag.ProcessName} is consuming {diag.ProcessCpuPercent:F1}% CPU on its own UI thread. It should respond once its current loop finishes; Rescue helps only if other background apps are competing for cores.",
            Recommended: diag.SystemCpuPercent > 80.0
                ? HangRecommendedAction.TryRescue
                : HangRecommendedAction.WaitAndWatch),

        _ => new HangAdvice(
            Headline: "Unresponsive window — waiting on an external signal or hidden lock.",
            Detail: $"{diag.ProcessName} has not pumped window messages for >5 seconds without a clear CPU spike, disk burst, or WCT cycle. Wait briefly, or copy the WCT trace below.",
            Recommended: HangRecommendedAction.WaitAndWatch)
    };

    public static string BuildDiagnosticReportText(HangDiagnosis diag)
    {
        var advice = Explain(diag);
        var sb = new StringBuilder();
        sb.AppendLine($"FreezeGuard Hang Doctor Report — {diag.DetectedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Window:    {diag.WindowTitle} (HWND 0x{diag.WindowHandle:X})");
        sb.AppendLine($"Process:   {diag.ProcessName} (PID {diag.Pid}, UI TID {diag.UiThreadId})");
        sb.AppendLine($"Category:  {diag.CategoryLabel}");
        sb.AppendLine($"Advice:    {advice.Headline}");
        sb.AppendLine($"Details:   {advice.Detail}");
        sb.AppendLine();
        sb.AppendLine("OS Evidence:");
        foreach (var line in diag.EvidenceLines)
            sb.AppendLine($"  - {line}");

        if (diag.WaitChainNodes.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Wait Chain Traversal Nodes:");
            foreach (var n in diag.WaitChainNodes)
                sb.AppendLine($"  [{n.Index}] {n.ObjectType} | {n.ObjectName} | Status={n.WaitStatus} | WaitMs={n.WaitTimeMs}");
        }

        return sb.ToString();
    }
}
