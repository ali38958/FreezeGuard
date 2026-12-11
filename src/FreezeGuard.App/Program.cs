using System.Windows.Forms;
using FreezeGuard.App.UI;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Core.Storage;
using FreezeGuard.Engine;
using FreezeGuard.Engine.Mitigation;
using FreezeGuard.Engine.Native;
using FreezeGuard.Simulators;

namespace FreezeGuard.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string? customDir = ParseOption(args, "--dir");
        var paths = new RuntimePaths(customDir);

        // 1. CLI Mode: --watchdog <enginePid> (invisible, zero WinForms overhead)
        if (HasFlag(args, "--watchdog"))
        {
            int enginePid = ParseIntOption(args, "--watchdog", defaultValue: -1);
            string? relaunchExe = ParseOption(args, "--relaunch-exe");
            bool allowRelaunch = !HasFlag(args, "--no-relaunch") && !string.IsNullOrWhiteSpace(relaunchExe);
            return WatchdogRunner.RunWatchdogBlocking(enginePid, paths, default, relaunchExe, allowRelaunch);
        }

        // 2. CLI Mode: --restore (restores all journaled modifications & exits)
        if (HasFlag(args, "--restore"))
        {
            Win32Helpers.AttachParentConsoleForCli();
            var journal = new WriteAheadJournal(paths.JournalPath);
            var mutator = new Win32ProcessMutator();
            var history = new IncidentHistoryStore(paths.HistoryPath);
            var restorer = new JournalRestorer(journal, mutator, history);

            var restored = restorer.RestoreAll("CLI --restore invoked", ActionKind.RestoreAll);
            Console.WriteLine($"[FreezeGuard --restore] Processed {restored.Count} journal entry(ies).");
            foreach (var r in restored)
                Console.WriteLine($"  - {r.Summary}");
            return 0;
        }

        // 3. CLI Mode: --snapshot-ui <outDir> (renders all Dashboard tabs, Flyout, and Toast to PNGs)
        string? snapshotDir = ParseOption(args, "--snapshot-ui");
        if (!string.IsNullOrWhiteSpace(snapshotDir))
        {
            return UiSnapshotRenderer.RenderAllToDirectory(snapshotDir, paths);
        }

        // 4. CLI Mode: --benchmark (runs honest 5 OFF / 5 ON runs, saves CSVs & Markdown report)
        if (HasFlag(args, "--benchmark"))
        {
            Win32Helpers.AttachParentConsoleForCli();
            int runs = ParseIntOption(args, "--runs", defaultValue: 5);
            int sec = ParseIntOption(args, "--seconds", defaultValue: 12);
            string exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "FreezeGuard.exe");

            var report = BenchmarkRunner.ExecuteSuite(
                exe,
                paths,
                runsPerMode: runs,
                runDurationSeconds: sec,
                progressCallback: line => Console.WriteLine($"[Benchmark] {line}"));

            Console.WriteLine();
            Console.WriteLine($"OFF Full-Run Median={report.OffMedianOfMediansMs:F3} ms | OFF p99={report.OffMedianP99Ms:F3} ms | Dropped >16.6ms={report.OffMissedFramePercent:F1}%");
            Console.WriteLine($"ON  Full-Run Median={report.OnMedianOfMediansMs:F3} ms | ON  p99={report.OnMedianP99Ms:F3} ms | Dropped >16.6ms={report.OnMissedFramePercent:F1}%");
            Console.WriteLine($"ON  Post-Relief p50={report.PostReliefMedianMs:F3} ms | p99={report.PostReliefP99Ms:F3} ms | Median Time-to-Relief={report.MedianTimeToReliefSec?.ToString("F2") ?? "N/A"} s");
            Console.WriteLine($"Guardian CPU={report.AvgGuardianCpuPercent:F2}% | Guardian RAM={report.AvgGuardianRamMb:F1} MB");
            Console.WriteLine($"Conclusion: {report.HonestConclusion}");
            Console.WriteLine($"Report: {report.MarkdownReportPath}");
            return 0;
        }

        // 5. CLI Mode: --tool <cpubomb|membomb|latencyprobe|hangsim|deadlocksim>
        string? tool = ParseOption(args, "--tool");
        if (!string.IsNullOrWhiteSpace(tool))
        {
            bool headless = HasFlag(args, "--headless");
            if (headless || tool.Equals("latencyprobe", StringComparison.OrdinalIgnoreCase))
                Win32Helpers.AttachParentConsoleForCli();

            return tool.Trim().ToLowerInvariant() switch
            {
                "cpubomb" => CpuBombRunner.Run(
                    threadCount: ParseIntOption(args, "--threads", Environment.ProcessorCount),
                    durationSeconds: ParseIntOption(args, "--seconds", 35),
                    headless: headless,
                    paths: paths),

                "membomb" => MemBombRunner.Run(
                    maxMegabytes: ParseIntOption(args, "--mb", 512),
                    durationSeconds: ParseIntOption(args, "--seconds", 25),
                    headless: headless,
                    paths: paths),

                "latencyprobe" => RunCliLatencyProbe(args, paths),

                "hangsim" => HangSimRunner.Run(
                    autoMode: ParseOption(args, "--mode"),
                    hangSeconds: ParseIntOption(args, "--seconds", 12),
                    paths: paths),

                "deadlocksim" => DeadlockSimRunner.Run(
                    autoStart: HasFlag(args, "--auto"),
                    safetyTimeoutSeconds: ParseIntOption(args, "--seconds", 22),
                    paths: paths),

                _ => PrintHelpAndReturn(1)
            };
        }

        if (HasFlag(args, "--help") || HasFlag(args, "-h"))
        {
            Win32Helpers.AttachParentConsoleForCli();
            return PrintHelpAndReturn(0);
        }

        // 6. Default Mode: Single-instance WinForms System Tray + Dark/Light Fluent Dashboard
        using var singleInstance = new Mutex(true, @"Local\FreezeGuard_EngineSingleInstance", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show(
                "FreezeGuard is already running in the system tray.",
                "FreezeGuard",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return 0;
        }

        ApplicationConfiguration.Initialize();
        bool startMinimized = HasFlag(args, "--tray") || HasFlag(args, "--minimized");

        using var host = new FreezeGuardHost(paths);
        using var trayContext = new TrayApplicationContext(host, startMinimized);
        Application.Run(trayContext);
        return 0;
    }

    private static int RunCliLatencyProbe(string[] args, RuntimePaths paths)
    {
        int sec = ParseIntOption(args, "--seconds", 10);
        int sleepMs = ParseIntOption(args, "--sleep-ms", 15);
        string csv = ParseOption(args, "--out")
                     ?? Path.Combine(paths.BenchmarksDirectory, $"latency_probe_{DateTime.Now:yyyyMMdd_HHmmss}.csv");

        var res = LatencyProbeTool.RunAndLogToCsv(csv, sec, sleepMs);
        Console.WriteLine($"[LatencyProbe] Saved {res.SampleCount} samples to {res.CsvFilePath}");
        Console.WriteLine($"  Mean={res.MeanOvershootMs:F3} ms | Median(p50)={res.MedianOvershootMs:F3} ms | p95={res.P95OvershootMs:F3} ms | p99={res.P99OvershootMs:F3} ms | Max={res.MaxOvershootMs:F3} ms");
        return 0;
    }

    private static int PrintHelpAndReturn(int code)
    {
        Console.WriteLine("""
            FreezeGuard — User-Mode Windows Responsiveness Guardian (.NET 8 x64)

            Usage:
              FreezeGuard.exe                          Launch System Tray & Fluent Dashboard
              FreezeGuard.exe --tray                   Launch minimized to System Tray
              FreezeGuard.exe --restore                Restore all journaled process settings immediately
              FreezeGuard.exe --watchdog <enginePid>   Run crash-recovery watchdog for <enginePid>
              FreezeGuard.exe --benchmark [--runs 5]   Run honest 5-OFF / 5-ON responsiveness benchmark
              FreezeGuard.exe --snapshot-ui <dir>      Render UI views to PNG screenshots for inspection

            Built-in Test Simulators:
              FreezeGuard.exe --tool cpubomb [--threads N] [--seconds 35] [--headless]
              FreezeGuard.exe --tool membomb [--mb 512] [--seconds 25] [--headless]
              FreezeGuard.exe --tool latencyprobe [--seconds 10] [--out probe.csv]
              FreezeGuard.exe --tool hangsim [--mode busy|disk|sleep] [--seconds 12]
              FreezeGuard.exe --tool deadlocksim [--auto] [--seconds 22]
            """);
        return code;
    }

    private static bool HasFlag(string[] args, string flag)
        => args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));

    private static string? ParseOption(string[] args, string key)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }

    private static int ParseIntOption(string[] args, string key, int defaultValue)
    {
        var raw = ParseOption(args, key);
        return int.TryParse(raw, out int v) ? v : defaultValue;
    }
}
