using System.Text.Json;
using System.Text.Json.Serialization;
using FreezeGuard.Core.Contracts;

namespace FreezeGuard.Core.Configuration;

public sealed class GuardThresholds
{
    public int CalmSampleIntervalMs { get; set; } = 2000;
    public int AlertSampleIntervalMs { get; set; } = 500;
    public int IdleSampleIntervalMs { get; set; } = 5000;
    public int IdleAfterSeconds { get; set; } = 60;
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

    public void Sanitize()
    {
        CalmSampleIntervalMs = Math.Clamp(CalmSampleIntervalMs, 500, 30000);
        AlertSampleIntervalMs = Math.Clamp(AlertSampleIntervalMs, 250, 5000);
        IdleSampleIntervalMs = Math.Clamp(IdleSampleIntervalMs, 1000, 60000);
        IdleAfterSeconds = Math.Clamp(IdleAfterSeconds, 15, 3600);
        ProbeSleepMs = Math.Clamp(ProbeSleepMs, 10, 500);
        CpuAlertPercent = Math.Clamp(CpuAlertPercent, 40.0, 99.0);
        MinAvailableRamPercent = Math.Clamp(MinAvailableRamPercent, 3.0, 50.0);
        MaxOvershootMs = Math.Clamp(MaxOvershootMs, 15.0, 500.0);
        SustainedAlertSeconds = Math.Clamp(SustainedAlertSeconds, 1.0, 30.0);
        CalmRestoreSeconds = Math.Clamp(CalmRestoreSeconds, 3.0, 300.0);
        BackgroundHogCpuPercent = Math.Clamp(BackgroundHogCpuPercent, 5.0, 90.0);
        ForegroundSaturationCpuPercent = Math.Clamp(ForegroundSaturationCpuPercent, 50.0, 99.0);
        RescueMaxSuspendSeconds = Math.Clamp(RescueMaxSuspendSeconds, 5, 30);
    }
}

public sealed class GuardConfig
{
    public GlobalGuardMode GlobalMode { get; set; } = GlobalGuardMode.Balanced;
    public bool DryRun { get; set; } = false;
    public bool EnableForegroundBoost { get; set; } = true;
    public bool EnableHeadroomPrompt { get; set; } = true;

    // Learning mode: simulate-only for the first N hours, then ask the user to enable protection.
    public bool LearningModeEnabled { get; set; } = true;
    public int LearningModeHours { get; set; } = 48;
    public DateTimeOffset? LearningStartedUtc { get; set; }

    // Availability
    public bool AutoStartWithWindows { get; set; } = false;
    public bool AutoRestartAfterCrash { get; set; } = true;
    public bool AutoContextModes { get; set; } = true;
    public bool PanicHotkeyEnabled { get; set; } = true;

    // Notifications
    public bool ToastsEnabled { get; set; } = true;
    public bool QuietHoursEnabled { get; set; } = false;
    public int QuietHoursStartMinute { get; set; } = 22 * 60;
    public int QuietHoursEndMinute { get; set; } = 7 * 60;

    // Appearance
    public bool LightTheme { get; set; } = false;

    public GuardThresholds Thresholds { get; set; } = new();
    public Dictionary<string, AppProfileMode> AppProfiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public GuardThresholds GetEffectiveThresholds()
    {
        var t = Thresholds.Clone();
        switch (GlobalMode)
        {
            case GlobalGuardMode.Light:
                t.CpuAlertPercent = Math.Min(96.0, t.CpuAlertPercent + 7.0);
                t.MinAvailableRamPercent = Math.Max(8.0, t.MinAvailableRamPercent - 5.0);
                t.MaxOvershootMs *= 1.5;
                t.SustainedAlertSeconds += 1.0;
                t.CalmRestoreSeconds = Math.Max(8.0, t.CalmRestoreSeconds - 5.0);
                t.BackgroundHogCpuPercent = Math.Min(45.0, t.BackgroundHogCpuPercent + 10.0);
                t.ForegroundSaturationCpuPercent = Math.Min(95.0, t.ForegroundSaturationCpuPercent + 7.0);
                break;
            case GlobalGuardMode.Aggressive:
                t.CalmSampleIntervalMs = Math.Max(1000, t.CalmSampleIntervalMs - 500);
                t.CpuAlertPercent = Math.Max(60.0, t.CpuAlertPercent - 10.0);
                t.MinAvailableRamPercent = Math.Min(30.0, t.MinAvailableRamPercent + 5.0);
                t.MaxOvershootMs = Math.Max(25.0, t.MaxOvershootMs * 0.7);
                t.SustainedAlertSeconds = Math.Max(1.5, t.SustainedAlertSeconds - 1.0);
                t.CalmRestoreSeconds += 5.0;
                t.BackgroundHogCpuPercent = Math.Max(15.0, t.BackgroundHogCpuPercent - 7.0);
                break;
        }
        t.RescueMaxSuspendSeconds = Math.Min(30, t.RescueMaxSuspendSeconds);
        return t;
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

    public GuardConfig CloneDeep()
    {
        var c = (GuardConfig)MemberwiseClone();
        c.Thresholds = Thresholds.Clone();
        c.AppProfiles = new Dictionary<string, AppProfileMode>(AppProfiles, StringComparer.OrdinalIgnoreCase);
        return c;
    }

    /// <summary>
    /// Per-tick effective configuration: context-adjusted global mode and (optionally) forced simulation.
    /// The result is a private copy, so the engine thread never races with UI edits.
    /// </summary>
    public GuardConfig CloneForTick(GlobalGuardMode effectiveMode, bool forceDryRun, bool suppressHeadroom)
    {
        var c = CloneDeep();
        c.GlobalMode = effectiveMode;
        if (forceDryRun) c.DryRun = true;
        if (suppressHeadroom) c.EnableHeadroomPrompt = false;
        return c;
    }

    public void Sanitize()
    {
        Thresholds ??= new GuardThresholds();
        Thresholds.Sanitize();
        AppProfiles ??= new Dictionary<string, AppProfileMode>(StringComparer.OrdinalIgnoreCase);
        if (AppProfiles.Comparer != StringComparer.OrdinalIgnoreCase)
            AppProfiles = new Dictionary<string, AppProfileMode>(AppProfiles, StringComparer.OrdinalIgnoreCase);
        LearningModeHours = Math.Clamp(LearningModeHours, 1, 24 * 14);
        QuietHoursStartMinute = Math.Clamp(QuietHoursStartMinute, 0, 1439);
        QuietHoursEndMinute = Math.Clamp(QuietHoursEndMinute, 0, 1439);
        if (!Enum.IsDefined(GlobalMode)) GlobalMode = GlobalGuardMode.Balanced;
    }
}

public sealed class ConfigStore : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _sync = new();
    private FileSystemWatcher? _watcher;
    private System.Threading.Timer? _debounce;
    private long _lastSelfWriteTicks;
    private bool _disposed;

