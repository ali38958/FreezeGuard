using System.Diagnostics;
using FreezeGuard.Core.Configuration;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Engine.Mitigation;
using FreezeGuard.Engine.Native;
using Windows.Win32;
using Windows.Win32.Foundation;
using Xunit;

namespace FreezeGuard.Tests;

public sealed class MitigationControllerTests : IDisposable
{
    private readonly string _tempDir;
    private readonly List<Process> _spawned = [];

    public MitigationControllerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "FreezeGuardMitTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void DryRun_LogsActionWithReason_WithoutMutatingProcessOrJournal()
    {
        using var hog = SpawnSleeper();
        var h = new HANDLE(hog.Handle);
        Assert.True(Win32Helpers.TryGetProcessStartTimeTicks(h, out long startTicks));
        uint initialPrio = PInvoke.GetPriorityClass(h);

        var safety = new ProcessSafetyPolicy(enginePid: Environment.ProcessId);
        var journal = new WriteAheadJournal(Path.Combine(_tempDir, "journal.json"));
        var mutator = new Win32ProcessMutator();
        var restorer = new JournalRestorer(journal, mutator);
        var controller = new StagedMitigationController(safety, journal, mutator, restorer);

        var config = new GuardConfig { DryRun = true, EnableForegroundBoost = false };
        var hogSample = MakeSample(hog.Id, startTicks, "HeavyRender.exe", cpuPct: 62.5, isForeground: false);
        var snapshot = MakeSnapshot(totalCpu: 92.0, availRamPct: 45.0, [hogSample]);
        var alert = new PressureAlert(
            IsAlerted: true,
            ActiveTriggers: AlertTriggerFlags.HighCpu,
            SustainedSeconds: 3.4,
            CalmSeconds: 0,
            SummaryReason: "Total CPU 92.0% > 85% for 3.4s",
            HeadroomPromptEligible: false,
            ForegroundSaturator: null);

        var actions = controller.EvaluateCycle(snapshot, alert, config);

        Assert.Single(actions);
        Assert.True(actions[0].IsDryRun);
        Assert.Equal(ActionKind.ThrottleStage1, actions[0].Kind);
        Assert.Contains("92.0%", actions[0].Reason);
        Assert.Contains("62.5%", actions[0].Reason);

        // Process OS priority AND journal MUST remain untouched in Dry-Run!
        Assert.Equal(initialPrio, PInvoke.GetPriorityClass(h));
        Assert.Empty(journal.GetEntries());
    }

