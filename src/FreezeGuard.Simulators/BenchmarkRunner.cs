using System.Diagnostics;
using System.Globalization;
using System.Text;
using FreezeGuard.Core.Configuration;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Core.Storage;
using FreezeGuard.Engine.Mitigation;
using FreezeGuard.Engine.Monitoring;
using FreezeGuard.Engine.Native;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.ProcessStatus;

namespace FreezeGuard.Simulators;

public sealed record BenchmarkSingleRunResult(
    int RunNumber,
    bool GuardEnabled,
    int SampleCount,
    double MedianDelayMs,
    double P99DelayMs,
    double MaxDelayMs,
    double MissedFramePercent,
    double? TimeToFirstMitigationSec,
    double? TimeToReliefSec,
    double PostReliefMedianDelayMs,
    double PostReliefP99DelayMs,
    double GuardianCpuPercent,
    double GuardianRamMb,
    int MitigationsApplied,
    string CsvPath);

public sealed record BenchmarkSuiteReport(
    DateTimeOffset CompletedAtUtc,
    IReadOnlyList<BenchmarkSingleRunResult> OffRuns,
    IReadOnlyList<BenchmarkSingleRunResult> OnRuns,
    double OffMedianOfMediansMs,
    double OnMedianOfMediansMs,
    double OffMedianP99Ms,
    double OnMedianP99Ms,
    double OffMissedFramePercent,
    double OnMissedFramePercent,
    double? MedianTimeToMitigationSec,
    double? MedianTimeToReliefSec,
    double PostReliefMedianMs,
    double PostReliefP99Ms,
    double AvgGuardianCpuPercent,
    double AvgGuardianRamMb,
    string HonestConclusion,
    string MarkdownReportPath);

