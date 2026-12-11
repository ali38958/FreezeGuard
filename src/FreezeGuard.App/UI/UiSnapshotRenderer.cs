using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using FreezeGuard.Core.Configuration;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Core.Services;
using FreezeGuard.Core.Storage;
using FreezeGuard.Engine;
using FreezeGuard.Engine.Mitigation;

namespace FreezeGuard.App.UI;

/// <summary>
/// Renders every Dashboard tab (Dark &amp; Light), TrayFlyoutForm, ActionToastForm, and Tray Icons
/// to PNG images (--snapshot-ui &lt;dir&gt;) for automated visual layout/contrast/DPI inspection.
/// </summary>
internal static class UiSnapshotRenderer
{
    public static int RenderAllToDirectory(string outputDir, RuntimePaths paths)
    {
        Directory.CreateDirectory(outputDir);
        ApplicationConfiguration.Initialize();

        using var host = new FreezeGuardHost(paths);
        // Populate realistic synthetic state so cards, sparklines, tables, banners, and advice render realistically
        var sampleState = BuildSyntheticSnapshotState(host);

        using var form = new MainDashboardForm(host, () => { });
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-3200, -3200);
        form.ShowInTaskbar = false;
        form.AllowTrueClose = true;
        form.Show();
        _ = form.Handle;

        // Seed 20 sparkline points so sparklines render real curves
        for (int i = 0; i < 20; i++)
        {
            double cpu = 32 + 45 * Math.Sin(i * 0.35) + (i > 12 ? 25 : 0);
            double ram = 46 - i * 1.1;
            double ov = i > 12 ? 58 - (i - 12) * 5.0 : 4.2 + (i % 4);
            var s = sampleState with
            {
                Snapshot = sampleState.Snapshot with
                {
                    TotalCpuPercent = Math.Clamp(cpu, 8, 97),
                    AvailableRamPercent = Math.Clamp(ram, 12, 75),
                    SchedulerOvershootMs = Math.Max(0.8, ov)
                }
            };
            form.SelectPage(0);
            form.RenderTickState(s);
        }

        // Seed action feed rows
        form.PrependLiveActionRow(new ActionRecord(
            Guid.NewGuid(), DateTimeOffset.UtcNow.AddSeconds(-4), ActionKind.ThrottleStage1, false,
            13324, 100, "FreezeGuard.exe [CpuBomb]",
            "Applied BelowNormal priority + EcoQoS to CpuBomb (PID 13324)",
            "Total CPU 93.4% > 85% for 3.1s | bg hog 64.2% CPU", "Normal", "BelowNormal + EcoQoS", true));

        // Capture all 6 tabs in Dark Theme
        string[] tabNames = ["tab0_live_dark", "tab1_impact_safety_dark", "tab2_hang_doctor_dark", "tab3_profiles_settings_dark", "tab4_history_dark", "tab5_testlab_dark"];
        for (int i = 0; i < 6; i++)
        {
            form.SelectPage(i);
            form.RenderTickState(sampleState);
            Application.DoEvents();
            CaptureControlToPng(form, Path.Combine(outputDir, $"{tabNames[i]}.png"));
        }

        // Capture Tab 0 & Tab 1 in Light Theme
        form.ApplyThemePreference(lightTheme: true);
        form.SelectPage(0);
        form.RenderTickState(sampleState);
        Application.DoEvents();
        CaptureControlToPng(form, Path.Combine(outputDir, "tab0_live_light.png"));

        form.SelectPage(1);
        form.RenderTickState(sampleState);
        Application.DoEvents();
        CaptureControlToPng(form, Path.Combine(outputDir, "tab1_impact_safety_light.png"));

        form.ApplyThemePreference(lightTheme: false);

        // Capture Tray Flyout
        using (var flyout = new TrayFlyoutForm(host, () => { }) { PinForSnapshot = true })
        {
            flyout.Location = new Point(-3200, -2000);
            flyout.Show();
            flyout.RefreshFromState(sampleState);
            Application.DoEvents();
            CaptureControlToPng(flyout, Path.Combine(outputDir, "tray_flyout.png"));
            flyout.Close();
        }

        // Capture Action Toast
        var toastReq = new ToastRequest(
            ToastKind.Mitigation,
            "FreezeGuard Protected Responsiveness",
            "CpuBomb (PID 13324) was heavy in the background — eased (BelowNormal + EcoQoS).",
            13324, 100, "CpuBomb", false);
        using (var toast = new ActionToastForm(toastReq, _ => { }, _ => { }, () => { }, () => { }, () => { }, () => { }))
        {
            toast.Location = new Point(-3200, -1500);
            toast.Show();
            Application.DoEvents();
            CaptureControlToPng(toast, Path.Combine(outputDir, "action_toast.png"));
            toast.Close();
        }

