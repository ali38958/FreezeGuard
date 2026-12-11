# FreezeGuard — User-Mode Windows Responsiveness Guardian

**FreezeGuard** is a lightweight, user-mode Windows responsiveness guardian built in **C# (.NET 8, `win-x64`)** using **WinForms**, **CsWin32**, and an atomic **Write-Ahead JSON Journal**, packaged into **one self-contained executable (`FreezeGuard.exe`)**.

It keeps the application the user is actively working in—and the rest of the Windows desktop—responsive under heavy CPU and memory contention by acting early, safely, and **100% reversibly**.

---

## Key Capabilities & OS Guarantees

- **Strict User-Mode & Reversible Scope:** Uses documented user-mode Win32 APIs via `CsWin32` (`OpenProcess`, `SetPriorityClass`, `SetProcessInformation` for `ProcessPowerThrottling`/EcoQoS and `ProcessMemoryPriority`, `SetProcessAffinityMask`, `SetProcessWorkingSetSizeEx`, `IsHungAppWindow`, and `GetThreadWaitChain`) plus `NtSuspendProcess`/`NtResumeProcess` solely for user-approved temporary Rescue.
  - *Explicitly excluded:* Kernel drivers, ETW, automatic process killing, Job Objects, background working-set trimming (`EmptyWorkingSet`), and DLL injection.