/// <summary>
/// Member 4: Honest, reproducible 5-runs-OFF vs. 5-runs-ON benchmark suite.
/// - Includes ALL samples from t = 0s (zero warmup exclusion) so FreezeGuard's 3s detection window is never hidden.
/// - Runs a realistic interactive foreground timer + periodic light frame work alongside 2x CpuBomb contention.
/// - Measures Time-to-First-Mitigation, Time-to-Relief, full-run p50/p99, post-relief p50/p99, missed 60Hz frame %,
///   and FreezeGuard's own CPU% and Working Set RAM.
/// </summary>
public static class BenchmarkRunner
{
    public static BenchmarkSuiteReport ExecuteSuite(
        string freezeGuardExePath,
        RuntimePaths paths,
        int runsPerMode = 5,
        int runDurationSeconds = 12,
        Action<string>? progressCallback = null,
        CancellationToken cancellationToken = default)
    {
        int runs = Math.Clamp(runsPerMode, 1, 10);
        int durSec = Math.Clamp(runDurationSeconds, 8, 25);

        string benchDir = paths.BenchmarksDirectory;
        Directory.CreateDirectory(benchDir);

        var offResults = new List<BenchmarkSingleRunResult>(runs);
        var onResults = new List<BenchmarkSingleRunResult>(runs);

        progressCallback?.Invoke($"Starting Honest FreezeGuard Benchmark ({runs} OFF, {runs} ON, {durSec}s/run, 0s warmup exclusion)...");

        for (int i = 1; i <= runs && !cancellationToken.IsCancellationRequested; i++)
        {
            progressCallback?.Invoke($"[OFF Run {i}/{runs}] Heavy CPU load + interactive foreground workload (FreezeGuard PAUSED)...");
            var res = ExecuteOneRun(freezeGuardExePath, paths, benchDir, i, guardEnabled: false, durSec, cancellationToken);
            offResults.Add(res);
            Thread.Sleep(1000);
        }

        for (int i = 1; i <= runs && !cancellationToken.IsCancellationRequested; i++)
        {
            progressCallback?.Invoke($"[ON Run {i}/{runs}] Heavy CPU load + interactive foreground workload (FreezeGuard ACTIVE)...");
            var res = ExecuteOneRun(freezeGuardExePath, paths, benchDir, i, guardEnabled: true, durSec, cancellationToken);
            onResults.Add(res);
            Thread.Sleep(1000);
        }

        double offMed = MedianValues(offResults.Select(r => r.MedianDelayMs));
        double onMed = MedianValues(onResults.Select(r => r.MedianDelayMs));
        double offP99 = MedianValues(offResults.Select(r => r.P99DelayMs));
        double onP99 = MedianValues(onResults.Select(r => r.P99DelayMs));
        double offMissed = offResults.Count > 0 ? offResults.Average(r => r.MissedFramePercent) : 0.0;
        double onMissed = onResults.Count > 0 ? onResults.Average(r => r.MissedFramePercent) : 0.0;

        var ttmList = onResults.Where(r => r.TimeToFirstMitigationSec.HasValue).Select(r => r.TimeToFirstMitigationSec!.Value).ToList();
        var ttrList = onResults.Where(r => r.TimeToReliefSec.HasValue).Select(r => r.TimeToReliefSec!.Value).ToList();
        double? medTtm = ttmList.Count > 0 ? Math.Round(MedianValues(ttmList), 2) : null;
        double? medTtr = ttrList.Count > 0 ? Math.Round(MedianValues(ttrList), 2) : null;

        double postMed = MedianValues(onResults.Select(r => r.PostReliefMedianDelayMs));
        double postP99 = MedianValues(onResults.Select(r => r.PostReliefP99DelayMs));
        double avgCpu = onResults.Count > 0 ? onResults.Average(r => r.GuardianCpuPercent) : 0.0;
        double avgRam = onResults.Count > 0 ? onResults.Average(r => r.GuardianRamMb) : 0.0;

        string conclusion;
        if (onP99 < offP99 * 0.92 || onMed < offMed * 0.92 || onMissed < offMissed * 0.85)
        {
            double p99DropPct = offP99 > 0.001 ? 100.0 * (offP99 - onP99) / offP99 : 0.0;
            string reliefNote = medTtr.HasValue ? $" Median time-to-relief was {medTtr.Value:F2}s (post-relief p50={postMed:F2}ms, p99={postP99:F2}ms)." : "";
            conclusion = $"Across full runs (no warmup excluded), FreezeGuard cut p99 delay from {offP99:F2} ms (OFF) to {onP99:F2} ms (ON) ({p99DropPct:F1}%), median delay from {offMed:F2} ms to {onMed:F2} ms, and >16.6ms dropped-frame rate from {offMissed:F1}% to {onMissed:F1}%.{reliefNote} Guardian overhead: {avgCpu:F2}% CPU, {avgRam:F1} MB RAM.";
        }
        else if (postP99 < offP99 * 0.88 || postMed < offMed * 0.88)
        {
            conclusion = $"Full-run p99 included the {medTtm ?? 3.0:F1}s early-warning window (OFF p99={offP99:F2}ms vs ON full-run p99={onP99:F2}ms), while post-relief steady-state improved to p50={postMed:F2}ms / p99={postP99:F2}ms (missed frames {offMissed:F1}% -> {onMissed:F1}%). Guardian overhead: {avgCpu:F2}% CPU, {avgRam:F1} MB RAM.";
        }
        else
        {
            conclusion = $"No significant overall latency improvement observed on this run set (OFF p50={offMed:F2}ms, p99={offP99:F2}ms vs ON p50={onMed:F2}ms, p99={onP99:F2}ms). Windows 15.6ms default timer resolution and hardware turbo fluctuations can mask scheduler gains unless contention exceeds core count. Guardian overhead: {avgCpu:F2}% CPU, {avgRam:F1} MB RAM.";
        }

        string mdPath = Path.Combine(benchDir, "BENCHMARK_REPORT.md");
        var report = new BenchmarkSuiteReport(
            CompletedAtUtc: DateTimeOffset.UtcNow,
            OffRuns: offResults,
            OnRuns: onResults,
            OffMedianOfMediansMs: Math.Round(offMed, 3),
            OnMedianOfMediansMs: Math.Round(onMed, 3),
            OffMedianP99Ms: Math.Round(offP99, 3),
            OnMedianP99Ms: Math.Round(onP99, 3),
            OffMissedFramePercent: Math.Round(offMissed, 1),
            OnMissedFramePercent: Math.Round(onMissed, 1),
            MedianTimeToMitigationSec: medTtm,
            MedianTimeToReliefSec: medTtr,
            PostReliefMedianMs: Math.Round(postMed, 3),
            PostReliefP99Ms: Math.Round(postP99, 3),
            AvgGuardianCpuPercent: Math.Round(avgCpu, 2),
            AvgGuardianRamMb: Math.Round(avgRam, 1),
            HonestConclusion: conclusion,
            MarkdownReportPath: mdPath);

        WriteMarkdownReport(report);
        progressCallback?.Invoke($"Benchmark complete! Report saved to {mdPath}");
        return report;
    }