        form.Close();
        return 0;
    }

    private static void CaptureControlToPng(Control control, string pngPath)
    {
        using var bmp = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bmp, new Rectangle(0, 0, control.Width, control.Height));
        bmp.Save(pngPath, ImageFormat.Png);
    }

    private static EngineTickState BuildSyntheticSnapshotState(FreezeGuardHost host)
    {
        var now = DateTimeOffset.UtcNow;
        var procs = new List<ProcessSample>
        {
            new(new ProcessIdentity(4120, 1001, "Code.exe", @"C:\Apps\Code.exe"), 6.2, 620L << 20, 540L << 20, 12, 4096, 4, 1, true, false, null, AppProfileMode.Boost, ProcessRoleState.ForegroundBoosted),
            new(new ProcessIdentity(13324, 1002, "FreezeGuard.exe", @"D:\FG.exe"), 64.2, 42L << 20, 38L << 20, 4, 0, 0, 1, false, false, null, AppProfileMode.Normal, ProcessRoleState.ThrottledStage3, "CpuBomb"),
            new(new ProcessIdentity(8820, 1003, "DeadlockSim.exe", @"D:\DeadlockSim.exe"), 0.0, 45L << 20, 40L << 20, 0, 0, 0, 1, false, false, null, AppProfileMode.Normal, ProcessRoleState.Normal, "DeadlockSim"),
            new(new ProcessIdentity(940, 1004, "explorer.exe", @"C:\Windows\explorer.exe"), 1.8, 130L << 20, 110L << 20, 2, 1024, 2, 1, false, true, "Protected System/Shell (explorer.exe)", AppProfileMode.Ignore, ProcessRoleState.Protected),
            new(new ProcessIdentity(2210, 1005, "audiodg.exe", @"C:\Windows\System32\audiodg.exe"), 0.9, 28L << 20, 22L << 20, 0, 0, 0, 0, false, true, "Protected Audio Pipeline", AppProfileMode.Ignore, ProcessRoleState.Protected)
        };

        var snap = new SystemSnapshot(
            now, 74.1, 16UL << 30, 5900UL << 20, 36.0, 18.4,
            4120, "Code.exe", 6.2, GuardEngineState.Alerted, 500, procs);

        var alert = new PressureAlert(
            true, AlertTriggerFlags.HighCpu, 4.2, 0.0,
            "Total CPU 91.2% > 85% (for 4.2s)", false, null);

        var hangs = new List<HangDiagnosis>
        {
            new(now, 0x001A04B2, "DeadlockSim — Win32 Mutex Cycle Target (PID 8820)", 8820, 1003,
                "DeadlockSim", 8824, HangCategory.PossibleDeadlock, true, 0.0, 74.1, 36.0, 0, 0,
                "Circular wait chain detected across synchronization primitives.",
                [
                    "Classification: Possible deadlock",
                    "WCT Chain: Thread 8824 (Blocked) --> Mutex \"Local\\FG_MutexB_8820\" [Owned] --> Thread 8840 --> Mutex \"Local\\FG_MutexA_8820\" [CYCLE DETECTED]"
                ],
                [
                    new WaitChainNodeRecord(0, "Thread", "PID 8820 / TID 8824", 8820, 8824, "Blocked", 7200, 18),
                    new WaitChainNodeRecord(1, "Mutex", @"Local\FG_MutexB_8820", 0, 0, "Owned", 0, 0),
                    new WaitChainNodeRecord(2, "Thread", "PID 8820 / TID 8840", 8820, 8840, "Blocked", 7198, 12),
                    new WaitChainNodeRecord(3, "Mutex", @"Local\FG_MutexA_8820", 0, 0, "Owned", 0, 0)
                ])
        };

        var activeEntries = new List<JournalEntry>
        {
            new()
            {
                Pid = 13324, StartTimeUtcTicks = 1002, ProcessName = "CpuBomb",
                Baseline = new JournalBaseline(Win32ProcessMutator.NORMAL_PRIORITY, false, 5, 0xFF, 0, 0, 0),
                CurrentThrottleStage = MitigationStage.Stage3_LeaveOneCoreFree,
                LastReason = "Background CPU hog 64.2%"
            }
        };

        var impact = new ImpactSummary(
            3, 2, 1, 3.2, 62.4, 3.8, 6, 3, 1, 1, 0, 0, 28.5,
            "2 pressure incident(s) eased, median relief in 3.2s; scheduler overshoot moved from 62.4 ms peak to 3.8 ms post-action.");

        var suggestions = new List<ProfileSuggestion>
        {
            new("CpuBomb", AppProfileMode.Restrain, 6, "CpuBomb triggered 6 CPU/RAM alerts in the last 7 days. Set profile to Restrain?")
        };

        var learning = new LearningStatus(LearningState.Learning, TimeSpan.FromHours(46.5), 3, 48);
        var ctx = new SystemContextSnapshot(ContextMode.Work, false, 5, false, false, 2.0);
        var cfg = host.ConfigStore.Snapshot();

        return new EngineTickState(snap, alert, cfg, ctx, learning, impact, suggestions, hangs, activeEntries, 0, 0, null);
    }
}
