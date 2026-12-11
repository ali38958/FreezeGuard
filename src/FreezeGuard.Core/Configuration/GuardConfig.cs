using System.Text.Json;
using System.Text.Json.Serialization;
using FreezeGuard.Core.Contracts;

namespace FreezeGuard.Core.Configuration;

public sealed class GuardThresholds
{
    public int CalmSampleIntervalMs { get; set; } = 2000;
    public int AlertSampleIntervalMs { get; set; } = 500;
    public int ProbeSleepMs { get; set; } = 50;
    public double CpuAlertPercent { get; set; } = 85.0;
    public double MinAvailableRamPercent { get; set; } = 15.0;
    public double MaxOvershootMs { get; set; } = 50.0;
    public double SustainedAlertSeconds { get; set; } = 3.0;
    public double CalmRestoreSeconds { get; set; } = 15.0;
    public double BackgroundHogCpuPercent { get; set; } = 25.0;
    public double ForegroundSaturationCpuPercent { get; set; } = 85.0;
    public int RescueMaxSuspendSeconds { get; set; } = 30;

    public GuardThresholds Clone() => (GuardThresholds)MemberwiseClone();
}

public sealed class GuardConfig
{
    public GlobalGuardMode GlobalMode { get; set; } = GlobalGuardMode.Balanced;
    public bool DryRun { get; set; } = false;
    public bool EnableForegroundBoost { get; set; } = true;
    public bool EnableHeadroomPrompt { get; set; } = true;
    public GuardThresholds Thresholds { get; set; } = new();
    public Dictionary<string, AppProfileMode> AppProfiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public GuardThresholds GetEffectiveThresholds()
    {
        var baseT = Thresholds.Clone();
        return GlobalMode switch
        {
            GlobalGuardMode.Light => new GuardThresholds
            {
                CalmSampleIntervalMs = baseT.CalmSampleIntervalMs,
                AlertSampleIntervalMs = baseT.AlertSampleIntervalMs,
                ProbeSleepMs = baseT.ProbeSleepMs,
                CpuAlertPercent = Math.Min(96.0, baseT.CpuAlertPercent + 7.0),
                MinAvailableRamPercent = Math.Max(8.0, baseT.MinAvailableRamPercent - 5.0),
                MaxOvershootMs = baseT.MaxOvershootMs * 1.5,
                SustainedAlertSeconds = baseT.SustainedAlertSeconds + 1.0,
                CalmRestoreSeconds = Math.Max(8.0, baseT.CalmRestoreSeconds - 5.0),
                BackgroundHogCpuPercent = Math.Min(45.0, baseT.BackgroundHogCpuPercent + 10.0),
                ForegroundSaturationCpuPercent = Math.Min(95.0, baseT.ForegroundSaturationCpuPercent + 7.0),
                RescueMaxSuspendSeconds = Math.Min(30, baseT.RescueMaxSuspendSeconds)
            },
            GlobalGuardMode.Aggressive => new GuardThresholds
            {
                CalmSampleIntervalMs = Math.Max(1000, baseT.CalmSampleIntervalMs - 500),
                AlertSampleIntervalMs = baseT.AlertSampleIntervalMs,
                ProbeSleepMs = baseT.ProbeSleepMs,
                CpuAlertPercent = Math.Max(60.0, baseT.CpuAlertPercent - 10.0),
                MinAvailableRamPercent = Math.Min(30.0, baseT.MinAvailableRamPercent + 5.0),
                MaxOvershootMs = Math.Max(25.0, baseT.MaxOvershootMs * 0.7),
                SustainedAlertSeconds = Math.Max(1.5, baseT.SustainedAlertSeconds - 1.0),
                CalmRestoreSeconds = baseT.CalmRestoreSeconds + 5.0,
                BackgroundHogCpuPercent = Math.Max(15.0, baseT.BackgroundHogCpuPercent - 7.0),
                ForegroundSaturationCpuPercent = baseT.ForegroundSaturationCpuPercent,
                RescueMaxSuspendSeconds = Math.Min(30, baseT.RescueMaxSuspendSeconds)
            },
            _ => new GuardThresholds
            {
                CalmSampleIntervalMs = baseT.CalmSampleIntervalMs,
                AlertSampleIntervalMs = baseT.AlertSampleIntervalMs,
                ProbeSleepMs = baseT.ProbeSleepMs,
                CpuAlertPercent = baseT.CpuAlertPercent,
                MinAvailableRamPercent = baseT.MinAvailableRamPercent,
                MaxOvershootMs = baseT.MaxOvershootMs,
                SustainedAlertSeconds = baseT.SustainedAlertSeconds,
                CalmRestoreSeconds = baseT.CalmRestoreSeconds,
                BackgroundHogCpuPercent = baseT.BackgroundHogCpuPercent,
                ForegroundSaturationCpuPercent = baseT.ForegroundSaturationCpuPercent,
                RescueMaxSuspendSeconds = Math.Min(30, baseT.RescueMaxSuspendSeconds)
            }
        };
    }

