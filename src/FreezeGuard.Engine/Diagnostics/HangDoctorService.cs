using System.Runtime.InteropServices;
using FreezeGuard.Core.Configuration;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Core.Storage;
using FreezeGuard.Engine.Native;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace FreezeGuard.Engine.Diagnostics;

/// <summary>
/// Member 3: Detects "Not Responding" desktop windows via IsHungAppWindow, analyzes their UI &amp; worker threads
/// via Windows Wait Chain Traversal, and classifies each hang into:
/// Busy | Waiting on disk | Low memory | Possible deadlock | Unknown — with full transparent evidence.
/// </summary>
public sealed unsafe class HangDoctorService
{
    private sealed record HungWindowCandidate(long HwndValue, string Title, int Pid, uint UiThreadId);

    private readonly int _selfEnginePid;
    private readonly WaitChainAnalyzer _wctAnalyzer;
    private readonly IncidentHistoryStore? _history;
    private readonly Dictionary<long, (HangCategory Category, DateTimeOffset LastLoggedUtc)> _loggedEpisodes = [];

    public HangDoctorService(
        int selfEnginePid,
        WaitChainAnalyzer? wctAnalyzer = null,
        IncidentHistoryStore? history = null)
    {
        _selfEnginePid = selfEnginePid;
        _wctAnalyzer = wctAnalyzer ?? new WaitChainAnalyzer();
        _history = history;
    }

    public IReadOnlyList<HangDiagnosis> ScanHungWindows(
        SystemSnapshot snapshot,
        GuardThresholds thresholds)
    {
        var candidates = DiscoverHungTopLevelWindows();
        if (candidates.Count == 0)
        {
            _loggedEpisodes.Clear();
            return [];
        }

        double sampleSec = Math.Max(0.25, snapshot.CurrentPollIntervalMs / 1000.0);
        var procByPid = new Dictionary<int, ProcessSample>();
        foreach (var p in snapshot.Processes)
            procByPid[p.Identity.Pid] = p;

        var diagnoses = new List<HangDiagnosis>(candidates.Count);
        var activeHwnds = new HashSet<long>();

        foreach (var cand in candidates)
        {
            activeHwnds.Add(cand.HwndValue);
            procByPid.TryGetValue(cand.Pid, out var procSample);

            var wct = _wctAnalyzer.InspectProcessWithPrimaryThread(cand.Pid, cand.UiThreadId);
            var diag = ClassifyHang(
                detectedAtUtc: snapshot.TimestampUtc,
                windowHandle: cand.HwndValue,
                windowTitle: cand.Title,
                pid: cand.Pid,
                uiThreadId: cand.UiThreadId,
                procSample: procSample,
                snapshot: snapshot,
                thresholds: thresholds,
                sampleWindowSeconds: sampleSec,
                wct: wct);

            diagnoses.Add(diag);
            RecordEpisodeIfNew(diag);
        }

        // Clean up recovered windows from episode deduplication cache
        var recovered = _loggedEpisodes.Keys.Where(h => !activeHwnds.Contains(h)).ToList();
        foreach (var h in recovered)
            _loggedEpisodes.Remove(h);

        return diagnoses;
    }

