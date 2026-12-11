using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using FreezeGuard.Core.Storage;
using FreezeGuard.Engine.Native;
using Windows.Win32;
using Windows.Win32.System.SystemInformation;

namespace FreezeGuard.Simulators;

/// <summary>
/// Member 4: Bounded physical working-set allocator (MemBomb) with mandatory hard RAM cap,
/// OS physical free-RAM safety floor, and automatic timed release &amp; exit.
/// </summary>
public static class MemBombRunner
{
    private const int ChunkSizeMb = 16;
    private const int PageSize = 4096;

    public static unsafe int Run(int maxMegabytes, int durationSeconds, bool headless, RuntimePaths paths)
    {
        int targetMb = Math.Clamp(maxMegabytes <= 0 ? 512 : maxMegabytes, 32, 16384);
        int maxSec = Math.Clamp(durationSeconds <= 0 ? 30 : durationSeconds, 3, 120);

        var registry = new ChildToolRegistry(paths.ActiveToolsPath);
        int pid = Environment.ProcessId;
        long startTicks = Win32Helpers.GetCurrentProcessStartTimeTicks();
        registry.RegisterTool(pid, startTicks, "MemBomb");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(maxSec));
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        var chunks = new List<byte[]>(targetMb / ChunkSizeMb + 2);
        var chunksLock = new object();
        int allocatedMb = 0;
        string stopNote = "Allocating...";

        // Hard OS safety floor: never allocate if physical available RAM drops below max(640 MB, 7% of Total RAM)
        var allocWorker = new Thread(() =>
        {
            try
            {
                while (!cts.Token.IsCancellationRequested)
                {
                    if (allocatedMb < targetMb)
                    {
                        var ms = new MEMORYSTATUSEX { dwLength = (uint)sizeof(MEMORYSTATUSEX) };
                        if (PInvoke.GlobalMemoryStatusEx(ref ms))
                        {
                            ulong minSafeAvailBytes = Math.Max(640UL * 1024 * 1024, (ulong)(ms.ullTotalPhys * 0.07));
                            if (ms.ullAvailPhys <= minSafeAvailBytes + (ulong)(ChunkSizeMb * 1024 * 1024))
                            {
                                stopNote = $"Hard safety floor reached ({ms.ullAvailPhys / (1024 * 1024)} MB free) — holding safely";
                                Thread.Sleep(250);
                                continue;
                            }
                        }

                        var block = GC.AllocateUninitializedArray<byte>(ChunkSizeMb * 1024 * 1024, pinned: false);
                        // Touch 1 byte per 4 KB page so Windows commits physical Working Set pages
                        for (int offset = 0; offset < block.Length; offset += PageSize)
                        {
                            block[offset] = (byte)((offset >> 12) & 0xFF);
                        }

                        lock (chunksLock)
                        {
                            chunks.Add(block);
                            allocatedMb += ChunkSizeMb;
                        }
                        stopNote = allocatedMb >= targetMb
                            ? $"Target cap {allocatedMb} MB reached — holding until auto-stop"
                            : $"Committed {allocatedMb} / {targetMb} MB";

                        Thread.Sleep(60);
                    }
                    else
                    {
                        // Lightly sweep a few pages periodically to keep pages active in working set
                        lock (chunksLock)
                        {
                            foreach (var block in chunks)
                            {
                                if (cts.Token.IsCancellationRequested) break;
                                block[0] ^= 1;
                            }
                        }
                        Thread.Sleep(300);
                    }
                }
            }
            catch (OutOfMemoryException)
            {
                stopNote = "CLR memory limit reached — holding safely until auto-stop";
            }
        })
        {
            Name = "MemBomb.Allocator",
            IsBackground = true
        };
        allocWorker.Start();

        try
        {
            if (headless)
            {
                cts.Token.WaitHandle.WaitOne();
            }
            else
            {
                Application.EnableVisualStyles();
                var sw = Stopwatch.StartNew();
                using var form = new Form
                {
                    Text = $"MemBomb (PID {Environment.ProcessId})",
                    Size = new Size(440, 205),
                    FormBorderStyle = FormBorderStyle.FixedDialog,
                    MaximizeBox = false,
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(60, 290),
                    BackColor = Color.FromArgb(18, 24, 34),
                    ForeColor = Color.FromArgb(235, 240, 248),
                    Font = new Font("Segoe UI", 9.5f)
                };

                var lblTitle = new Label
                {
                    Text = $"MemBomb — Hard Cap: {targetMb} MB | Auto-Stop: {maxSec}s",
                    Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold),
                    ForeColor = Color.FromArgb(56, 189, 248),
                    Location = new Point(16, 14),
                    AutoSize = true
                };

                var lblInfo = new Label
                {
                    Text = "Initializing physical page touch...",
                    Location = new Point(16, 46),
                    Size = new Size(395, 62),
                    ForeColor = Color.FromArgb(200, 212, 228)
                };

                var btnStop = new Button
                {
                    Text = "Release RAM & Exit",
                    Location = new Point(16, 118),
                    Size = new Size(160, 34),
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

                form.Controls.AddRange([lblTitle, lblInfo, btnStop]);

                var timer = new System.Windows.Forms.Timer { Interval = 350 };
                timer.Tick += (_, _) =>
                {
                    if (cts.IsCancellationRequested)
                    {
                        timer.Stop();
                        form.Close();
                        return;
                    }
                    int rem = Math.Max(0, maxSec - (int)sw.Elapsed.TotalSeconds);
                    lblInfo.Text = $"{stopNote}\nCommitted Chunks: {allocatedMb} MB | Auto-release in {rem}s";
                };
                form.FormClosing += (_, _) =>
                {
                    timer.Stop();
                    cts.Cancel();
                };
                timer.Start();
                Application.Run(form);
            }
            return 0;
        }
        finally
        {
            cts.Cancel();
            allocWorker.Join(TimeSpan.FromMilliseconds(300));
            lock (chunksLock)
            {
                chunks.Clear();
            }
            GC.Collect();
            registry.UnregisterTool(pid);
        }
    }
}