    public string ConfigPath { get; }
    public GuardConfig Current { get; private set; }

    /// <summary>Set when the file on disk was unreadable at startup and defaults were restored (a .bad backup is kept).</summary>
    public string? StartupProblem { get; private set; }

    public event Action<GuardConfig>? ConfigChanged;
    public event Action<string>? ConfigProblem;

    public ConfigStore(string configPath, bool watchForExternalEdits = true)
    {
        ConfigPath = configPath;
        Current = LoadOrCreate();
        if (watchForExternalEdits)
            StartWatching();
    }

    public GuardConfig Snapshot()
    {
        lock (_sync)
            return Current.CloneDeep();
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

            if (TryParse(out var parsed, out var error))
                return parsed!;

            BackupBadFile();
            StartupProblem = $"config.json was unreadable ({error}). A backup was saved as *.bad-* and defaults were restored.";
            var fresh = new GuardConfig();
            SaveInternal(fresh);
            return fresh;
        }
    }

    public void Update(Action<GuardConfig> mutator)
    {
        GuardConfig snapshot;
        lock (_sync)
        {
            mutator(Current);
            Current.Sanitize();
            SaveInternal(Current);
            snapshot = Current;
        }
        ConfigChanged?.Invoke(snapshot);
    }

    public void Replace(GuardConfig newConfig)
    {
        lock (_sync)
        {
            newConfig.Sanitize();
            Current = newConfig;
            SaveInternal(Current);
        }
        ConfigChanged?.Invoke(Current);
    }

    /// <summary>Re-reads config.json (used by the hot-reload watcher). A corrupt file is ignored and reported.</summary>
    public bool ReloadFromDisk()
    {
        GuardConfig? parsed;
        lock (_sync)
        {
            if (!File.Exists(ConfigPath))
                return false;
            if (!TryParse(out parsed, out var error))
            {
                ConfigProblem?.Invoke($"config.json has an error and was ignored: {error}");
                return false;
            }
            Current = parsed!;
        }
        ConfigChanged?.Invoke(Current);
        return true;
    }

    private bool TryParse(out GuardConfig? config, out string? error)
    {
        config = null;
        error = null;
        try
        {
            string json;
            using (var fs = new FileStream(ConfigPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs))
                json = sr.ReadToEnd();

            config = JsonSerializer.Deserialize<GuardConfig>(json, JsonOptions);
            if (config is null)
            {
                error = "empty document";
                return false;
            }
            config.Sanitize();
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private void BackupBadFile()
    {
        try
        {
            string bad = $"{ConfigPath}.bad-{DateTime.Now:yyyyMMdd-HHmmss}";
            File.Copy(ConfigPath, bad, overwrite: true);
        }
        catch
        {
        }
    }

    private void StartWatching()
    {
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(ConfigPath));
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                return;

            _watcher = new FileSystemWatcher(dir, Path.GetFileName(ConfigPath))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                EnableRaisingEvents = true
            };
            _watcher.Changed += OnFileEvent;
            _watcher.Created += OnFileEvent;
            _watcher.Renamed += OnFileEvent;
        }
        catch
        {
        }
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        if (_disposed) return;
        // Ignore the echo of our own atomic save.
        if (Environment.TickCount64 - Interlocked.Read(ref _lastSelfWriteTicks) < 800)
            return;

        _debounce?.Dispose();
        _debounce = new System.Threading.Timer(_ => ReloadFromDisk(), null, 350, Timeout.Infinite);
    }

    private void SaveInternal(GuardConfig config)
    {
        var dir = Path.GetDirectoryName(ConfigPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        Interlocked.Exchange(ref _lastSelfWriteTicks, Environment.TickCount64);
        var tmp = ConfigPath + ".tmp";
        var json = JsonSerializer.Serialize(config, JsonOptions);
        File.WriteAllText(tmp, json);
        File.Move(tmp, ConfigPath, overwrite: true);
        Interlocked.Exchange(ref _lastSelfWriteTicks, Environment.TickCount64);
    }

    public void Dispose()
    {
        _disposed = true;
        _watcher?.Dispose();
        _debounce?.Dispose();
    }
}
