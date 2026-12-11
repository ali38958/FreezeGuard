# FreezeGuard — User-Mode Windows Responsiveness Guardian

**FreezeGuard** is a lightweight, user-mode Windows responsiveness guardian built in **C# (.NET 8, `win-x64`)** using **WinForms**, **CsWin32**, and an atomic **Write-Ahead JSON Journal**, packaged into **one self-contained ReadyToRun executable (`FreezeGuard.exe`)**.

It keeps the application the user is actively working in—and the rest of the Windows desktop—responsive under heavy CPU and memory contention by acting early, transparently, and **100% reversibly**.

---

## Key Capabilities & OS Guarantees

- **Strict User-Mode & Reversible Scope:** Uses documented user-mode Win32 APIs via `CsWin32` (`OpenProcess`, `SetPriorityClass`, `SetProcessInformation` for `ProcessPowerThrottling`/EcoQoS and `ProcessMemoryPriority`, `SetProcessAffinityMask`, `SetProcessWorkingSetSizeEx`, `IsHungAppWindow`, `GetThreadWaitChain`, `SHQueryUserNotificationState`, `GetLastInputInfo`, `GetSystemPowerStatus`, `RegisterHotKey`) plus `NtSuspendProcess`/`NtResumeProcess` solely for user-approved temporary Rescue.
  - *Explicitly excluded:* Kernel drivers, ETW, automatic process killing, Job Objects, background working-set trimming (`EmptyWorkingSet`), and DLL injection.