- **Adaptive Zero-Bloat Sampler:** Polls system & per-process CPU%, physical RAM, page-fault deltas, and I/O deltas every **2,000 ms** when calm and **500 ms** when alerted.
- **50 ms Scheduler Latency Probe & Early Warning:** A normal-priority probe thread sleeps `50 ms` and measures OS ready-queue wakeup overshoot. Alerts when **any** threshold holds for **3.0 s** (`Total CPU > 85%`, `Available RAM < 15%`, or `Overshoot > 50 ms`; configurable in `config.json`).
- **Multi-Layer Process Safety Guard:**
  - Never throttles or suspends the **active foreground app** (auto-restores immediately if the user Alt-Tabs into a throttled app), Windows system processes, Session `0` services, shell (`explorer.exe`), input, audio (`audiodg.exe`), security/Defender (`MsMpEng.exe`), `C:\Windows\` binaries, or FreezeGuard itself.
  - **TOCTOU-Free PID Reuse Protection:** Every process handle opened verifies `(PID, CreationTimeUtcTicks)` **on that open kernel `HANDLE`** before applying or restoring any OS setting. A recycled PID is never touched.
- **Staged Background Mitigation & Auto-Restore:**
  1. **Stage 1:** `BelowNormal` priority + `EcoQoS` (`PROCESS_POWER_THROTTLING_EXECUTION_SPEED`)
  2. **Stage 2:** `Low` memory priority (`MEMORY_PRIORITY_LOW`)
  3. **Stage 3:** CPU affinity mask reserving **1 logical core free** for Windows, DWM, input, and the active app
  - Automatically restores all baselines after **15 s** of calm, on manual **Restore All**, on clean exit, on `--restore`, at next startup, and via `--watchdog <enginePid>` if the engine is force-killed.
- **Team Extensions Built In:**
  - **Foreground Boost:** Boosts active user app to `AboveNormal` priority (never `High` or `Realtime`) + soft minimum working set floor.
  - **Headroom Offer:** Prompts before reserving 1 logical core when the foreground app itself saturates CPU (`> 85%`).
  - **App Profiles & Global Modes:** Per-app `Boost` / `Normal` / `Restrain` / `Ignore` rules + `Light` / `Balanced` / `Aggressive` global modes.
  - **Hang Doctor (Wait Chain Traversal):** Detects `(Not Responding)` windows via `IsHungAppWindow`, inspects kernel wait graphs via Win32 **Wait Chain Traversal (`GetThreadWaitChain`)**, classifies hangs as **`Busy`**, **`Waiting on disk`**, **`Low memory`**, **`Possible deadlock`**, or **`Unknown`**, and displays the full evidence chain.
  - **Rescue Button:** User-approved temporary suspension of background hogs for **at most 30 s**, journaled ahead of time and guaranteed to auto-resume via both the Engine timer and the Watchdog.
  - **Incident Timeline & CSV Export:** Persistent `history.jsonl` audit stream with dashboard filtering and 1-click CSV export.
  - **Built-in Test Lab:** Safe, bounded `CpuBomb`, `MemBomb` (hard MB cap + physical RAM floor + auto-stop), `LatencyProbe` (CSV logger), `HangSim` (`Busy` / `Disk` / `Sleep`), `DeadlockSim` (two-thread named Win32 mutex AB/BA cycle), and automated `5-OFF / 5-ON` `BenchmarkRunner`.

---

## Team of 4 Module Ownership (Viva Guide)

| Member | Module Namespace & Key Files | Viva Core Talking Points |
|---|---|---|
| **Member 1** | `FreezeGuard.Engine.Monitoring` (`Win32SystemSampler.cs`, `SchedulerLatencyProbe.cs`, `EarlyWarningEvaluator.cs`), `GuardConfig.cs` | `GetSystemTimes` delta math (`Kernel` includes `Idle`), `Toolhelp32` + `PROCESS_QUERY_LIMITED_INFORMATION` zero-bloat sampling, why the 50 ms probe runs at `ThreadPriority.Normal`, 3 s sustain & 15 s calm hysteresis, `Light`/`Balanced`/`Aggressive` scaling. |
| **Member 2** | `FreezeGuard.Engine.Mitigation` (`ProcessSafetyPolicy.cs`, `WriteAheadJournal.cs`, `Win32ProcessMutator.cs`, `StagedMitigationController.cs`, `JournalRestorer.cs`, `WatchdogRunner.cs`, `RescueCoordinator.cs`) | Write-Ahead Logging (`FileOptions.WriteThrough` + atomic rename + `AbandonedMutexException` recovery), immutable original baseline across Stage 1→2→3, pinning kernel `EPROCESS` via open `HANDLE` to defeat PID-reuse TOCTOU races, `SYNCHRONIZE` handle wait in `--watchdog`. |
| **Member 3** | `FreezeGuard.Engine.Diagnostics` (`WaitChainAnalyzer.cs`, `HangDoctorService.cs`), `HangSimRunner.cs`, `DeadlockSimRunner.cs` | How Windows determines `IsHungAppWindow` (~5 s without message pump), synchronous WCT sessions (`OpenThreadWaitChainSession` / `GetThreadWaitChain`), why `DeadlockSim` uses named Win32 kernel mutexes (`CreateMutexW`) for AB/BA Coffman circular wait detection. |
| **Member 4** | `FreezeGuard.App.UI` (`MainDashboardForm.cs`, `TrayApplicationContext.cs`, `SparklineMetricCard.cs`, `DarkTheme.cs`), `IncidentHistoryStore`, `CpuBombRunner.cs`, `MemBombRunner.cs`, `LatencyProbeTool.cs`, `BenchmarkRunner.cs` | Double-buffered Dark Fluent WinForms + DWM dark titlebar, pausing UI repaint timers when minimized to tray (< 0.5% guardian CPU), `MemBomb` 4 KB page-touching & hard physical free-RAM safety floor, p50/p99 empirical percentile benchmarking. |

---

## Real Empirical Benchmark Results (5 Runs OFF vs. 5 Runs ON)

Measured on an **8-logical-processor Windows 10 x64 (`Build 19045`)** system under heavy CPU contention (`2 x CpuBomb` = **16 spinning worker threads** oversubscribing 8 logical cores, `10 s` per trial, `15 ms` wakeup probe logged to `benchmarks/latency_*.csv`; see [BENCHMARK_REPORT.md](BENCHMARK_REPORT.md)):

| Metric | FreezeGuard OFF (5 Runs) | FreezeGuard ON (5 Runs) | Delta |
|---|---:|---:|---:|
| **Median Wakeup Delay (p50)** | `51.437 ms` | **`0.958 ms`** | **-98.1% delay** |
| **99th Percentile Delay (p99)** | `98.083 ms` | **`54.593 ms`** | **-44.3% tail delay** |
| **Guardian Mean CPU%** | `0.00 %` (Paused) | **`0.48 %`** | Ultra-low overhead |
| **Guardian Mean Working Set** | — | **`98.6 MB`** | Self-contained .NET 8 |

---

## Build, Test & Single-Exe Publish

```powershell
# 1. Run all 22 automated unit & OS integration tests
dotnet test

# 2. Publish the single self-contained win-x64 executable (outputs publish\FreezeGuard.exe)
dotnet publish src\FreezeGuard.App\FreezeGuard.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=embedded -o publish
```

### CLI Reference (All Modes Built Into `FreezeGuard.exe`)

```powershell
.\publish\FreezeGuard.exe                          # Launch System Tray + Dark Fluent Dashboard
.\publish\FreezeGuard.exe --tray                   # Start minimized in System Tray
.\publish\FreezeGuard.exe --restore                # Restore all journaled process settings immediately
.\publish\FreezeGuard.exe --watchdog <enginePid>   # Crash-recovery watchdog (spawned automatically by Engine)
.\publish\FreezeGuard.exe --benchmark              # Run 5-OFF vs. 5-ON benchmark & generate CSVs + report

