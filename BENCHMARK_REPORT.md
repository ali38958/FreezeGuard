# FreezeGuard Empirical Benchmark Report

- **Timestamp (UTC):** `2026-12-11T13:33:37.8104009+00:00`
- **Logical Processors:** `8`
- **Workload:** `2 x CpuBomb` (`16` total worker threads oversubscribing CPU)

## Aggregate Summary

| Metric | FreezeGuard OFF (5 Runs) | FreezeGuard ON (5 Runs) |
|---|---:|---:|
| **Median Wakeup Delay (p50)** | `51.437 ms` | `0.958 ms` |
| **99th Percentile Delay (p99)** | `98.083 ms` | `54.593 ms` |
| **Guardian Mean CPU%** | `0.00 %` (Paused) | `0.48 %` |
| **Guardian Mean Working Set** | — | `98.6 MB` |

## Conclusion

FreezeGuard reduced p99 scheduling delay from 98.08 ms (OFF) to 54.59 ms (ON) (44.3% reduction) and median delay from 51.44 ms to 0.96 ms while using 0.48% CPU and 98.6 MB RAM.

## Individual Run Breakdown

| Mode | Run | Samples | Median Delay (ms) | p99 Delay (ms) | Max Delay (ms) | Mitigations | Guardian CPU% | Guardian RAM (MB) |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| OFF | 1 | 76 | 48.851 | 64.759 | 86.393 | 0 | 0.09% | 88.7 |
| OFF | 2 | 58 | 52.897 | 131.494 | 149.992 | 0 | 0.00% | 89.1 |
| OFF | 3 | 66 | 51.437 | 98.083 | 100.665 | 0 | 0.00% | 89.8 |
| OFF | 4 | 69 | 50.780 | 83.526 | 87.076 | 0 | 0.00% | 90.2 |
| OFF | 5 | 61 | 57.260 | 103.935 | 107.118 | 0 | 0.02% | 90.3 |
| ON | 1 | 179 | 0.967 | 53.466 | 59.772 | 6 | 1.09% | 99.0 |
| ON | 2 | 195 | 0.955 | 58.653 | 60.961 | 6 | 0.44% | 97.8 |
| ON | 3 | 190 | 0.962 | 56.912 | 62.694 | 6 | 0.31% | 99.1 |
| ON | 4 | 190 | 0.958 | 54.593 | 67.420 | 6 | 0.27% | 98.4 |
| ON | 5 | 205 | 0.953 | 53.358 | 55.833 | 6 | 0.29% | 98.8 |