    public static HangDiagnosis ClassifyHang(
        DateTimeOffset detectedAtUtc,
        long windowHandle,
        string windowTitle,
        int pid,
        uint uiThreadId,
        ProcessSample? procSample,
        SystemSnapshot snapshot,
        GuardThresholds thresholds,
        double sampleWindowSeconds,
        ThreadWaitChainResult wct)
    {
        string procName = procSample?.DisplayName ?? $"PID {pid}";
        long startTicks = procSample?.Identity.StartTimeUtcTicks ?? 0;
        double procCpu = procSample?.CpuPercent ?? 0.0;
        ulong ioBytesPerSec = procSample is not null
            ? (ulong)(procSample.IoBytesDelta / Math.Max(0.25, sampleWindowSeconds))
            : 0UL;
        ulong ioOpsPerSec = procSample is not null
            ? (ulong)(procSample.IoOpsDelta / Math.Max(0.25, sampleWindowSeconds))
            : 0UL;
        uint faultsPerSec = procSample is not null
            ? (uint)(procSample.PageFaultDelta / Math.Max(0.25, sampleWindowSeconds))
            : 0U;

        double oneCoreCpuPct = Math.Max(3.0, 80.0 / Math.Max(1, Environment.ProcessorCount));
        var firstNode = wct.Nodes.FirstOrDefault();
        bool uiThreadRunning = string.Equals(firstNode?.WaitStatus, "Running", StringComparison.OrdinalIgnoreCase);
        bool hasSmbOrSocketIoNode = wct.Nodes.Any(n => n.ObjectType is "SmbFileIO" or "SocketIO");
        bool hasLockWaitWithoutCycle = !wct.IsCycle && wct.Nodes.Count > 1;

        HangCategory category;
        string headline;

        // Priority 1: Definitive WCT cycle -> Possible deadlock
        if (wct.IsCycle)
        {
            category = HangCategory.PossibleDeadlock;
            headline = $"Circular wait chain detected across synchronization primitives on {procName}.";
        }
        // Priority 2: Low memory + paging pressure -> Low memory
        else if (snapshot.AvailableRamPercent < thresholds.MinAvailableRamPercent &&
                 (faultsPerSec >= 100 || snapshot.AvailableRamPercent < 10.0))
        {
            category = HangCategory.LowMemory;
            headline = $"System memory critically low ({snapshot.AvailableRamPercent:F1}% free) with paging stalls ({faultsPerSec} faults/s).";
        }
        // Priority 3: Active synchronous disk/file I/O while UI message pump is blocked -> Waiting on disk
        else if (!uiThreadRunning && (ioBytesPerSec >= 16 * 1024 || ioOpsPerSec >= 8 || hasSmbOrSocketIoNode))
        {
            category = HangCategory.WaitingOnDisk;
            headline = $"UI thread blocked while performing synchronous I/O ({ioBytesPerSec / 1024.0:F1} KB/s, {ioOpsPerSec} IOPS).";
        }
        // Priority 4: CPU-bound UI thread loop OR severe system CPU ready-queue starvation -> Busy
        else if (procCpu >= oneCoreCpuPct ||
                 (uiThreadRunning && procCpu >= oneCoreCpuPct * 0.5) ||
                 snapshot.TotalCpuPercent > thresholds.CpuAlertPercent ||
                 snapshot.SchedulerOvershootMs > thresholds.MaxOvershootMs)
        {
            category = HangCategory.Busy;
            headline = procCpu >= oneCoreCpuPct
                ? $"UI thread is CPU-bound ({procName} consuming {procCpu:F1}% total CPU; 1 full core ~ {100.0 / Environment.ProcessorCount:F1}%)."
                : $"UI thread starved by system-wide CPU contention (System CPU {snapshot.TotalCpuPercent:F1}%, Overshoot {snapshot.SchedulerOvershootMs:F1} ms).";
        }
        // Priority 5: Non-cyclic lock wait where two threads may be deadlocked on unnamed/custom handles or unknown stall
        else
        {
            category = HangCategory.Unknown;
            headline = hasLockWaitWithoutCycle
                ? $"UI thread blocked on non-cyclic synchronization wait ({wct.Nodes.Count} WCT nodes)."
                : "Window unresponsive (>5s without pumping Win32 messages); no deadlock cycle, disk I/O, or CPU spike observed.";
        }

        var evidence = new List<string>(6)
        {
            $"Classification: {category.ToDisplayLabel()} — {headline}",
            $"WCT Chain: {WaitChainAnalyzer.FormatWaitChainArrowGraph(wct.Nodes, wct.IsCycle)}",
            $"Process Metrics: CPU = {procCpu:F1}% | Working Set = {(procSample?.WorkingSetMb ?? 0):F1} MB | Page Faults = {faultsPerSec}/s",
            $"Process I/O Rate: {ioBytesPerSec / 1024.0:F1} KB/s ({ioOpsPerSec} IOPS)",
            $"System Pressure: Total CPU = {snapshot.TotalCpuPercent:F1}% | Avail RAM = {snapshot.AvailableRamPercent:F1}% ({snapshot.AvailableRamMb:F0} MB) | Probe Overshoot = {snapshot.SchedulerOvershootMs:F1} ms"
        };

        return new HangDiagnosis(
            DetectedAtUtc: detectedAtUtc,
            WindowHandle: windowHandle,
            WindowTitle: string.IsNullOrWhiteSpace(windowTitle) ? $"{procName} (Untitled Window)" : windowTitle,
            Pid: pid,
            ProcessStartTimeUtcTicks: startTicks,
            ProcessName: procName,
            UiThreadId: uiThreadId,
            Category: category,
            IsWaitChainCycle: wct.IsCycle,
            ProcessCpuPercent: procCpu,
            SystemCpuPercent: snapshot.TotalCpuPercent,
            AvailableRamPercent: snapshot.AvailableRamPercent,
            IoBytesPerSec: ioBytesPerSec,
            PageFaultsPerSec: faultsPerSec,
            HeadlineSummary: headline,
            EvidenceLines: evidence,
            WaitChainNodes: wct.Nodes);
    }