- **Adaptive Low-Overhead Sampler:** Polls system & per-process CPU%, physical RAM, page-fault deltas, and I/O deltas every **2,000 ms** when calm, relaxes to **5,000 ms** when the user is idle (`>= 60 s`), and accelerates to **500 ms** when alerted—while running FreezeGuard's own process in Windows **EcoQoS**.
- **50 ms Scheduler Latency Probe & Early Warning:** A normal-priority probe thread sleeps `50 ms` and measures OS ready-queue wakeup overshoot. Alerts when **any** threshold holds for **3.0 s** (`Total CPU > 85%`, `Available RAM < 15%`, or `Overshoot > 50 ms`; hot-reloaded from `config.json` with automatic corrupt-file `.bad-*` backup recovery).
- **Multi-Layer Process Safety Guard:**
  - Never throttles or suspends the **active foreground app** (auto-restores immediately if the user Alt-Tabs into a throttled app), Windows system processes, Session `0` services, shell (`explorer.exe`), input, audio (`audiodg.exe`), security/Defender (`MsMpEng.exe`), `C:\Windows\` binaries, or FreezeGuard itself.
  - **TOCTOU-Free PID Reuse Protection:** Every process handle opened verifies `(PID, CreationTimeUtcTicks)` **on that open kernel `HANDLE`** before applying or restoring any OS setting. A recycled PID is never touched.
- **Staged Background Mitigation & Auto-Restore:**
  1. **Stage 1:** `BelowNormal` priority + `EcoQoS` (`PROCESS_POWER_THROTTLING_EXECUTION_SPEED`)
  2. **Stage 2:** `Low` memory priority (`MEMORY_PRIORITY_LOW`)
  3. **Stage 3:** CPU affinity mask reserving **1 logical core free** for Windows, DWM, input, and the active app
  - Automatically restores all baselines after **15 s** of calm, on manual **Restore All**, on clean exit, on sleep/lock/logoff, on `--restore`, at next startup, and via `--watchdog <enginePid>` if the engine stalls or dies.
- **Availability, Trust & User Engagement Features:**
  - **First-Run Learning Mode (`48 h` default):** Runs in simulation-only mode first, previews every decision, and then asks *"Enable Live Protection"* or *"Stay in Dry-Run"*.
  - **One-Click Undo & "Never Touch This App":** Every floating action toast (`ActionToastForm`), Live Action feed row, and History row supports instant `[Undo]` (with a 90 s re-throttle cooldown) and one-click `[Never Touch]` (`Ignore` profile).
  - **Global Panic Hotkey (`Ctrl+Alt+Shift+F`):** Restores all modified processes to baseline and pauses FreezeGuard immediately from any app.
  - **Mutual Watchdog Supervision & Heartbeat:** Engine monitors and respawns the Watchdog if exited; Watchdog monitors the Engine kernel handle + zero-disk `MemoryMappedFile` heartbeat (restores immediately on stall or crash, enforces 30 s Rescue deadlines, and can auto-relaunch `FreezeGuard.exe --tray` with a 3-in-5-min crash-loop guard).
  - **Auto-Yield Context Modes:** Queries Windows notification & power state (`SHQueryUserNotificationState` / `GetSystemPowerStatus`) to automatically quiet non-critical toasts and shift to `Light` mode during D3D fullscreen **Gaming**, **Presentation** mode, and **Battery Saver**, plus configurable **Quiet Hours**.
  - **Impact & Safety Trust Hub:** 7-day empirical **Impact Receipt** (episodes eased, median time-to-relief, before/after scheduler overshoot, `"Prove It On My PC"` self-test), **Smart Profile Suggestions** learned from history, live **Currently Modified Processes** inspector, and searchable **Never-Touch Protected Catalog**.
  - **Tray Flyout & Dark/Light Fluent Theme:** Single left-click on the tray shield opens a compact **Tray Flyout** (`Pause 1 h`, `Dry-Run`, `Restore All`, live context & metrics); **Dark** and **Light** Fluent themes switch live across all 6 tabs and DWM titlebar.
  - **Hang Doctor + Plain-English Advice + Rescue:** Detects `(Not Responding)` windows via `IsHungAppWindow`, inspects kernel wait graphs via Win32 **Wait Chain Traversal (`GetThreadWaitChain`)**, classifies hangs (`Busy`, `Waiting on disk`, `Low memory`, `Possible deadlock`, `Unknown`), renders plain-English advice + copyable trace report, and offers user-approved **Rescue** suspension (`<= 30 s` hard cap).
  - **Rotated Audit Logs & Per-User Installer:** Automatically rotates `history.jsonl` / `episodes.jsonl`, migrates WAL journal schemas (`v1 → v2`), supports HKCU `Start with Windows`, and ships with `scripts/Install-FreezeGuard.ps1` and `scripts/Uninstall-FreezeGuard.ps1`.

---

## Team of 4 Module Ownership (Viva Guide)

| Member | Module Namespace & Key Files | Viva Core Talking Points |
|---|---|---|
| **Member 1** | `FreezeGuard.Engine.Monitoring` (`Win32SystemSampler.cs`, `SchedulerLatencyProbe.cs`, `EarlyWarningEvaluator.cs`, `SystemContextMonitor.cs`), `GuardConfig.cs` | `GetSystemTimes` delta math (`Kernel` includes `Idle`), `Toolhelp32` + `PROCESS_QUERY_LIMITED_INFORMATION` zero-bloat sampling, 50 ms probe at `ThreadPriority.Normal`, `SHQueryUserNotificationState` + `GetLastInputInfo` context yielding, `config.json` hot-reload + `.bad-*` backup recovery. |
| **Member 2** | `FreezeGuard.Engine.Mitigation` (`ProcessSafetyPolicy.cs`, `WriteAheadJournal.cs`, `Win32ProcessMutator.cs`, `StagedMitigationController.cs`, `JournalRestorer.cs`, `WatchdogRunner.cs`, `EngineHeartbeatChannel.cs`, `RescueCoordinator.cs`) | Write-Ahead Logging (`FileOptions.WriteThrough` + atomic rename + `AbandonedMutexException` recovery + v1→v2 schema migration), pinning kernel `EPROCESS` via open `HANDLE` to defeat PID-reuse TOCTOU races, zero-disk `MemoryMappedFile` heartbeat stall recovery & mutual Watchdog supervision, 90 s Undo cooldown. |
| **Member 3** | `FreezeGuard.Engine.Diagnostics` (`WaitChainAnalyzer.cs`, `HangDoctorService.cs`), `HangAdvisor.cs`, `HangSimRunner.cs`, `DeadlockSimRunner.cs` | How Windows determines `IsHungAppWindow` (~5 s without message pump), synchronous WCT sessions (`OpenThreadWaitChainSession` / `GetThreadWaitChain`), two-thread named Win32 mutex (`CreateMutexW`) AB/BA Coffman circular wait detection, plain-English Hang advice & copyable trace report. |
| **Member 4** | `FreezeGuard.App.UI` (`MainDashboardForm.cs`, `TrayApplicationContext.cs`, `TrayFlyoutForm.cs`, `ActionToastForm.cs`, `SparklineMetricCard.cs`, `DarkTheme.cs`), `ImpactTracker.cs`, `ProfileSuggestionEngine.cs`, `LearningModeEvaluator.cs`, `CpuBombRunner.cs`, `MemBombRunner.cs`, `LatencyProbeTool.cs`, `BenchmarkRunner.cs` | Double-buffered Dark/Light Fluent WinForms + DWM titlebar, `WS_EX_NOACTIVATE` floating Undo/Never-Touch toasts, Tray Flyout, Global `RegisterHotKey` Panic Stop, Impact Receipt & Time-to-Relief tracking, full-run zero-warmup-exclusion empirical benchmarking. |

---

## Real Empirical Benchmark Results (5 Runs OFF vs. 5 Runs ON, Zero Warmup Exclusion)

Measured on an **8-logical-processor Windows 10 x64 (`Build 19045`)** system under heavy CPU contention (`2 x CpuBomb` = **16 spinning threads** oversubscribing 8 logical cores, `12 s` per trial, **`0.0 s` warmup exclusion**, `15 ms` wakeup probe logged to `benchmarks/latency_*.csv`; see [BENCHMARK_REPORT.md](BENCHMARK_REPORT.md)):

| Metric | FreezeGuard OFF (5 Runs) | FreezeGuard ON (5 Runs) | Delta |
|---|---:|---:|---:|
| **Full-Run Median Wakeup Delay (p50)** | `53.566 ms` | **`15.443 ms`** | **-71.2% delay** |
| **Full-Run 99th Percentile Delay (p99)** | `124.993 ms` | **`102.278 ms`** | **-18.2% tail delay** |
| **Post-Relief Steady-State (p50 / p99)** | — | **`1.028 ms / 18.911 ms`** | Steady-state relief |
| **Dropped 60Hz Frame Rate (>16.6 ms)** | `78.4 %` | **`49.8 %`** | **-28.6 pts** |
| **Median Time-to-Relief** | — | **`9.61 s`** | From load onset |
| **Guardian Mean CPU%** | `0.00 %` (Paused) | **`0.65 %`** | Ultra-low overhead |
| **Guardian Mean Working Set** | — | **`153.8 MB`** | Self-contained R2R |

> **Benchmark Transparency Caveats:**
> 1. **Zero Warmup Exclusion:** Every sample from `t = 0 s` (including the initial detection/escalation ramp) is included in the primary `OFF` vs. `ON` full-run medians so detection latency is never hidden; post-relief steady-state latency is reported separately.
> 2. **Measurement Model:** `LatencyProbe` measures `Thread.Sleep(15)` wakeup overshoot under heavy CPU oversubscription (`2 x LogicalCores` threads); lower overshoot reflects faster OS scheduler dispatch once background hogs move to `BelowNormal + EcoQoS`, rather than GPU/disk I/O frame timing.

---

## Build, Test, Install & Single-Exe Publish

```powershell
# 1. Run all 33 automated unit & OS integration tests
dotnet test

