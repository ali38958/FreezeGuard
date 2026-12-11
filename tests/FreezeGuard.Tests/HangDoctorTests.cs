using FreezeGuard.Core.Configuration;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Engine.Diagnostics;
using Windows.Win32;
using Xunit;

namespace FreezeGuard.Tests;

public sealed class HangDoctorTests
{
    [Fact]
    public async Task WaitChainAnalyzer_DetectsTrueWin32MutexDeadlockCycle_AndHangDoctorLabelsPossibleDeadlock()
    {
        // Create a real two-thread AB/BA Win32 kernel mutex deadlock and inspect it via Windows Wait Chain Traversal!
        string mutAName = $@"Local\FG_TestMutexA_{Guid.NewGuid():N}";
        string mutBName = $@"Local\FG_TestMutexB_{Guid.NewGuid():N}";

        var hMutexA = PInvoke.CreateMutex(null, false, mutAName);
        var hMutexB = PInvoke.CreateMutex(null, false, mutBName);

        using var t1LockedA = new ManualResetEventSlim(false);
        using var t2LockedB = new ManualResetEventSlim(false);
        uint thread1NativeId = 0;

        try
        {
            var t1 = new Thread(() =>
            {
                thread1NativeId = PInvoke.GetCurrentThreadId();
                PInvoke.WaitForSingleObject(hMutexA, 5000);
                try
                {
                    t1LockedA.Set();
                    t2LockedB.Wait();
                    // Blocks in AB/BA cycle for up to 2.5 seconds
                    PInvoke.WaitForSingleObject(hMutexB, 2500);
                    PInvoke.ReleaseMutex(hMutexB);
                }
                finally
                {
                    PInvoke.ReleaseMutex(hMutexA);
                }
            })
            { IsBackground = true };

            var t2 = new Thread(() =>
            {
                PInvoke.WaitForSingleObject(hMutexB, 5000);
                try
                {
                    t2LockedB.Set();
                    t1LockedA.Wait();
                    PInvoke.WaitForSingleObject(hMutexA, 2500);
                    PInvoke.ReleaseMutex(hMutexA);
                }
                finally
                {
                    PInvoke.ReleaseMutex(hMutexB);
                }
            })
            { IsBackground = true };

            t1.Start();
            t2.Start();

            t1LockedA.Wait();
            t2LockedB.Wait();
            await Task.Delay(250); // Give both threads 250ms to enter kernel WaitForSingleObject

            var analyzer = new WaitChainAnalyzer();
            var wctResult = analyzer.InspectThread(thread1NativeId);

            Assert.True(wctResult.IsCycle, "Expected Windows Wait Chain Traversal to detect AB/BA mutex cycle!");
            Assert.True(wctResult.Nodes.Count >= 3);

            // Verify HangDoctorService deterministic classification labels it "Possible deadlock"
            var dummySnap = new SystemSnapshot(
                DateTimeOffset.UtcNow, 15.0, 16UL << 30, 8UL << 30, 50.0, 2.0,
                0, "Explorer", 1.0, GuardEngineState.Calm, 2000, []);

            var diagnosis = HangDoctorService.ClassifyHang(
                DateTimeOffset.UtcNow, 0x12345, "DeadlockSim", Environment.ProcessId,
                thread1NativeId, null, dummySnap, new GuardThresholds(), 1.0, wctResult);

            Assert.Equal(HangCategory.PossibleDeadlock, diagnosis.Category);
            Assert.Equal("Possible deadlock", diagnosis.CategoryLabel);
            Assert.Contains(diagnosis.EvidenceLines, l => l.Contains("CYCLE DETECTED"));

            t1.Join(TimeSpan.FromSeconds(5));
            t2.Join(TimeSpan.FromSeconds(5));
        }
        finally
        {
            if (!hMutexA.IsNull) PInvoke.CloseHandle(hMutexA);
            if (!hMutexB.IsNull) PInvoke.CloseHandle(hMutexB);
        }
    }

    [Fact]
    public void HangDoctorClassifier_DistinguishesBusy_WaitingOnDisk_LowMemory_AndUnknown()
    {
        var thresholds = new GuardThresholds();
        var runningWct = new ThreadWaitChainResult(101, false,
            [new WaitChainNodeRecord(0, "Thread", "PID 500 / TID 101", 500, 101, "Running", 0, 100)]);
        var blockedWct = new ThreadWaitChainResult(101, false,
            [new WaitChainNodeRecord(0, "Thread", "PID 500 / TID 101", 500, 101, "Blocked", 6200, 15)]);

        var normalSnap = new SystemSnapshot(
            DateTimeOffset.UtcNow, 25.0, 16UL << 30, 8UL << 30, 50.0, 3.0,
            0, "Desktop", 0.0, GuardEngineState.Calm, 1000, []);

        // 1. Busy (UI thread burning a full core)
        var busySample = MakeProc(cpu: 28.0, ioBytesDelta: 0, pageFaultDelta: 0);
        var dBusy = HangDoctorService.ClassifyHang(DateTimeOffset.UtcNow, 1, "App", 500, 101, busySample, normalSnap, thresholds, 1.0, runningWct);
        Assert.Equal("Busy", dBusy.CategoryLabel);

        // 2. Waiting on disk (UI thread blocked + high disk I/O delta)
        var diskSample = MakeProc(cpu: 0.5, ioBytesDelta: 512 * 1024, pageFaultDelta: 5);
        var dDisk = HangDoctorService.ClassifyHang(DateTimeOffset.UtcNow, 2, "App", 500, 101, diskSample, normalSnap, thresholds, 1.0, blockedWct);
        Assert.Equal("Waiting on disk", dDisk.CategoryLabel);

        // 3. Low memory (Avail RAM < 15% + page faults spiking)
        var lowMemSnap = normalSnap with { AvailableRamPercent = 9.5 };
        var thrashSample = MakeProc(cpu: 1.2, ioBytesDelta: 4096, pageFaultDelta: 850);
        var dMem = HangDoctorService.ClassifyHang(DateTimeOffset.UtcNow, 3, "App", 500, 101, thrashSample, lowMemSnap, thresholds, 1.0, blockedWct);
        Assert.Equal("Low memory", dMem.CategoryLabel);

        // 4. Unknown (Blocked silently with normal CPU, normal RAM, zero disk I/O)
        var idleSample = MakeProc(cpu: 0.0, ioBytesDelta: 0, pageFaultDelta: 0);
        var dUnk = HangDoctorService.ClassifyHang(DateTimeOffset.UtcNow, 4, "App", 500, 101, idleSample, normalSnap, thresholds, 1.0, blockedWct);
        Assert.Equal("Unknown", dUnk.CategoryLabel);
    }

    private static ProcessSample MakeProc(double cpu, ulong ioBytesDelta, uint pageFaultDelta)
        => new(
            new ProcessIdentity(500, 123456, "TestApp.exe", @"D:\TestApp.exe"),
            cpu, 150L * 1024 * 1024, 140L * 1024 * 1024, pageFaultDelta, ioBytesDelta, ioBytesDelta > 0 ? 25UL : 0UL,
            1, false, false, null, AppProfileMode.Normal, ProcessRoleState.Normal);
}
