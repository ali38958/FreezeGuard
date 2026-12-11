# Freeze Guard: build spec (team of 4)

Give this to your coding agent together with PLAN.md. **Where they differ, this file wins.**

## Goal
Keep the app the user is working in, and the rest of Windows, responsive under heavy load. Reduce "Not Responding" cases by acting early, with every change reversible. It cannot fix bugs, crashes or a deadlocked app.

## Team features (build after the core works)
These override "Out of scope" and "Never the foreground app" below where they conflict. Foreground boosts are allowed; throttling the foreground app is not.
- **Foreground boost:** AboveNormal priority and a minimum working set for the active app. Never High or Realtime.
- **Headroom:** if the active app itself saturates the CPU, offer to leave one core free for Windows. Ask first.
- **App profiles:** per app Boost / Normal / Restrain / Ignore; global Light / Balanced / Aggressive modes.
- **Hang doctor:** detect "Not Responding" and label it Busy, Waiting on disk, Low memory, Possible deadlock or Unknown. Use Wait Chain Traversal; show the evidence.
- **Rescue button:** while an app is hung, suspend selected hogs for at most 30 s, then auto-resume. User approved; protected processes excluded. Journal it like any other change.
- **History:** dashboard with a timeline of incidents and actions, CSV export.
- **More test tools:** HangSim and DeadlockSim (Win32 mutexes).

## Team split
| Member | Owns |
|---|---|
| 1 | Sampler, early warning, thresholds, profiles |
| 2 | Actions, journal, restore, watchdog, rescue |
| 3 | Hang doctor, HangSim, DeadlockSim |
| 4 | UI, history, CpuBomb, MemBomb, benchmark |

Agree on shared interfaces first (snapshot, diagnosis, action record). Each member must be able to explain their module in the viva.

## Stack
C# .NET 8, x64, WinForms tray, CsWin32, JSON journal, one self-contained exe. User mode only.

## In scope
1. **Sampler:** per-process CPU% and working set, total CPU, available RAM. Every 2 s when calm, 500 ms when alerted.
2. **Early warning:** a probe thread sleeps 50 ms and measures the overshoot. Alert on any of these for 3 s: total CPU > 85%, available RAM < 15%, overshoot > 50 ms. Keep thresholds in config.json.
3. **Target:** background processes using > 25% of total CPU, or the largest working set when RAM is low. Never the foreground app, Windows system processes, shell, audio, security software or Freeze Guard.
4. **Actions, in order:** BelowNormal priority + EcoQoS, then low memory priority, then CPU affinity that leaves one logical core free.
5. **Undo:** write PID, process start time and original values to the journal BEFORE each change. Restore after 15 s calm, on exit, on `--restore`, and at next startup.
6. **Watchdog:** `--watchdog <enginePid>` runs the restore if the engine dies.
7. **UI:** tray icon, Pause, Restore all, Dry-run toggle, live action log with the reason for each action.
8. **Test tools:** CpuBomb, MemBomb (hard RAM limit and auto-stop), LatencyProbe that logs to CSV.

## Out of scope
Driver, ETW, automatic kill, Job Objects, working set trimming, DLL injection.

## Core build order (each step must run before the next)
**Day 1**
1. Tray skeleton, sampler, live log. CPU and RAM roughly match Task Manager.
2. Journal and `--restore`.
3. Priority action in dry-run, then live.

**Day 2**
4. Early warning, other actions, watchdog.
5. Test tools.
6. Benchmark: 5 runs off and 5 runs on. Report median and p99 delay, guardian CPU% and RAM.
7. Publish the single exe and write a README with a 3-minute demo.

## Acceptance tests
- [ ] Force-kill the engine while it is throttling: all values are restored.
- [ ] A reused PID is never modified.
- [ ] Protected processes are never touched; the foreground app is never throttled.
- [ ] Suspended processes resume after 30 s, or when the engine is killed.
- [ ] CpuBomb still runs; it is not killed.
- [ ] Benchmark numbers come from real runs. If there is no improvement, say so.

## Agent rules
Run tests in a VM or Windows Sandbox. Show test output after each step. Do not add out-of-scope features.
