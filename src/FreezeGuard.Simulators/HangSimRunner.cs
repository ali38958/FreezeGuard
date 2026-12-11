using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using FreezeGuard.Core.Storage;
using FreezeGuard.Engine.Native;

namespace FreezeGuard.Simulators;

/// <summary>
/// Member 3: Controlled UI-thread hang simulator (HangSim) supporting Busy CPU hangs,
/// Synchronous Disk I/O hangs, and Blocked Sleep hangs so Hang Doctor can diagnose real hung windows.
/// </summary>
public static class HangSimRunner
{
    public static int Run(string? autoMode, int hangSeconds, RuntimePaths paths)
    {
        int durationSec = Math.Clamp(hangSeconds <= 0 ? 12 : hangSeconds, 6, 45);
        var registry = new ChildToolRegistry(paths.ActiveToolsPath);
        int pid = Environment.ProcessId;
        long startTicks = Win32Helpers.GetCurrentProcessStartTimeTicks();
        registry.RegisterTool(pid, startTicks, "HangSim");

        try
        {
            Application.EnableVisualStyles();
            using var form = BuildForm(autoMode, durationSec);
            Application.Run(form);
            return 0;
        }
        finally
        {
            registry.UnregisterTool(pid);
        }
    }

    private static Form BuildForm(string? autoMode, int durationSec)
    {
        var form = new Form
        {
            Text = $"HangSim — UI Hang Target (PID {Environment.ProcessId})",
            Size = new Size(470, 260),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(520, 60),
            BackColor = Color.FromArgb(18, 24, 34),
            ForeColor = Color.FromArgb(235, 240, 248),
            Font = new Font("Segoe UI", 9.5f)
        };

        var lblHeader = new Label
        {
            Text = "HangSim — Trigger Controlled UI-Thread Hangs (>5s = Not Responding)",
            Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(248, 113, 113),
            Location = new Point(16, 14),
            AutoSize = true
        };

        var lblStatus = new Label
        {
            Text = "Status: Responsive (Message pump active). Pick a hang scenario below:",
            Location = new Point(16, 42),
            Size = new Size(425, 42),
            ForeColor = Color.FromArgb(190, 205, 225)
        };

        var btnBusy = CreateActionButton($"1. CPU Busy Hang ({durationSec}s)", new Point(16, 94), Color.FromArgb(217, 119, 6));
        var btnDisk = CreateActionButton($"2. Disk I/O Hang ({durationSec}s)", new Point(232, 94), Color.FromArgb(37, 99, 235));
        var btnSleep = CreateActionButton($"3. Silent Block Hang ({durationSec}s)", new Point(16, 142), Color.FromArgb(71, 85, 105));

        btnBusy.Click += (_, _) =>
        {
            lblStatus.Text = $"Blocking UI thread with tight CPU loop for {durationSec}s... (Hang Doctor -> Busy)";
            form.Refresh();
            SimulateBusyUiHang(durationSec);
            lblStatus.Text = "Recovered from CPU Busy Hang! UI message pump responsive again.";
        };

        btnDisk.Click += (_, _) =>
        {
            lblStatus.Text = $"Blocking UI thread with synchronous flushed Disk I/O for {durationSec}s... (Hang Doctor -> Waiting on disk)";
            form.Refresh();
            SimulateDiskUiHang(durationSec);
            lblStatus.Text = "Recovered from Disk I/O Hang! Temp file cleaned up.";
        };

        btnSleep.Click += (_, _) =>
        {
            lblStatus.Text = $"Blocking UI thread silently for {durationSec}s... (Hang Doctor -> Unknown / Low memory)";
            form.Refresh();
            Thread.Sleep(TimeSpan.FromSeconds(durationSec));
            lblStatus.Text = "Recovered from Silent Block Hang!";
        };

        form.Controls.AddRange([lblHeader, lblStatus, btnBusy, btnDisk, btnSleep]);

        if (!string.IsNullOrWhiteSpace(autoMode))
        {
            form.Shown += (_, _) =>
            {
                var startTimer = new System.Windows.Forms.Timer { Interval = 350 };
                startTimer.Tick += (_, _) =>
                {
                    startTimer.Stop();
                    switch (autoMode.Trim().ToLowerInvariant())
                    {
                        case "busy":
                            SimulateBusyUiHang(durationSec);
                            break;
                        case "disk":
                            SimulateDiskUiHang(durationSec);
                            break;
                        default:
                            Thread.Sleep(TimeSpan.FromSeconds(durationSec));
                            break;
                    }
                    form.Close();
                };
                startTimer.Start();
            };
        }

        return form;
    }

    private static void SimulateBusyUiHang(int seconds)
    {
        // Pump explicit input message so Windows marks window non-responsive after ~5s without message retrieval
        var sw = Stopwatch.StartNew();
        double val = 1.1;
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            for (int i = 0; i < 500_000; i++)
            {
                val = (val * 1.000001) + 0.000003;
                if (val > 999999.0) val = 1.1;
            }
        }
        GC.KeepAlive(val);
    }

    private static void SimulateDiskUiHang(int seconds)
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"FreezeGuard_HangSimDisk_{Environment.ProcessId}.bin");
        var buffer = new byte[256 * 1024]; // 256 KB synchronous WriteThrough blocks
        Random.Shared.NextBytes(buffer);

        try
        {
            var sw = Stopwatch.StartNew();
            using var fs = new FileStream(
                tempFile,
                FileMode.Create,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.WriteThrough | FileOptions.RandomAccess);

            long offset = 0;
            while (sw.Elapsed.TotalSeconds < seconds)
            {
                fs.Position = offset;
                fs.Write(buffer, 0, buffer.Length);
                fs.Flush(flushToDisk: true);

                fs.Position = 0;
                _ = fs.Read(buffer, 0, buffer.Length);

                offset = (offset + buffer.Length) % (16L * 1024 * 1024);
            }
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    private static Button CreateActionButton(string text, Point location, Color backColor)
    {
        var b = new Button
        {
            Text = text,
            Location = location,
            Size = new Size(204, 38),
            FlatStyle = FlatStyle.Flat,
            BackColor = backColor,
            ForeColor = Color.White
        };
        b.FlatAppearance.BorderSize = 0;
        return b;
    }
}