# Safe Built-in Test Simulators (also launchable with 1 click in UI -> "Test Lab & Benchmark"):
.\publish\FreezeGuard.exe --tool cpubomb --threads 8 --seconds 35
.\publish\FreezeGuard.exe --tool membomb --mb 512 --seconds 25
.\publish\FreezeGuard.exe --tool latencyprobe --seconds 10 --out probe.csv
.\publish\FreezeGuard.exe --tool hangsim
.\publish\FreezeGuard.exe --tool deadlocksim
```

---

## 3-Minute Viva Live Demo Script

> **Safety Note:** Always run heavy load tests inside a VM or Windows Sandbox when possible; all built-in simulators (`CpuBomb`, `MemBomb`, `HangSim`, `DeadlockSim`) include mandatory auto-stop timers and hard resource caps.

1. **0:00 – 0:35 | Live Telemetry & Dry-Run Proof**
   - Launch `publish\FreezeGuard.exe` (and open Windows Task Manager side-by-side).
   - Point out that CPU% and Available RAM match Task Manager while FreezeGuard sits in `CALM • 2000 ms` with a green shield tray icon.
   - Check **Dry-Run** in the top bar, open **Test Lab & Benchmark**, and click **Launch CpuBomb**.
   - Switch to **Live Monitor**: after 3 seconds of `CPU > 85%`, the pill turns `DRY-RUN ALERT • 500ms` and the **Live Guardian Action Log** explains what it *would* throttle and why—while `CpuBomb`'s own window confirms its OS priority is still `Normal`.

2. **0:35 – 1:30 | Live Staged Throttling & Crash-Safe Watchdog Kill Test**
   - Uncheck **Dry-Run**. Within 1 tick, watch `CpuBomb` drop to **`BelowNormal` + `EcoQoS` (Stage 1)**, escalate to **`Stage 2 (Low MemPrio)`**, and **`Stage 3 (1 Core Free)`** (`7 / 8` allowed cores shown live in `CpuBomb`'s status window!). Notice `CpuBomb` continues running—it is never killed.
   - **Crash-Safety Proof:** Open Task Manager (or PowerShell `taskkill /F /IM FreezeGuard.exe` on the Engine PID) and **End Task (Force Kill)** the main FreezeGuard process while `CpuBomb` is throttled!
   - Watch `CpuBomb`'s live window immediately jump back from `BelowNormal (7/8 cores)` to **`Normal (8/8 cores)`** within `< 1 second` via `--watchdog`!

3. **1:30 – 2:30 | Hang Doctor (Wait Chain Traversal) & 30 s Rescue**
   - Relaunch `FreezeGuard.exe`, go to **Test Lab & Benchmark**, and click **Open Win32 Mutex DeadlockSim** (plus **Open Interactive HangSim → Disk I/O Hang**).
   - Click **Trigger Win32 Mutex Deadlock** in `DeadlockSim`. After ~5 seconds Windows marks it `(Not Responding)`.
   - Switch to **Hang Doctor & Rescue**: select `DeadlockSim` to show the **`[POSSIBLE DEADLOCK]`** diagnosis and live WCT evidence (`Thread --> Mutex "Local\FG_MutexB..." --> Thread --> Mutex "Local\FG_MutexA..." [CYCLE DETECTED]`).
   - With `CpuBomb` running in the background, check `CpuBomb` in the **Rescue** list and click **Rescue: Suspend Selected Hogs** (`15 s`). Show the red countdown banner (`Auto-resuming in 14.5 s...`) and watch it automatically resume (or click **Resume Immediately**).

4. **2:30 – 3:00 | App Profiles, Incident Timeline CSV Export & Benchmark Report**
   - Right-click any process in **Live Monitor** to assign `Boost` / `Restrain` / `Ignore` (persisted in `config.json`).
   - Open **History & Timeline** to show every throttled action, hang diagnosis, rescue, and the earlier **Watchdog crash recovery** logged with timestamps, then click **Export Timeline to CSV**.
   - Show [BENCHMARK_REPORT.md](BENCHMARK_REPORT.md) (`51.4 ms → 0.96 ms` median wakeup delay, `98.1 ms → 54.6 ms` p99 delay at `0.48%` guardian CPU).
