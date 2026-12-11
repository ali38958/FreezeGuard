using System.Diagnostics;
using System.Globalization;
using System.Text;
using Windows.Win32;
using Windows.Win32.System.SystemInformation;

namespace FreezeGuard.Simulators;

public sealed record LatencySampleRow(
    DateTimeOffset TimestampUtc,
    int SampleIndex,
    int TargetSleepMs,
    double ActualElapsedMs,
    double OvershootMs,
    double AvailableRamMb);

public sealed record LatencyProbeSummary(
    string CsvFilePath,
    int SampleCount,
    double MeanOvershootMs,
    double MedianOvershootMs,
    double P95OvershootMs,
    double P99OvershootMs,
    double MaxOvershootMs);

/// <summary>
/// Member 4: Independent high-resolution scheduler wakeup latency probe that logs every sample to CSV
/// and calculates p50 (median), p95, p99, and max delay statistics.
/// </summary>
public static class LatencyProbeTool
{
    public static unsafe LatencyProbeSummary RunAndLogToCsv(
        string csvPath,
        int durationSeconds,
        int targetSleepMs = 15,
        double warmupIgnoreSeconds = 0.0,
        CancellationToken cancellationToken = default)
    {
        int sleepMs = Math.Clamp(targetSleepMs, 5, 100);
        int totalSec = Math.Clamp(durationSeconds, 1, 600);

        var dir = Path.GetDirectoryName(Path.GetFullPath(csvPath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var rows = new List<LatencySampleRow>(totalSec * (1000 / sleepMs) + 32);
        var measuredOvershoots = new List<double>(rows.Capacity);

        var swTotal = Stopwatch.StartNew();
        int idx = 0;

        while (swTotal.Elapsed.TotalSeconds < totalSec && !cancellationToken.IsCancellationRequested)
        {
            long t0 = Stopwatch.GetTimestamp();
            Thread.Sleep(sleepMs);
            double actualMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            double overshoot = Math.Max(0.0, actualMs - sleepMs);

            double availMb = 0;
            if ((idx & 15) == 0)
            {
                var ms = new MEMORYSTATUSEX { dwLength = (uint)sizeof(MEMORYSTATUSEX) };
                if (PInvoke.GlobalMemoryStatusEx(ref ms))
                    availMb = ms.ullAvailPhys / (1024.0 * 1024.0);
            }
            else if (rows.Count > 0)
            {
                availMb = rows[^1].AvailableRamMb;
            }

            var row = new LatencySampleRow(
                TimestampUtc: DateTimeOffset.UtcNow,
                SampleIndex: idx++,
                TargetSleepMs: sleepMs,
                ActualElapsedMs: actualMs,
                OvershootMs: overshoot,
                AvailableRamMb: availMb);

            rows.Add(row);

            if (swTotal.Elapsed.TotalSeconds >= warmupIgnoreSeconds)
            {
                measuredOvershoots.Add(overshoot);
            }
        }

        // Write CSV
        var sb = new StringBuilder(rows.Count * 80 + 128);
        sb.AppendLine("timestamp_utc,sample_index,target_sleep_ms,actual_elapsed_ms,overshoot_ms,avail_ram_mb");
        foreach (var r in rows)
        {
            sb.Append(r.TimestampUtc.ToString("O", CultureInfo.InvariantCulture)).Append(',');
            sb.Append(r.SampleIndex).Append(',');
            sb.Append(r.TargetSleepMs).Append(',');
            sb.Append(r.ActualElapsedMs.ToString("F3", CultureInfo.InvariantCulture)).Append(',');
            sb.Append(r.OvershootMs.ToString("F3", CultureInfo.InvariantCulture)).Append(',');
            sb.AppendLine(r.AvailableRamMb.ToString("F1", CultureInfo.InvariantCulture));
        }
        File.WriteAllText(csvPath, sb.ToString(), Encoding.UTF8);

        if (measuredOvershoots.Count == 0 && rows.Count > 0)
        {
            measuredOvershoots.AddRange(rows.Select(x => x.OvershootMs));
        }

        measuredOvershoots.Sort();
        double mean = measuredOvershoots.Count > 0 ? measuredOvershoots.Average() : 0.0;
        double p50 = Percentile(measuredOvershoots, 0.50);
        double p95 = Percentile(measuredOvershoots, 0.95);
        double p99 = Percentile(measuredOvershoots, 0.99);
        double max = measuredOvershoots.Count > 0 ? measuredOvershoots[^1] : 0.0;

        return new LatencyProbeSummary(
            CsvFilePath: Path.GetFullPath(csvPath),
            SampleCount: measuredOvershoots.Count,
            MeanOvershootMs: Math.Round(mean, 3),
            MedianOvershootMs: Math.Round(p50, 3),
            P95OvershootMs: Math.Round(p95, 3),
            P99OvershootMs: Math.Round(p99, 3),
            MaxOvershootMs: Math.Round(max, 3));
    }

    public static double Percentile(IReadOnlyList<double> sortedValues, double percentile)
    {
        if (sortedValues.Count == 0)
            return 0.0;
        if (sortedValues.Count == 1)
            return sortedValues[0];

        double pos = percentile * (sortedValues.Count - 1);
        int lower = (int)Math.Floor(pos);
        int upper = (int)Math.Ceiling(pos);
        if (lower == upper)
            return sortedValues[lower];

        double weight = pos - lower;
        return sortedValues[lower] * (1.0 - weight) + sortedValues[upper] * weight;
    }
}
