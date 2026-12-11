using FreezeGuard.Core.Storage;
using FreezeGuard.Simulators;
using Xunit;

namespace FreezeGuard.Tests;

public sealed class SimulatorTests : IDisposable
{
    private readonly string _tempDir;

    public SimulatorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "FreezeGuardSimTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void LatencyProbe_LogsValidCsv_AndComputesPercentiles()
    {
        string csv = Path.Combine(_tempDir, "probe.csv");
        var summary = LatencyProbeTool.RunAndLogToCsv(csv, durationSeconds: 1, targetSleepMs: 15);

        Assert.True(File.Exists(csv));
        var lines = File.ReadAllLines(csv);
        Assert.True(lines.Length > 20, $"Expected >20 CSV rows, got {lines.Length}");
        Assert.StartsWith("timestamp_utc,sample_index,target_sleep_ms", lines[0]);

        Assert.True(summary.SampleCount > 15);
        Assert.True(summary.MedianOvershootMs >= 0.0);
        Assert.True(summary.P99OvershootMs >= summary.MedianOvershootMs);
        Assert.True(summary.MaxOvershootMs >= summary.P99OvershootMs);
    }

    [Fact]
    public void CpuBomb_And_MemBomb_AutoStopSafelyWithinHardLimits()
    {
        var paths = new RuntimePaths(_tempDir);

        // 2-second headless CpuBomb with 2 threads must terminate automatically and unregister itself
        int cpuRc = CpuBombRunner.Run(threadCount: 2, durationSeconds: 2, headless: true, paths);
        Assert.Equal(0, cpuRc);

        // 3-second headless MemBomb with hard 48 MB cap must terminate automatically and release chunks
        int memRc = MemBombRunner.Run(maxMegabytes: 48, durationSeconds: 3, headless: true, paths);
        Assert.Equal(0, memRc);

        var activeTools = new ChildToolRegistry(paths.ActiveToolsPath).GetSnapshot();
        Assert.Empty(activeTools);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