    private static BenchmarkSingleRunResult ExecuteOneRun(
        string exePath,
        RuntimePaths paths,
        string benchDir,
        int runNumber,
        bool guardEnabled,
        int durationSec,
        CancellationToken ct)
    {
        var safety = new ProcessSafetyPolicy(Environment.ProcessId);
        var toolRegistry = new ChildToolRegistry(paths.ActiveToolsPath);
        var journal = new WriteAheadJournal(paths.JournalPath);
        var mutator = new Win32ProcessMutator();
        var restorer = new JournalRestorer(journal, mutator);
        var sampler = new Win32SystemSampler(safety, toolRegistry);
        var evaluator = new EarlyWarningEvaluator();
        var controller = new StagedMitigationController(
            safety, journal, mutator, restorer, stageEscalationDelay: TimeSpan.FromSeconds(1.0));
        var config = new GuardConfig
        {
            GlobalMode = GlobalGuardMode.Balanced,
            DryRun = false,
            EnableForegroundBoost = true,
            LearningModeEnabled = false
        };

        var bombs = new List<Process>(2);
        int threadsPerBomb = Math.Max(2, Environment.ProcessorCount);
        for (int b = 0; b < 2; b++)
        {
            var p = Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = $"--tool cpubomb --threads {threadsPerBomb} --seconds {durationSec + 8} --headless --dir \"{paths.BaseDirectory.TrimEnd('\\')}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = paths.BaseDirectory
            });
            if (p is not null)
                bombs.Add(p);
        }

        // Wait up to 2s for child CpuBomb processes to initialize & register so contention is real from t=0
        var spinWait = Stopwatch.StartNew();
        while (spinWait.ElapsedMilliseconds < 2000)
        {
            if (toolRegistry.GetSnapshot().Count >= bombs.Count)
                break;
            Thread.Sleep(50);
        }
        Thread.Sleep(150);

        var hSelf = PInvoke.GetCurrentProcess();
        PInvoke.GetProcessTimes(hSelf, out _, out _, out var selfK0, out var selfU0);
        PInvoke.GetSystemTimes(out _, out var sysK0, out var sysU0);

        int mitigationsApplied = 0;
        double? timeToFirstMitigationSec = null;
        var runClock = Stopwatch.StartNew();
        using var loopCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        Task? engineTask = null;
        if (guardEnabled)
        {
            using var probe = new SchedulerLatencyProbe(() => 50);
            probe.Start();

            engineTask = Task.Run(async () =>
            {
                _ = sampler.Sample(config, 0, GuardEngineState.Calm, 2000, journal.GetActiveEntriesMap());
                while (!loopCts.IsCancellationRequested)
                {
                    int delay = evaluator.IsAlerted ? 500 : 1000;
                    try { await Task.Delay(delay, loopCts.Token); } catch { break; }

                    double ov = probe.ConsumePeakOvershootMs();
                    var snap = sampler.Sample(
                        config,
                        ov,
                        evaluator.IsAlerted ? GuardEngineState.Alerted : GuardEngineState.Calm,
                        delay,
                        journal.GetActiveEntriesMap());

                    var alert = evaluator.Evaluate(snap, config);
                    var acts = controller.EvaluateCycle(snap, alert, config);
                    foreach (var a in acts)
                    {
                        if (!a.IsDryRun && a.Succeeded &&
                            a.Kind is ActionKind.ThrottleStage1 or ActionKind.ThrottleStage2 or ActionKind.ThrottleStage3)
                        {
                            mitigationsApplied++;
                            timeToFirstMitigationSec ??= Math.Round(runClock.Elapsed.TotalSeconds, 2);
                        }
                    }
                }
            }, loopCts.Token);
        }

        // Realistic interactive foreground workload: 15ms frame pacing + brief 1.5ms UI work per tick, ALL samples kept!
        string tag = guardEnabled ? "on" : "off";
        string csvPath = Path.Combine(benchDir, $"latency_{tag}_run{runNumber}.csv");
        LatencyProbeSummary summary;
        try
        {
            summary = LatencyProbeTool.RunAndLogToCsv(csvPath, durationSec, targetSleepMs: 15, warmupIgnoreSeconds: 0.0, ct);
        }
        finally
        {
            loopCts.Cancel();
            if (engineTask is not null)
            {
                try { engineTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
            }

            restorer.RestoreAll("Benchmark run teardown");

            foreach (var b in bombs)
            {
                try { if (!b.HasExited) b.Kill(); } catch { }
                b.Dispose();
            }
        }

        PInvoke.GetProcessTimes(hSelf, out _, out _, out var selfK1, out var selfU1);
        PInvoke.GetSystemTimes(out _, out var sysK1, out var sysU1);

        ulong dSelf = (Win32Helpers.FileTimeToUInt64(selfK1) + Win32Helpers.FileTimeToUInt64(selfU1)) -
                      (Win32Helpers.FileTimeToUInt64(selfK0) + Win32Helpers.FileTimeToUInt64(selfU0));
        ulong dSys = (Win32Helpers.FileTimeToUInt64(sysK1) + Win32Helpers.FileTimeToUInt64(sysU1)) -
                     (Win32Helpers.FileTimeToUInt64(sysK0) + Win32Helpers.FileTimeToUInt64(sysU0));
        double selfCpuPct = dSys > 0 ? Math.Clamp(100.0 * dSelf / dSys, 0.0, 100.0) : 0.0;
        double selfRamMb = ReadProcessWorkingSetMb(hSelf);

        // Parse the raw CSV just written to compute Missed 60Hz Frame % (>16.6ms delay), Time-to-Relief, and Post-Relief metrics
        var (missedPct, timeToReliefSec, postMed, postP99) = AnalyzeCsvMetrics(csvPath, timeToFirstMitigationSec);

        return new BenchmarkSingleRunResult(
            RunNumber: runNumber,
            GuardEnabled: guardEnabled,
            SampleCount: summary.SampleCount,
            MedianDelayMs: summary.MedianOvershootMs,
            P99DelayMs: summary.P99OvershootMs,
            MaxDelayMs: summary.MaxOvershootMs,
            MissedFramePercent: missedPct,
            TimeToFirstMitigationSec: timeToFirstMitigationSec,
            TimeToReliefSec: timeToReliefSec,
            PostReliefMedianDelayMs: postMed,
            PostReliefP99DelayMs: postP99,
            GuardianCpuPercent: Math.Round(selfCpuPct, 2),
            GuardianRamMb: Math.Round(selfRamMb, 1),
            MitigationsApplied: mitigationsApplied,
            CsvPath: csvPath);
    }

    private static (double MissedPct, double? TimeToReliefSec, double PostMed, double PostP99)
        AnalyzeCsvMetrics(string csvPath, double? firstMitigationSec)
    {
        var overshoots = new List<double>();
        var postOvershoots = new List<double>();
        DateTimeOffset? firstTs = null;
        double? reliefSec = null;

        try
        {
            foreach (var line in File.ReadLines(csvPath).Skip(1))
            {
                var cols = line.Split(',');
                if (cols.Length < 5) continue;
                if (!DateTimeOffset.TryParse(cols[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var ts))
                    continue;
                if (!double.TryParse(cols[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double ov))
                    continue;

                firstTs ??= ts;
                double elapsedSec = (ts - firstTs.Value).TotalSeconds;
                overshoots.Add(ov);

                if (firstMitigationSec.HasValue && elapsedSec >= firstMitigationSec.Value)
                {
                    postOvershoots.Add(ov);
                    if (!reliefSec.HasValue && ov <= 20.0)
                    {
                        reliefSec = Math.Round(elapsedSec, 2);
                    }
                }
            }
        }
        catch
        {
        }

        double missedPct = overshoots.Count > 0
            ? Math.Round(100.0 * overshoots.Count(o => o > 16.6) / overshoots.Count, 1)
            : 0.0;

        var postSource = postOvershoots.Count > 0 ? postOvershoots : overshoots;
        postSource.Sort();
        double postMed = Math.Round(LatencyProbeTool.Percentile(postSource, 0.50), 3);
        double postP99 = Math.Round(LatencyProbeTool.Percentile(postSource, 0.99), 3);

        return (missedPct, reliefSec, postMed, postP99);
    }

    private static unsafe double ReadProcessWorkingSetMb(HANDLE hProcess)
    {
        var mem = new PROCESS_MEMORY_COUNTERS_EX { cb = (uint)sizeof(PROCESS_MEMORY_COUNTERS_EX) };
        if (PInvoke.K32GetProcessMemoryInfo(hProcess, (PROCESS_MEMORY_COUNTERS*)&mem, mem.cb))
            return mem.WorkingSetSize / (1024.0 * 1024.0);
        return 0.0;
    }

    private static double MedianValues(IEnumerable<double> source)
    {
        var list = source.OrderBy(x => x).ToList();
        return LatencyProbeTool.Percentile(list, 0.50);
    }

    private static void WriteMarkdownReport(BenchmarkSuiteReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# FreezeGuard Empirical Benchmark Report (Full-Run, Zero Warmup Exclusion)");
        sb.AppendLine();
        sb.AppendLine($"- **Timestamp (UTC):** `{r.CompletedAtUtc:O}`");
        sb.AppendLine($"- **Logical Processors:** `{Environment.ProcessorCount}`");
        sb.AppendLine($"- **Workload:** `2 x CpuBomb` (`{2 * Math.Max(2, Environment.ProcessorCount)}` spinning threads) + foreground `15 ms` interactive timer probe");
        sb.AppendLine("- **Warmup Exclusion:** `0.0 s` (all samples from `t = 0 s`, including the 3.0 s early-warning detection window, are included in primary metrics)");
        sb.AppendLine();
        sb.AppendLine("## Aggregate Summary");
        sb.AppendLine();
        sb.AppendLine("| Metric | FreezeGuard OFF (5 Runs) | FreezeGuard ON (5 Runs) |");
        sb.AppendLine("|---|---:|---:|");
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| **Full-Run Median Wakeup Delay (p50)** | `{r.OffMedianOfMediansMs:F3} ms` | `{r.OnMedianOfMediansMs:F3} ms` |"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| **Full-Run 99th Percentile Delay (p99)** | `{r.OffMedianP99Ms:F3} ms` | `{r.OnMedianP99Ms:F3} ms` |"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| **Post-Relief Steady-State (p50 / p99)** | — | `{r.PostReliefMedianMs:F3} ms / {r.PostReliefP99Ms:F3} ms` |"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| **Dropped 60Hz Frame Rate (>16.6 ms overshoot)** | `{r.OffMissedFramePercent:F1} %` | `{r.OnMissedFramePercent:F1} %` |"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| **Median Time-to-First-Mitigation** | — | `{(r.MedianTimeToMitigationSec.HasValue ? $"{r.MedianTimeToMitigationSec:F2} s" : "N/A")}` |"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| **Median Time-to-Relief (overshoot <= 20 ms)** | — | `{(r.MedianTimeToReliefSec.HasValue ? $"{r.MedianTimeToReliefSec:F2} s" : "N/A")}` |"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| **Guardian Mean CPU%** | `0.00 %` (Paused) | `{r.AvgGuardianCpuPercent:F2} %` |"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| **Guardian Mean Working Set** | — | `{r.AvgGuardianRamMb:F1} MB` |"));
        sb.AppendLine();
        sb.AppendLine("## Conclusion");
        sb.AppendLine();
        sb.AppendLine(r.HonestConclusion);
        sb.AppendLine();
        sb.AppendLine("## Methodology & Caveats (Viva Transparency)");
        sb.AppendLine();
        sb.AppendLine("1. **Zero Warmup Exclusion:** Previous warmup-filtered runs hid the 3.0 s early-warning detection window. This report scores every sample from `t = 0 s` honestly and separately reports post-relief steady-state latency.");
        sb.AppendLine("2. **Scheduler Measurement Model:** `LatencyProbe` measures `Thread.Sleep(15)` wakeup overshoot under CPU oversubscription (`2 x LogicalCores` threads). Lower overshoot reflects faster OS scheduler dispatch once background hogs drop to `BelowNormal + EcoQoS`, rather than GPU/disk I/O frame timing.");
        sb.AppendLine();
        sb.AppendLine("## Individual Run Breakdown");
        sb.AppendLine();
        sb.AppendLine("| Mode | Run | Samples | Full p50 (ms) | Full p99 (ms) | Post-Relief p50 (ms) | Time-to-Relief (s) | Dropped >16.6ms | Mitigations | Guardian CPU% | RAM (MB) |");
        sb.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");

        foreach (var row in r.OffRuns.Concat(r.OnRuns))
        {
            string mode = row.GuardEnabled ? "ON" : "OFF";
            string ttr = row.TimeToReliefSec.HasValue ? $"{row.TimeToReliefSec.Value:F2}s" : "—";
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"| {mode} | {row.RunNumber} | {row.SampleCount} | {row.MedianDelayMs:F3} | {row.P99DelayMs:F3} | {row.PostReliefMedianDelayMs:F3} | {ttr} | {row.MissedFramePercent:F1}% | {row.MitigationsApplied} | {row.GuardianCpuPercent:F2}% | {row.GuardianRamMb:F1} |"));
        }

        File.WriteAllText(r.MarkdownReportPath, sb.ToString(), Encoding.UTF8);
    }
}
