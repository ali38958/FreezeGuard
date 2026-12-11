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
/// Renders every Dashboard tab (Dark &amp; Light), TrayFlyoutForm, and ActionToastForm
/// to PNG images (--snapshot-ui &lt;dir&gt;) for visual layout/contrast/DPI inspection.
/// </summary>
internal static class UiSnapshotRenderer
{
    public static int RenderAllToDirectory(string outputDir, RuntimePaths paths)
    {
        Directory.CreateDirectory(outputDir);
        ApplicationConfiguration.Initialize();

        using var host = new FreezeGuardHost(paths);
        // Set LearningMode off in snapshot default so we showcase the signature CALM/ALERTED green/amber aesthetic too
        host.ConfigStore.Update(c => c.LearningModeEnabled = false);
        var sampleState = BuildSyntheticSnapshotState(host);

        using var form = new MainDashboardForm(host, () => { });
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-3200, -3200);
        form.ShowInTaskbar = false;
        form.AllowTrueClose = true;
        form.Show();
        _ = form.Handle;

        // Seed 28 sparkline points so sparklines draw crisp continuous glowing curves
        for (int i = 0; i < 28; i++)
        {
            double cpu = 14 + 28 * Math.Abs(Math.Sin(i * 0.28)) + (i > 18 ? 16 : 0);
            double ram = 34 - i * 0.08 + Math.Sin(i * 0.4) * 2.5;
            double ov = i > 18 ? 22 - (i - 18) * 1.2 : 6.0 + (i % 5) * 2.2;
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

        // Seed diverse live action feed rows (restored, throttled, boosted)
        var baseNow = DateTimeOffset.UtcNow;
        ActionRecord[] sampleActions =
        [
            new(Guid.NewGuid(), baseNow.AddSeconds(-85), ActionKind.ThrottleStage1, false, 21548, 100, "blender.exe", "Applied BelowNormal priority + EcoQoS to blender.exe", "Total CPU 97.4% > 85% (for 3.2s)", "Normal", "BelowNormal + EcoQoS", true),
            new(Guid.NewGuid(), baseNow.AddSeconds(-70), ActionKind.ThrottleStage2, false, 21548, 100, "blender.exe", "Applied Low memory priority to blender.exe", "Total CPU 100.0% > 85%", "MemPrio 5", "MemPrio 2", true),
            new(Guid.NewGuid(), baseNow.AddSeconds(-55), ActionKind.ForegroundBoost, false, 11492, 100, "chrome.exe", "Boosted foreground chrome.exe -> AboveNormal", "Protecting active foreground app", "Normal", "AboveNormal", true),
            new(Guid.NewGuid(), baseNow.AddSeconds(-42), ActionKind.ThrottleStage3, false, 13324, 100, "CpuBomb", "Applied CPU affinity (1 logical core free)", "Total CPU 100.0% > 85%", "0xFF", "0x7F", true),
            new(Guid.NewGuid(), baseNow.AddSeconds(-28), ActionKind.HangDetected, false, 8820, 1003, "DeadlockSim", "Diagnosed Possible deadlock in DeadlockSim", "WCT confirmed mutex cycle across 2 threads", "Pumping", "Deadlock", false),
            new(Guid.NewGuid(), baseNow.AddSeconds(-14), ActionKind.RestoreProcess, false, 21548, 100, "blender.exe", "Restored blender.exe (PID 21548)", "System calm for 15.2s (>= 15s threshold)", "Stage3", "Normal", true),
            new(Guid.NewGuid(), baseNow.AddSeconds(-6), ActionKind.RestoreProcess, false, 13324, 100, "CpuBomb", "Restored CpuBomb (PID 13324)", "System calm for 15.2s (>= 15s threshold)", "Stage3", "Normal", true),
            new(Guid.NewGuid(), baseNow.AddSeconds(-2), ActionKind.RestoreProcess, false, 11492, 100, "chrome.exe", "Restored chrome.exe (PID 11492)", "FreezeGuard calm baseline verified", "AboveNormal", "Normal", true)
        ];
        foreach (var act in sampleActions)
            host.History.Append(act);

        Application.DoEvents();
        form.RenderTickState(sampleState);

        string[] tabNames = ["tab0_live_dark", "tab1_impact_safety_dark", "tab2_hang_doctor_dark", "tab3_profiles_settings_dark", "tab4_history_dark", "tab5_testlab_dark"];
        for (int i = 0; i < 6; i++)
        {
            form.SelectPage(i);
            form.RenderTickState(sampleState);
            Application.DoEvents();
            AssertNoCardHeaderOverlap(form);
            CaptureControlToPng(form, Path.Combine(outputDir, $"{tabNames[i]}.png"));
        }

        // Light Theme snapshots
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

        using (var flyout = new TrayFlyoutForm(host, () => { }) { PinForSnapshot = true })
        {
            flyout.Location = new Point(-3200, -2000);
            flyout.Show();
            flyout.RefreshFromState(sampleState);
            Application.DoEvents();
            CaptureControlToPng(flyout, Path.Combine(outputDir, "tray_flyout.png"));
            flyout.Close();
        }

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

    private static void AssertNoCardHeaderOverlap(Control root)
    {
        foreach (Control c in root.Controls)
        {
            if (c is GlassCardPanel card && card.Visible && card.HeaderRightFlow.Visible)
            {
                if (card.HeaderRightFlow.Height > 44 || card.HeaderRightFlow.Bounds.IntersectsWith(card.BodyPanel.Bounds))
                {
                    throw new InvalidOperationException(
                        $"GlassCardPanel '{card.HeaderTitle}' header slot ({card.HeaderRightFlow.Bounds}) overlaps or exceeds body ({card.BodyPanel.Bounds}).");
                }
            }
            if (c.HasChildren)
                AssertNoCardHeaderOverlap(c);
        }
    }

    private static EngineTickState BuildSyntheticSnapshotState(FreezeGuardHost host)
    {
        var now = DateTimeOffset.UtcNow;
        string explorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        string notepadPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe");
        string cmdPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");

        var procs = new List<ProcessSample>
        {
            new(new ProcessIdentity(15724, 1001, "Code.exe", notepadPath), 3.8, 291L << 20, 260L << 20, 4, 1024, 2, 1, false, false, null, AppProfileMode.Normal, ProcessRoleState.Normal),
            new(new ProcessIdentity(21548, 1002, "blender.exe", cmdPath), 34.4, 466L << 20, 410L << 20, 12, 0, 0, 1, false, false, null, AppProfileMode.Normal, ProcessRoleState.ThrottledStage1),
            new(new ProcessIdentity(3196, 1003, "FreezeGuard.exe", ""), 0.7, 98L << 20, 82L << 20, 0, 0, 0, 1, false, true, "FreezeGuard Guardian", AppProfileMode.Ignore, ProcessRoleState.Protected),
            new(new ProcessIdentity(11492, 1004, "chrome.exe", explorerPath), 1.0, 152L << 20, 130L << 20, 2, 4096, 4, 1, true, false, null, AppProfileMode.Boost, ProcessRoleState.ForegroundBoosted),
            new(new ProcessIdentity(13324, 1005, "FreezeGuard.exe", ""), 18.2, 42L << 20, 38L << 20, 4, 0, 0, 1, false, false, null, AppProfileMode.Normal, ProcessRoleState.ThrottledStage3, "CpuBomb"),
            new(new ProcessIdentity(10596, 1006, "audiodg.exe", ""), 0.2, 17L << 20, 14L << 20, 0, 0, 0, 0, false, true, "Protected Audio Pipeline", AppProfileMode.Ignore, ProcessRoleState.Protected),
            new(new ProcessIdentity(6352, 1007, "explorer.exe", explorerPath), 0.1, 391L << 20, 320L << 20, 1, 512, 1, 1, false, true, "Protected Shell", AppProfileMode.Ignore, ProcessRoleState.Protected),
            new(new ProcessIdentity(4084, 1008, "ctfmon.exe", ""), 0.1, 20L << 20, 15L << 20, 0, 0, 0, 1, false, true, "Protected Input", AppProfileMode.Ignore, ProcessRoleState.Protected)
        };

        var snap = new SystemSnapshot(
            now, 13.7, 16UL << 30, 5100UL << 20, 31.8, 16.4,
            11492, "chrome.exe", 1.0, GuardEngineState.Calm, 2000, procs);

        var alert = new PressureAlert(
            false, AlertTriggerFlags.None, 0.0, 15.5,
            "System calm", false, null);

        var hangs = new List<HangDiagnosis>
        {
            new(now, 0x001A04B2, "DeadlockSim — Win32 Mutex Cycle Target (PID 8820)", 8820, 1003,
                "DeadlockSim", 8824, HangCategory.PossibleDeadlock, true, 0.0, 13.7, 31.8, 0, 0,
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

        var activeEntries = new List<JournalEntry>();
        var impact = new ImpactSummary(
            3, 2, 1, 3.2, 62.4, 3.8, 6, 3, 1, 1, 0, 0, 28.5,
            "2 pressure incident(s) eased, median relief in 3.2s; scheduler overshoot moved from 62.4 ms peak to 3.8 ms post-action.");

        var suggestions = new List<ProfileSuggestion>
        {
            new("blender.exe", AppProfileMode.Restrain, 6, "blender.exe triggered 6 CPU/RAM alerts in the last 7 days. Set profile to Restrain?")
        };

        var learning = new LearningStatus(LearningState.Off, TimeSpan.Zero, 0, 48);
        var ctx = new SystemContextSnapshot(ContextMode.Work, false, 5, false, false, 2.0);
        var cfg = host.ConfigStore.Snapshot();

        return new EngineTickState(snap, alert, cfg, ctx, learning, impact, suggestions, hangs, activeEntries, 0, 0, null);
    }
}