    [Fact]
    public void LiveMitigation_AppliesStage1_UnthrottlesImmediatelyOnForeground_AndRestoresAfter15sCalm()
    {
        using var hog = SpawnSleeper();
        var h = new HANDLE(hog.Handle);
        Assert.True(Win32Helpers.TryGetProcessStartTimeTicks(h, out long startTicks));

        var safety = new ProcessSafetyPolicy(enginePid: Environment.ProcessId);
        var journal = new WriteAheadJournal(Path.Combine(_tempDir, "journal.json"));
        var mutator = new Win32ProcessMutator();
        var restorer = new JournalRestorer(journal, mutator);
        var controller = new StagedMitigationController(
            safety, journal, mutator, restorer, stageEscalationDelay: TimeSpan.FromMilliseconds(50));

        var config = new GuardConfig { DryRun = false, EnableForegroundBoost = false };
        var alert = new PressureAlert(
            IsAlerted: true,
            ActiveTriggers: AlertTriggerFlags.HighCpu,
            SustainedSeconds: 3.5,
            CalmSeconds: 0,
            SummaryReason: "Total CPU 91.0% > 85% for 3.5s",
            HeadroomPromptEligible: false,
            ForegroundSaturator: null);

        // 1. Cycle 1: Background hog throttled to Stage 1 (BelowNormal + EcoQoS)
        var bgSample = MakeSample(hog.Id, startTicks, "Encoder.exe", cpuPct: 55.0, isForeground: false);
        var actions1 = controller.EvaluateCycle(MakeSnapshot(91.0, 50.0, [bgSample]), alert, config);
        Assert.Single(actions1);
        Assert.Equal(ActionKind.ThrottleStage1, actions1[0].Kind);
        Assert.Equal(Win32ProcessMutator.BELOW_NORMAL_PRIORITY, PInvoke.GetPriorityClass(h));
        Assert.Single(journal.GetEntries());

        // 2. User Alt-Tabs into Encoder.exe (isForeground = true): MUST immediately un-throttle!
        var fgSample = MakeSample(hog.Id, startTicks, "Encoder.exe", cpuPct: 55.0, isForeground: true);
        var actionsFg = controller.EvaluateCycle(MakeSnapshot(91.0, 50.0, [fgSample], fgPid: hog.Id), alert, config);
        Assert.Contains(actionsFg, a => a.Kind == ActionKind.RestoreProcess);
        Assert.Equal(Win32ProcessMutator.NORMAL_PRIORITY, PInvoke.GetPriorityClass(h));
        Assert.Empty(journal.GetEntries());

        // 3. Re-throttle in background, then verify 15s calm auto-restore
        _ = controller.EvaluateCycle(MakeSnapshot(91.0, 50.0, [bgSample]), alert, config);
        Assert.Equal(Win32ProcessMutator.BELOW_NORMAL_PRIORITY, PInvoke.GetPriorityClass(h));

        var calmAlert = new PressureAlert(false, AlertTriggerFlags.None, 0, CalmSeconds: 15.2, "System calm", false, null);
        var actionsCalm = controller.EvaluateCycle(MakeSnapshot(18.0, 55.0, [bgSample]), calmAlert, config);
        Assert.Single(actionsCalm);
        Assert.Equal(ActionKind.RestoreProcess, actionsCalm[0].Kind);
        Assert.Equal(Win32ProcessMutator.NORMAL_PRIORITY, PInvoke.GetPriorityClass(h));
        Assert.Empty(journal.GetEntries());
    }

    private Process SpawnSleeper()
    {
        var p = Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 30\"",
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        _spawned.Add(p);
        return p;
    }

    private static ProcessSample MakeSample(int pid, long startTicks, string name, double cpuPct, bool isForeground)
        => new(
            Identity: new ProcessIdentity(pid, startTicks, name, $@"D:\Apps\{name}"),
            CpuPercent: cpuPct,
            WorkingSetBytes: 200L * 1024 * 1024,
            PrivateBytes: 180L * 1024 * 1024,
            PageFaultDelta: 0,
            IoBytesDelta: 0,
            IoOpsDelta: 0,
            SessionId: 1,
            IsForeground: isForeground,
            IsProtected: false,
            ProtectionReason: null,
            Profile: AppProfileMode.Normal,
            RoleState: isForeground ? ProcessRoleState.Foreground : ProcessRoleState.Normal);

    private static SystemSnapshot MakeSnapshot(double totalCpu, double availRamPct, IReadOnlyList<ProcessSample> procs, int fgPid = 999999)
        => new(
            TimestampUtc: DateTimeOffset.UtcNow,
            TotalCpuPercent: totalCpu,
            TotalPhysicalRamBytes: 16UL * 1024 * 1024 * 1024,
            AvailablePhysicalRamBytes: (ulong)(16UL * 1024 * 1024 * 1024 * (availRamPct / 100.0)),
            AvailableRamPercent: availRamPct,
            SchedulerOvershootMs: 5.0,
            ForegroundPid: fgPid,
            ForegroundAppName: "Code.exe",
            ForegroundCpuPercent: 4.0,
            EngineState: GuardEngineState.Alerted,
            CurrentPollIntervalMs: 500,
            Processes: procs);

    public void Dispose()
    {
        foreach (var p in _spawned)
        {
            try { if (!p.HasExited) p.Kill(); } catch { }
            p.Dispose();
        }
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