# 2. Publish the single self-contained ReadyToRun win-x64 executable (outputs publish\FreezeGuard.exe)
dotnet publish src\FreezeGuard.App\FreezeGuard.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:PublishReadyToRun=true -p:DebugType=embedded -o publish

# 3. (Optional) Install per-user to %LOCALAPPDATA%\FreezeGuard with Start Menu shortcut & auto-start
.\scripts\Install-FreezeGuard.ps1 -AutoStart -LaunchNow
```

### CLI Reference (All Modes Built Into `FreezeGuard.exe`)

```powershell
.\publish\FreezeGuard.exe                          # Launch System Tray + Fluent Dashboard
.\publish\FreezeGuard.exe --tray                   # Start minimized in System Tray
.\publish\FreezeGuard.exe --restore                # Restore all journaled process settings immediately
.\publish\FreezeGuard.exe --watchdog <enginePid>   # Crash-recovery watchdog (spawned automatically by Engine)
.\publish\FreezeGuard.exe --benchmark [--runs 5]   # Run full-run 5-OFF vs. 5-ON benchmark + CSV/Markdown report
.\publish\FreezeGuard.exe --snapshot-ui <dir>      # Render all UI views (Dark/Light, Flyout, Toast) to PNGs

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

1. **0:00 – 0:35 | First-Run Learning Mode & Dry-Run Proof**
   - Launch `publish\FreezeGuard.exe` (and open Windows Task Manager side-by-side).
   - Point out the top **Learning Mode** banner (*simulating only first to earn trust*) and single-click the tray icon to show the **Tray Flyout** (`Context: Work`, live metrics, `Pause 1 h`, `Restore`).
   - Open **Test Lab & Benchmark** and click **Launch CpuBomb**. Watch **Live Monitor** enter `LEARNING • 500ms` and log what it *would* throttle and why—while `CpuBomb`'s own window confirms its OS priority is still `Normal`.

