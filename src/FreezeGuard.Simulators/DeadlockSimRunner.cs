using System.Drawing;
using System.Windows.Forms;
using FreezeGuard.Core.Storage;
using FreezeGuard.Engine.Native;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace FreezeGuard.Simulators;

/// <summary>
/// Member 3: True Win32 kernel mutex circular-wait simulator (DeadlockSim).
/// UI Thread acquires Mutex A then waits on Mutex B, while Worker Thread acquires Mutex B then waits on Mutex A,
/// producing a genuine kernel wait-chain cycle detectable by Windows Wait Chain Traversal (GetThreadWaitChain).
/// </summary>
public static class DeadlockSimRunner
{
    public static int Run(bool autoStart, int safetyTimeoutSeconds, RuntimePaths paths)
    {
        int timeoutSec = Math.Clamp(safetyTimeoutSeconds <= 0 ? 22 : safetyTimeoutSeconds, 7, 60);
        var registry = new ChildToolRegistry(paths.ActiveToolsPath);
        int pid = Environment.ProcessId;
        long startTicks = Win32Helpers.GetCurrentProcessStartTimeTicks();
        registry.RegisterTool(pid, startTicks, "DeadlockSim");

        try
        {
            Application.EnableVisualStyles();
            using var form = BuildForm(autoStart, timeoutSec);
            Application.Run(form);
            return 0;
        }
        finally
        {
            registry.UnregisterTool(pid);
        }
    }

    private static Form BuildForm(bool autoStart, int timeoutSec)
    {
        var form = new Form
        {
            Text = $"DeadlockSim — Win32 Mutex Cycle Target (PID {Environment.ProcessId})",
            Size = new Size(490, 235),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(520, 340),
            BackColor = Color.FromArgb(18, 24, 34),
            ForeColor = Color.FromArgb(235, 240, 248),
            Font = new Font("Segoe UI", 9.5f)
        };

        var lblHeader = new Label
        {
            Text = "DeadlockSim — Two-Thread Named Win32 Mutex AB/BA Cycle",
            Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold),
            ForeColor = Color.FromArgb(239, 68, 68),
            Location = new Point(16, 14),
            AutoSize = true
        };

        var lblDesc = new Label
        {
            Text = $"UI Thread locks Local\\FG_MutexA_{Environment.ProcessId} -> waits on FG_MutexB\n" +
                   $"Worker Thread locks Local\\FG_MutexB_{Environment.ProcessId} -> waits on FG_MutexA\n" +
                   $"(Safety auto-break timeout: {timeoutSec}s so window never stays stuck forever)",
            Location = new Point(16, 44),
            Size = new Size(450, 66),
            ForeColor = Color.FromArgb(190, 205, 225)
        };

        var btnDeadlock = new Button
        {
            Text = $"Trigger Win32 Mutex Deadlock ({timeoutSec}s)",
            Location = new Point(16, 126),
            Size = new Size(275, 40),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(185, 28, 28),
            ForeColor = Color.White
        };
        btnDeadlock.FlatAppearance.BorderSize = 0;

        btnDeadlock.Click += (_, _) =>
        {
            lblDesc.Text = $"DEADLOCK ACTIVE ({timeoutSec}s): Open FreezeGuard -> Hang Doctor to view WCT Cycle!";
            form.Refresh();
            ExecuteTwoThreadWin32MutexDeadlock(timeoutSec * 1000);
            lblDesc.Text = "Safety timeout broke the deadlock and released both Win32 mutexes cleanly.";
        };

        form.Controls.AddRange([lblHeader, lblDesc, btnDeadlock]);

        if (autoStart)
        {
            form.Shown += (_, _) =>
            {
                var t = new System.Windows.Forms.Timer { Interval = 300 };
                t.Tick += (_, _) =>
                {
                    t.Stop();
                    ExecuteTwoThreadWin32MutexDeadlock(timeoutSec * 1000);
                    form.Close();
                };
                t.Start();
            };
        }

        return form;
    }

    public static void ExecuteTwoThreadWin32MutexDeadlock(int timeoutMs)
    {
        int pid = Environment.ProcessId;
        string mutexAName = $@"Local\FG_MutexA_{pid}";
        string mutexBName = $@"Local\FG_MutexB_{pid}";

        var hMutexA = PInvoke.CreateMutex(null, false, mutexAName);
        var hMutexB = PInvoke.CreateMutex(null, false, mutexBName);

        using var uiAcquiredA = new ManualResetEventSlim(false);
        using var workerAcquiredB = new ManualResetEventSlim(false);

        try
        {
            var worker = new Thread(() =>
            {
                // Worker acquires Mutex B, waits for UI thread to hold Mutex A, then blocks waiting on Mutex A!
                PInvoke.WaitForSingleObject(hMutexB, uint.MaxValue);
                try
                {
                    workerAcquiredB.Set();
                    uiAcquiredA.Wait();
                    PInvoke.WaitForSingleObject(hMutexA, (uint)(timeoutMs + 500));
                    PInvoke.ReleaseMutex(hMutexA);
                }
                finally
                {
                    PInvoke.ReleaseMutex(hMutexB);
                }
            })
            {
                Name = "DeadlockSim.WorkerB",
                IsBackground = true
            };
            worker.Start();

            // UI Thread acquires Mutex A, waits for Worker to hold Mutex B, then blocks waiting on Mutex B!
            PInvoke.WaitForSingleObject(hMutexA, uint.MaxValue);
            try
            {
                uiAcquiredA.Set();
                workerAcquiredB.Wait();

                // Both threads are now locked in an AB-BA Win32 kernel mutex deadlock!
                PInvoke.WaitForSingleObject(hMutexB, (uint)timeoutMs);
                PInvoke.ReleaseMutex(hMutexB);
            }
            finally
            {
                // Releasing Mutex A unblocks Worker Thread immediately after timeoutMs
                PInvoke.ReleaseMutex(hMutexA);
            }

            worker.Join(TimeSpan.FromSeconds(2));
        }
        finally
        {
            if (!hMutexA.IsNull) PInvoke.CloseHandle(hMutexA);
            if (!hMutexB.IsNull) PInvoke.CloseHandle(hMutexB);
        }
    }
}