    private List<HungWindowCandidate> DiscoverHungTopLevelWindows()
    {
        var list = new List<HungWindowCandidate>();
        var gch = GCHandle.Alloc((this, list));
        try
        {
            PInvoke.EnumWindows(EnumTopWindowCallback, new LPARAM(GCHandle.ToIntPtr(gch)));
        }
        finally
        {
            gch.Free();
        }
        return list;
    }

    private static BOOL EnumTopWindowCallback(HWND hwnd, LPARAM lParam)
    {
        if (lParam.Value == 0 || hwnd.IsNull)
            return true;

        if (!PInvoke.IsWindowVisible(hwnd))
            return true;

        if (Win32Helpers.IsWindowCloaked(hwnd))
            return true;

        if (!PInvoke.IsHungAppWindow(hwnd))
            return true;

        var gch = GCHandle.FromIntPtr(lParam.Value);
        if (gch.Target is (HangDoctorService svc, List<HungWindowCandidate> results))
        {
            uint pid = 0;
            uint tid = PInvoke.GetWindowThreadProcessId(hwnd, &pid);
            if (pid > 4 && (int)pid != svc._selfEnginePid && tid != 0)
            {
                string title = Win32Helpers.GetWindowTitle(hwnd);
                results.Add(new HungWindowCandidate((nint)hwnd.Value, title, (int)pid, tid));
            }
        }

        return true;
    }

    private void RecordEpisodeIfNew(HangDiagnosis diag)
    {
        if (_history is null)
            return;

        if (_loggedEpisodes.TryGetValue(diag.WindowHandle, out var prev) &&
            prev.Category == diag.Category &&
            (diag.DetectedAtUtc - prev.LastLoggedUtc) < TimeSpan.FromSeconds(30))
        {
            return;
        }

        _loggedEpisodes[diag.WindowHandle] = (diag.Category, diag.DetectedAtUtc);
        _history.Append(new ActionRecord(
            Id: Guid.NewGuid(),
            TimestampUtc: diag.DetectedAtUtc,
            Kind: ActionKind.HangDetected,
            IsDryRun: false,
            Pid: diag.Pid,
            ProcessStartTimeUtcTicks: diag.ProcessStartTimeUtcTicks,
            ProcessName: diag.ProcessName,
            Summary: $"Hang Doctor diagnosed \"{diag.WindowTitle}\" (PID {diag.Pid}) as [{diag.CategoryLabel}]",
            Reason: diag.HeadlineSummary,
            BeforeState: "Not Responding",
            AfterState: $"Diagnosed: {diag.CategoryLabel}",
            Succeeded: true));
    }
}
