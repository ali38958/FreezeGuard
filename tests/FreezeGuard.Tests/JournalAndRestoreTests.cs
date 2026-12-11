using System.Diagnostics;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Engine.Mitigation;
using FreezeGuard.Engine.Native;
using Windows.Win32;
using Windows.Win32.Foundation;
using Xunit;

namespace FreezeGuard.Tests;

public sealed class JournalAndRestoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly List<Process> _spawned = [];

    public JournalAndRestoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "FreezeGuardTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void ReusedPid_IsNeverModified_OnMutationOrRestore()
    {
        using var dummy = SpawnIdleChildProcess();
        var h = new HANDLE(dummy.Handle);
        Assert.True(Win32Helpers.TryGetProcessStartTimeTicks(h, out long actualStartTicks));

        uint originalPrio = PInvoke.GetPriorityClass(h);
        long fakeOldStartTicks = actualStartTicks - 50_000_000L; // Simulates an earlier dead process that owned the same PID

        var mutator = new Win32ProcessMutator();

        // 1. Direct Stage 1 mutation MUST reject mismatched StartTimeUtcTicks
        bool mutated = mutator.TryApplyStage1(dummy.Id, fakeOldStartTicks, out _, out _, out var err);
        Assert.False(mutated);
        Assert.Contains("reused", err ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(originalPrio, PInvoke.GetPriorityClass(h));

        // 2. JournalRestorer MUST skip mismatched StartTimeUtcTicks without changing the live process!
        var journal = new WriteAheadJournal(Path.Combine(_tempDir, "journal.json"));
        journal.WriteAheadPrepare(
            new ProcessIdentity(dummy.Id, fakeOldStartTicks, "OldDeadApp.exe", ""),
            new JournalBaseline(Win32ProcessMutator.BELOW_NORMAL_PRIORITY, false, 5, 0, 0, 0, 0),
            e => e.CurrentThrottleStage = MitigationStage.Stage1_BelowNormalAndEcoQoS);

        var restorer = new JournalRestorer(journal, mutator);
        var records = restorer.RestoreAll("Test reused PID safety");

        Assert.Single(records);
        Assert.Contains("Skipped", records[0].Summary);
        // Live dummy process MUST still have its untouched Normal priority, NOT the fake journal's BelowNormal!
        Assert.Equal(originalPrio, PInvoke.GetPriorityClass(h));
        Assert.Empty(journal.GetEntries());
    }

    [Fact]
    public void WriteAheadJournal_PreservesImmutableOriginalBaseline_AcrossStages_AndRestoresCleanly()
    {
        using var dummy = SpawnIdleChildProcess();
        var h = new HANDLE(dummy.Handle);
        Assert.True(Win32Helpers.TryGetProcessStartTimeTicks(h, out long startTicks));

        var mutator = new Win32ProcessMutator();
        Assert.True(mutator.TryCaptureBaseline(dummy.Id, startTicks, out var baseline, out var capErr), capErr);
        Assert.Equal(Win32ProcessMutator.NORMAL_PRIORITY, baseline.OriginalPriorityClass);

        var journal = new WriteAheadJournal(Path.Combine(_tempDir, "journal.json"));
        var identity = new ProcessIdentity(dummy.Id, startTicks, "ping.exe", "");

        // Stage 1: Write-Ahead -> Mutate
        journal.WriteAheadPrepare(identity, baseline, e =>
        {
            e.CurrentThrottleStage = MitigationStage.Stage1_BelowNormalAndEcoQoS;
            e.LastReason = "Stage 1 test";
        });
        Assert.True(mutator.TryApplyStage1(dummy.Id, startTicks, out _, out _, out var s1Err), s1Err);
        Assert.Equal(Win32ProcessMutator.BELOW_NORMAL_PRIORITY, PInvoke.GetPriorityClass(h));

        // Stage 2 & Stage 3 escalation: even if someone passes a bogus new baseline, original baseline stays immutable!
        var bogusModifiedBaseline = baseline with { OriginalPriorityClass = Win32ProcessMutator.BELOW_NORMAL_PRIORITY };
        var updatedEntry = journal.WriteAheadPrepare(identity, bogusModifiedBaseline, e =>
        {
            e.CurrentThrottleStage = MitigationStage.Stage3_LeaveOneCoreFree;
            e.LastReason = "Stage 3 escalation test";
        });
        Assert.Equal(Win32ProcessMutator.NORMAL_PRIORITY, updatedEntry.Baseline.OriginalPriorityClass);

        Assert.True(mutator.TryApplyStage2(dummy.Id, startTicks, out _, out _, out var s2Err), s2Err);
        Assert.True(mutator.TryApplyStage3LeaveOneCoreFree(dummy.Id, startTicks, out _, out _, out var s3Err), s3Err);

        // Now simulate a brand-new `--restore` process loading `journal.json` cold from disk
        var coldJournal = new WriteAheadJournal(Path.Combine(_tempDir, "journal.json"));
        var restorer = new JournalRestorer(coldJournal, new Win32ProcessMutator());
        var restored = restorer.RestoreAll("--restore test");

        Assert.Single(restored);
        Assert.True(restored[0].Succeeded);

        // Verify OS priority & affinity mask are 100% back to original baseline!
        Assert.Equal(baseline.OriginalPriorityClass, PInvoke.GetPriorityClass(h));
        unsafe
        {
            nuint restoredAffinity = 0, sysMask = 0;
            Assert.True(PInvoke.GetProcessAffinityMask(h, &restoredAffinity, &sysMask));
            Assert.Equal(baseline.OriginalAffinityMask, (ulong)restoredAffinity);
        }
        Assert.Empty(coldJournal.GetEntries());
    }

    private Process SpawnIdleChildProcess()
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = "--info",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true
        };
        // Use a quiet sleeper process outside C:\Windows\ or standard powershell wait so it stays alive during the test
        var sleepPsi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 30\"",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        _ = psi;
        var p = Process.Start(sleepPsi)!;
        _spawned.Add(p);
        return p;
    }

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
