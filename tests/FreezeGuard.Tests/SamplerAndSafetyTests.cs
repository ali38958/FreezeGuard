using FreezeGuard.Core.Configuration;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Engine.Mitigation;
using FreezeGuard.Engine.Monitoring;
using Xunit;

namespace FreezeGuard.Tests;

public sealed class SamplerAndSafetyTests
{
    [Fact]
    public void Sampler_ProducesAccurateSystemMetrics_MatchingWindowsBounds()
    {
        var safety = new ProcessSafetyPolicy(Environment.ProcessId);
        var sampler = new Win32SystemSampler(safety);
        var config = new GuardConfig();

        // Warmup sample + delta sample after 250ms
        _ = sampler.Sample(config, 0.0, GuardEngineState.Calm, 2000);
        Thread.Sleep(250);
        var snap = sampler.Sample(config, 1.5, GuardEngineState.Calm, 2000);

        Assert.InRange(snap.TotalCpuPercent, 0.0, 100.0);
        Assert.True(snap.TotalPhysicalRamBytes > 1024UL * 1024UL * 512UL, "Expected > 512 MB physical RAM");
        Assert.InRange(snap.AvailablePhysicalRamBytes, 1UL, snap.TotalPhysicalRamBytes);
        Assert.InRange(snap.AvailableRamPercent, 0.1, 100.0);
        Assert.True(snap.Processes.Count > 15, "Expected real Windows user/system processes enumerated");

        // Verify current test runner process is discovered with valid WorkingSet and StartTimeTicks
        var self = snap.Processes.FirstOrDefault(p => p.Identity.Pid == Environment.ProcessId);
        Assert.NotNull(self);
        Assert.True(self!.Identity.StartTimeUtcTicks > 0);
        Assert.True(self.WorkingSetBytes > 1024 * 1024);
        Assert.True(self.IsProtected); // Registered as enginePid above
    }

    [Theory]
    [InlineData(4, "System", "", 0u, AppProfileMode.Normal, false, true)]
    [InlineData(500, "csrss.exe", @"C:\Windows\System32\csrss.exe", 1u, AppProfileMode.Normal, false, true)]
    [InlineData(1200, "explorer.exe", @"C:\Windows\explorer.exe", 1u, AppProfileMode.Normal, false, true)]
    [InlineData(1400, "audiodg.exe", @"C:\Windows\System32\audiodg.exe", 0u, AppProfileMode.Normal, false, true)]
    [InlineData(1800, "MsMpEng.exe", @"C:\ProgramData\Microsoft\Windows Defender\Platform\MsMpEng.exe", 0u, AppProfileMode.Normal, false, true)]
    [InlineData(9999, "FreezeGuard.exe", @"D:\App\FreezeGuard.exe", 1u, AppProfileMode.Normal, false, true)]
    [InlineData(9999, "FreezeGuard.exe", @"D:\App\FreezeGuard.exe", 1u, AppProfileMode.Normal, true, false)] // Registered child CpuBomb!
    [InlineData(4200, "MyHeavyEncoder.exe", @"D:\Tools\MyHeavyEncoder.exe", 1u, AppProfileMode.Normal, false, false)]
    [InlineData(4200, "MyHeavyEncoder.exe", @"D:\Tools\MyHeavyEncoder.exe", 1u, AppProfileMode.Ignore, false, true)]
    public void SafetyPolicy_ProtectsCriticalAndIgnoredProcesses_WhileAllowingChildSimulators(
        int pid,
        string name,
        string path,
        uint sessionId,
        AppProfileMode profile,
        bool isChildSimulator,
        bool expectedProtected)
    {
        var policy = new ProcessSafetyPolicy(enginePid: 1111, watchdogPid: 2222);
        var (isProtected, _) = policy.EvaluateProtection(pid, name, path, sessionId, profile, isChildSimulator);
        Assert.Equal(expectedProtected, isProtected);
    }
}
