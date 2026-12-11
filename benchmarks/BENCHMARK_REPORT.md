# FreezeGuard Empirical Benchmark Report (Full-Run, Zero Warmup Exclusion)

- **Timestamp (UTC):** `2026-12-11T15:28:46.9373833+00:00`
- **Logical Processors:** `8`
- **Workload:** `2 x CpuBomb` (`16` spinning threads) + foreground `15 ms` interactive timer probe
- **Warmup Exclusion:** `0.0 s` (all samples from `t = 0 s`, including the 3.0 s early-warning detection window, are included in primary metrics)

## Aggregate Summary

| Metric | FreezeGuard OFF (5 Runs) | FreezeGuard ON (5 Runs) |
|---|---:|---:|
| **Full-Run Median Wakeup Delay (p50)** | `53.566 ms` | `15.443 ms` |
| **Full-Run 99th Percentile Delay (p99)** | `124.993 ms` | `102.278 ms` |
| **Post-Relief Steady-State (p50 / p99)** | — | `1.028 ms / 18.911 ms` |
| **Dropped 60Hz Frame Rate (>16.6 ms overshoot)** | `78.4 %` | `49.8 %` |
| **Median Time-to-First-Mitigation** | — | `9.60 s` |
| **Median Time-to-Relief (overshoot <= 20 ms)** | — | `9.61 s` |
| **Guardian Mean CPU%** | `0.00 %` (Paused) | `0.65 %` |
| **Guardian Mean Working Set** | — | `153.8 MB` |

## Conclusion

Across full runs (no warmup excluded), FreezeGuard cut p99 delay from 124.99 ms (OFF) to 102.28 ms (ON) (18.2%), median delay from 53.57 ms to 15.44 ms, and >16.6ms dropped-frame rate from 78.4% to 49.8%. Median time-to-relief was 9.61s (post-relief p50=1.03ms, p99=18.91ms). Guardian overhead: 0.65% CPU, 153.8 MB RAM.

## Methodology & Caveats (Viva Transparency)

1. **Zero Warmup Exclusion:** Previous warmup-filtered runs hid the 3.0 s early-warning detection window. This report scores every sample from `t = 0 s` honestly and separately reports post-relief steady-state latency.
2. **Scheduler Measurement Model:** `LatencyProbe` measures `Thread.Sleep(15)` wakeup overshoot under CPU oversubscription (`2 x LogicalCores` threads). Lower overshoot reflects faster OS scheduler dispatch once background hogs drop to `BelowNormal + EcoQoS`, rather than GPU/disk I/O frame timing.

## Individual Run Breakdown

| Mode | Run | Samples | Full p50 (ms) | Full p99 (ms) | Post-Relief p50 (ms) | Time-to-Relief (s) | Dropped >16.6ms | Mitigations | Guardian CPU% | RAM (MB) |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| OFF | 1 | 122 | 82.233 | 169.795 | 82.233 | — | 100.0% | 0 | 0.08% | 141.0 |
| OFF | 2 | 210 | 46.601 | 85.769 | 46.601 | — | 77.1% | 0 | 0.00% | 142.8 |
| OFF | 3 | 176 | 61.959 | 142.015 | 61.958 | — | 68.8% | 0 | 0.02% | 145.4 |
| OFF | 4 | 189 | 53.566 | 124.993 | 53.566 | — | 74.1% | 0 | 0.00% | 145.8 |
| OFF | 5 | 210 | 49.408 | 92.309 | 49.408 | — | 71.9% | 0 | 0.05% | 146.2 |
| ON | 1 | 203 | 46.207 | 121.122 | 14.532 | 11.80s | 71.4% | 2 | 1.03% | 149.6 |
| ON | 2 | 267 | 15.443 | 91.844 | 1.744 | 9.12s | 43.1% | 6 | 1.00% | 155.2 |
| ON | 3 | 279 | 15.001 | 88.872 | 1.022 | 9.36s | 39.8% | 6 | 0.46% | 153.7 |
| ON | 4 | 255 | 16.615 | 102.278 | 1.028 | 10.47s | 50.2% | 4 | 0.40% | 154.6 |
| ON | 5 | 254 | 15.339 | 103.624 | 1.023 | 9.61s | 44.5% | 6 | 0.37% | 155.8 |
