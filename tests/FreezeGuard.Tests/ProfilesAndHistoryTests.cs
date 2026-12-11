using FreezeGuard.Core.Configuration;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Core.Storage;
using Xunit;

namespace FreezeGuard.Tests;

public sealed class ProfilesAndHistoryTests : IDisposable
{
    private readonly string _tempDir;

    public ProfilesAndHistoryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "FreezeGuardProfHistTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void ConfigStore_PersistsProfilesAndThresholds_AndComputesGlobalModePresets()
    {
        var store = new ConfigStore(Path.Combine(_tempDir, "config.json"));
        store.Update(c =>
        {
            c.GlobalMode = GlobalGuardMode.Aggressive;
            c.SetProfileForProcess("Blender", AppProfileMode.Boost);
            c.SetProfileForProcess("Steam.exe", AppProfileMode.Restrain);
            c.SetProfileForProcess("AudioMixer.exe", AppProfileMode.Ignore);
        });

        var reloaded = new ConfigStore(Path.Combine(_tempDir, "config.json")).Current;
        Assert.Equal(GlobalGuardMode.Aggressive, reloaded.GlobalMode);
        Assert.Equal(AppProfileMode.Boost, reloaded.GetProfileForProcess("blender.exe"));
        Assert.Equal(AppProfileMode.Restrain, reloaded.GetProfileForProcess("steam"));
        Assert.Equal(AppProfileMode.Ignore, reloaded.GetProfileForProcess("AUDIOMIXER.EXE"));

        var agg = reloaded.GetEffectiveThresholds();
        Assert.True(agg.CpuAlertPercent < 85.0);
        Assert.True(agg.SustainedAlertSeconds < 3.0);
    }

    [Fact]
    public void IncidentHistoryStore_PersistsJsonl_AndExportsEscapedCsv()
    {
        string histPath = Path.Combine(_tempDir, "history.jsonl");
        string csvPath = Path.Combine(_tempDir, "export.csv");

        var store = new IncidentHistoryStore(histPath);
        store.Append(new ActionRecord(
            Guid.NewGuid(),
            DateTimeOffset.UtcNow,
            ActionKind.ThrottleStage1,
            IsDryRun: false,
            Pid: 4321,
            ProcessStartTimeUtcTicks: 999999,
            ProcessName: "CpuBomb.exe",
            Summary: "Applied BelowNormal, EcoQoS",
            Reason: "Total CPU 94.1% > 85%, \"sustained\" 3.2s",
            BeforeState: "Normal",
            AfterState: "BelowNormal",
            Succeeded: true));

        var reloaded = new IncidentHistoryStore(histPath);
        Assert.Single(reloaded.GetAll());

        reloaded.ExportToCsv(csvPath);
        Assert.True(File.Exists(csvPath));
        string csvContent = File.ReadAllText(csvPath);
        Assert.Contains("TimestampUtc,Kind,DryRun,Succeeded,Pid,ProcessName", csvContent);
        Assert.Contains("\"Total CPU 94.1% > 85%, \"\"sustained\"\" 3.2s\"", csvContent);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