2. **0:35 – 1:30 | Live Staged Throttling, 1-Click Undo & Mutual Watchdog Recovery**
   - Click **Switch to Live Now** on the banner. Within 1 tick, `CpuBomb` drops to **`BelowNormal` + `EcoQoS` (Stage 1)**, escalates to **`Stage 2`** and **`Stage 3 (1 Core Free)`**, and triggers a floating non-stealing toast with **`[Undo]`** and **`[Never Touch]`** buttons. Note `CpuBomb` continues running—it is never killed.
   - Open **Impact & Safety** to show the live **Safety Shield** (exact before/after baselines), **Impact Receipt**, and **Protected Processes** catalog.
   - **Crash-Safety & Mutual Supervision Proof:** Force-kill the Engine PID in Task Manager (`End Task` or `Stop-Process -Force`) while `CpuBomb` is throttled. Watch `CpuBomb` jump right back to **`Normal (8/8 cores)`** within `< 1 second`, and watch `--watchdog` automatically relaunch `FreezeGuard.exe --tray`! (Also show **`Ctrl+Alt+Shift+F`** Panic Stop.)

3. **1:30 – 2:30 | Hang Doctor (Wait Chain Traversal) & 30 s Rescue**
   - Open **Test Lab & Benchmark** → click **Open Win32 Mutex DeadlockSim** → **Trigger Win32 Mutex Deadlock**.
   - Switch to **Hang Doctor & Rescue**: select `DeadlockSim` to show **`[POSSIBLE DEADLOCK]`**, the **Plain-English Advice** card, and live kernel WCT evidence (`Thread --> Mutex "Local\FG_MutexB..." --> Thread --> Mutex "Local\FG_MutexA..." [CYCLE DETECTED]`), plus **Copy WCT Report**.
   - With `CpuBomb` running, select it in **Rescue** and trigger a `15 s` user-approved suspend—show the red countdown banner and auto-resume (or **Resume Immediately**).

4. **2:30 – 3:00 | Profiles, History CSV Export & Honest Benchmark Report**
   - Open **Profiles & Settings** to show HKCU Start with Windows, Auto-Context yielding, Quiet Hours, Light/Dark theme toggle, and hot-reloaded `config.json`.
   - Open **History & Timeline** → **Export Timeline to CSV**, and present [BENCHMARK_REPORT.md](BENCHMARK_REPORT.md) (`53.6 ms → 15.4 ms` full-run median delay, `1.03 ms` steady-state relief, `78.4% → 49.8%` dropped frames at `0.65%` guardian CPU).
