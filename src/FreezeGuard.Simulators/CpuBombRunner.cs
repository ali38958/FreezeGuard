using System.Diagnostics;
using System.Drawing;
using System.Numerics;
using System.Windows.Forms;
using FreezeGuard.Core.Storage;
using FreezeGuard.Engine.Mitigation;
using FreezeGuard.Engine.Native;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace FreezeGuard.Simulators;

/// <summary>
/// Member 4: Safe, bounded multi-threaded CPU load generator (CpuBomb).
/// Never runs forever (enforces hard max auto-stop duration) and displays live OS priority &amp; affinity when windowed.
/// </summary>
public static class CpuBombRunner
{
    public static int Run(int threadCount, int durationSeconds, bool headless, RuntimePaths paths)
    {
        int workers = Math.Clamp(threadCount <= 0 ? Environment.ProcessorCount : threadCount, 1, 128);
        int maxSec = Math.Clamp(durationSeconds <= 0 ? 45 : durationSeconds, 2, 300);

        var registry = new ChildToolRegistry(paths.ActiveToolsPath);
        int pid = Environment.ProcessId;
        long startTicks = Win32Helpers.GetCurrentProcessStartTimeTicks();
        registry.RegisterTool(pid, startTicks, "CpuBomb");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(maxSec));
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        var threads = new Thread[workers];
        for (int i = 0; i < workers; i++)
        {
            threads[i] = new Thread(() => SpinWorker(cts.Token))
            {
                Name = $"CpuBomb.Worker.{i}",
                IsBackground = true,
                Priority = ThreadPriority.Normal
            };
            threads[i].Start();
        }

        try
        {
            if (headless)
            {
                cts.Token.WaitHandle.WaitOne();
            }
            else
            {
                RunStatusWindow(workers, maxSec, cts);
            }
            return 0;
        }
        finally
        {
            cts.Cancel();
            foreach (var t in threads)
                t.Join(TimeSpan.FromMilliseconds(200));
            registry.UnregisterTool(pid);
        }
    }

    private static void SpinWorker(CancellationToken token)
    {
        double acc = 1.000001;
        long iter = 0;
        while (!token.IsCancellationRequested)
        {
            // Pure user-mode floating-point + integer ALU work without syscalls
            for (int k = 0; k < 250_000; k++)
            {
                acc = (acc * 1.0000003) + 0.0000007;
                if (acc > 1_000_000.0) acc = 1.000001;
            }
            iter++;
            if ((iter & 7) == 0 && token.IsCancellationRequested)
                break;
        }
        GC.KeepAlive(acc);
    }

    private static unsafe void RunStatusWindow(int workers, int durationSeconds, CancellationTokenSource cts)
    {
        Application.EnableVisualStyles();
        var started = Stopwatch.StartNew();

        using var form = new Form
        {
            Text = $"CpuBomb (PID {Environment.ProcessId})",
            Size = new Size(430, 210),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(60, 60),
            BackColor = Color.FromArgb(18, 24, 34),
            ForeColor = Color.FromArgb(235, 240, 248),
            Font = new Font("Segoe UI", 9.5f)
        };

        var lblTitle = new Label
        {
            Text = $"CpuBomb Active — {workers} Worker Threads Spinning",
            Font = new Font("Segoe UI Semibold", 10.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(245, 158, 11),
            Location = new Point(16, 14),
            AutoSize = true
        };

        var lblState = new Label
        {
            Text = "Sampling live OS priority & affinity...",
            Location = new Point(16, 46),
            Size = new Size(385, 64),
            ForeColor = Color.FromArgb(200, 212, 228)
        };

        var btnStop = new Button
        {
            Text = "Stop CpuBomb",
            Location = new Point(16, 120),
            Size = new Size(140, 34),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(220, 38, 38),
            ForeColor = Color.White
        };
        btnStop.FlatAppearance.BorderSize = 0;
        btnStop.Click += (_, _) =>
        {
            cts.Cancel();
            form.Close();
        };

        form.Controls.AddRange([lblTitle, lblState, btnStop]);

        var timer = new System.Windows.Forms.Timer { Interval = 400 };
        timer.Tick += (_, _) =>
        {
            if (cts.IsCancellationRequested)
            {
                timer.Stop();
                form.Close();
                return;
            }

            var hCur = PInvoke.GetCurrentProcess();
            uint prio = PInvoke.GetPriorityClass(hCur);
            nuint procAff = 0, sysAff = 0;
            PInvoke.GetProcessAffinityMask(hCur, &procAff, &sysAff);
            int allowedCores = BitOperations.PopCount(procAff);
            int totalCores = BitOperations.PopCount(sysAff);
            int rem = Math.Max(0, durationSeconds - (int)started.Elapsed.TotalSeconds);

            lblState.Text =
                $"Live OS Priority: {Win32ProcessMutator.FormatPriority(prio)}\n" +
                $"Allowed Logical Cores: {allowedCores} / {totalCores} (Mask 0x{(ulong)procAff:X})\n" +
                $"Auto-stop countdown: {rem}s remaining";
        };
        form.FormClosing += (_, _) =>
        {
            timer.Stop();
            cts.Cancel();
        };

        timer.Start();
        Application.Run(form);
    }
}