    public AppProfileMode GetProfileForProcess(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return AppProfileMode.Normal;

        var normalized = NormalizeAppName(processName);
        if (AppProfiles.TryGetValue(normalized, out var mode))
            return mode;
        if (AppProfiles.TryGetValue(processName, out mode))
            return mode;

        return AppProfileMode.Normal;
    }

    public void SetProfileForProcess(string processName, AppProfileMode mode)
    {
        var normalized = NormalizeAppName(processName);
        if (mode == AppProfileMode.Normal)
            AppProfiles.Remove(normalized);
        else
            AppProfiles[normalized] = mode;
    }

    public static string NormalizeAppName(string name)
    {
        var file = Path.GetFileName(name.Trim());
        return file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? file.ToLowerInvariant()
            : $"{file.ToLowerInvariant()}.exe";
    }
}

public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _sync = new();
    public string ConfigPath { get; }
    public GuardConfig Current { get; private set; }

    public event Action<GuardConfig>? ConfigChanged;

    public ConfigStore(string configPath)
    {
        ConfigPath = configPath;
        Current = LoadOrCreate();
    }

    public GuardConfig LoadOrCreate()
    {
        lock (_sync)
        {
            if (!File.Exists(ConfigPath))
            {
                var def = new GuardConfig();
                SaveInternal(def);
                return def;
            }

            try
            {
                var json = File.ReadAllText(ConfigPath);
                var parsed = JsonSerializer.Deserialize<GuardConfig>(json, JsonOptions);
                return parsed ?? new GuardConfig();
            }
            catch
            {
                return new GuardConfig();
            }
        }
    }

    public void Update(Action<GuardConfig> mutator)
    {
        GuardConfig snapshot;
        lock (_sync)
        {
            mutator(Current);
            Current.Thresholds.RescueMaxSuspendSeconds = Math.Clamp(Current.Thresholds.RescueMaxSuspendSeconds, 5, 30);
            SaveInternal(Current);
            snapshot = Current;
        }
        ConfigChanged?.Invoke(snapshot);
    }

    public void Replace(GuardConfig newConfig)
    {
        lock (_sync)
        {
            newConfig.Thresholds.RescueMaxSuspendSeconds = Math.Clamp(newConfig.Thresholds.RescueMaxSuspendSeconds, 5, 30);
            Current = newConfig;
            SaveInternal(Current);
        }
        ConfigChanged?.Invoke(Current);
    }

    private void SaveInternal(GuardConfig config)
    {
        var dir = Path.GetDirectoryName(ConfigPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tmp = ConfigPath + ".tmp";
        var json = JsonSerializer.Serialize(config, JsonOptions);
        File.WriteAllText(tmp, json);
        File.Move(tmp, ConfigPath, overwrite: true);
    }
}
