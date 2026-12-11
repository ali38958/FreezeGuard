using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FreezeGuard.Core.Contracts;

namespace FreezeGuard.Core.Storage;

public sealed class RuntimePaths
{
    public string BaseDirectory { get; }
    public string ConfigPath => Path.Combine(BaseDirectory, "config.json");
    public string JournalPath => Path.Combine(BaseDirectory, "journal.json");
    public string HistoryPath => Path.Combine(BaseDirectory, "history.jsonl");
    public string EpisodesPath => Path.Combine(BaseDirectory, "episodes.jsonl");
    public string ActiveToolsPath => Path.Combine(BaseDirectory, "active_tools.json");
    public string HeartbeatPath => Path.Combine(BaseDirectory, "engine.heartbeat");
    public string CleanShutdownPath => Path.Combine(BaseDirectory, "engine.cleanexit");
    public string BenchmarksDirectory => Path.Combine(BaseDirectory, "benchmarks");

    public RuntimePaths(string? baseDirectory = null)
    {
        BaseDirectory = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : Path.GetFullPath(baseDirectory);
        Directory.CreateDirectory(BaseDirectory);
    }
}

public sealed record RegisteredToolEntry(
    int Pid,
    long StartTimeUtcTicks,
    string ToolName,
    DateTimeOffset StartedAtUtc);

public sealed class ChildToolRegistry
{
    private const string MutexName = @"Local\FreezeGuard_ToolRegistryMutex";
    private readonly string _registryPath;

    public ChildToolRegistry(string registryPath)
    {
        _registryPath = registryPath;
    }

    public void RegisterTool(int pid, long startTimeUtcTicks, string toolName)
    {
        using var mutex = new Mutex(false, MutexName);
        var locked = false;
        try
        {
            try { locked = mutex.WaitOne(TimeSpan.FromSeconds(2)); }
            catch (AbandonedMutexException) { locked = true; }

            var list = ReadInternal();
            list.RemoveAll(x => x.Pid == pid);
            list.Add(new RegisteredToolEntry(pid, startTimeUtcTicks, toolName, DateTimeOffset.UtcNow));
            WriteInternal(list);
        }
        catch
        {
            // Best-effort diagnostic tag registry
        }
        finally
        {
            if (locked)
            {
                try { mutex.ReleaseMutex(); } catch { }
            }
        }
    }

    public void UnregisterTool(int pid)
    {
        using var mutex = new Mutex(false, MutexName);
        var locked = false;
        try
        {
            try { locked = mutex.WaitOne(TimeSpan.FromSeconds(2)); }
            catch (AbandonedMutexException) { locked = true; }

            var list = ReadInternal();
            if (list.RemoveAll(x => x.Pid == pid) > 0)
                WriteInternal(list);
        }
        catch
        {
        }
        finally
        {
            if (locked)
            {
                try { mutex.ReleaseMutex(); } catch { }
            }
        }
    }

    public Dictionary<int, RegisteredToolEntry> GetSnapshot()
    {
        try
        {
            var list = ReadInternal();
            var map = new Dictionary<int, RegisteredToolEntry>();
            foreach (var item in list)
                map[item.Pid] = item;
            return map;
        }
        catch
        {
            return [];
        }
    }

    private List<RegisteredToolEntry> ReadInternal()
    {
        if (!File.Exists(_registryPath))
            return [];
        var json = File.ReadAllText(_registryPath);
        return JsonSerializer.Deserialize<List<RegisteredToolEntry>>(json) ?? [];
    }

    private void WriteInternal(List<RegisteredToolEntry> items)
    {
        var tmp = _registryPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(items));
        File.Move(tmp, _registryPath, overwrite: true);
    }
}

public static class JsonlRotation
{
    public static void RotateIfOversized(string path, long maxBytes, int maxArchives)
    {
        try
        {
            if (!File.Exists(path))
                return;

            var info = new FileInfo(path);
            if (info.Length < maxBytes)
                return;

            string dir = Path.GetDirectoryName(path) ?? string.Empty;
            string stem = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);

            for (int i = maxArchives; i >= 1; i--)
            {
                string src = i == 1
                    ? path
                    : Path.Combine(dir, $"{stem}.{i - 1}{ext}");
                string dst = Path.Combine(dir, $"{stem}.{i}{ext}");

                if (!File.Exists(src))
                    continue;

                if (i == maxArchives && File.Exists(dst))
                    File.Delete(dst);

                File.Move(src, dst, overwrite: true);
            }
        }
        catch
        {
        }
    }
}

public sealed class IncidentHistoryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _sync = new();
    private readonly List<ActionRecord> _records = [];
    private readonly int _maxInMemory;
    private readonly long _maxFileBytes;
    private readonly int _maxArchives;

    public string HistoryFilePath { get; }

    public event Action<ActionRecord>? RecordAdded;

    public IncidentHistoryStore(
        string historyFilePath,
        int maxInMemory = 2000,
        long maxFileBytes = 5L * 1024 * 1024,
        int maxArchives = 3)
    {
        HistoryFilePath = historyFilePath;
        _maxInMemory = maxInMemory;
        _maxFileBytes = Math.Max(4096, maxFileBytes);
        _maxArchives = Math.Clamp(maxArchives, 1, 10);
        LoadRecentFromDisk();
    }

    public void Append(ActionRecord record)
    {
        lock (_sync)
        {
            _records.Add(record);
            if (_records.Count > _maxInMemory)
                _records.RemoveRange(0, _records.Count - _maxInMemory);

            try
            {
                JsonlRotation.RotateIfOversized(HistoryFilePath, _maxFileBytes, _maxArchives);
                var line = JsonSerializer.Serialize(record, JsonOptions);
                File.AppendAllText(HistoryFilePath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // Keep UI/engine alive even if disk log is locked transiently
            }
        }

        RecordAdded?.Invoke(record);
    }

    public IReadOnlyList<ActionRecord> GetAll()
    {
        lock (_sync)
        {
            return _records.ToList();
        }
    }

    public void ExportToCsv(string csvFilePath)
    {
        var snapshot = GetAll();
        var sb = new StringBuilder();
        sb.AppendLine("TimestampUtc,Kind,DryRun,Succeeded,Pid,ProcessName,Summary,Reason,BeforeState,AfterState,Error");

        foreach (var r in snapshot)
        {
            sb.Append(EscapeCsv(r.TimestampUtc.ToString("O"))).Append(',');
            sb.Append(EscapeCsv(r.Kind.ToString())).Append(',');
            sb.Append(r.IsDryRun ? "true" : "false").Append(',');
            sb.Append(r.Succeeded ? "true" : "false").Append(',');
            sb.Append(r.Pid).Append(',');
            sb.Append(EscapeCsv(r.ProcessName)).Append(',');
            sb.Append(EscapeCsv(r.Summary)).Append(',');
            sb.Append(EscapeCsv(r.Reason)).Append(',');
            sb.Append(EscapeCsv(r.BeforeState)).Append(',');
            sb.Append(EscapeCsv(r.AfterState)).Append(',');
            sb.AppendLine(EscapeCsv(r.ErrorMessage ?? string.Empty));
        }

        File.WriteAllText(csvFilePath, sb.ToString(), Encoding.UTF8);
    }

    private void LoadRecentFromDisk()
    {
        if (!File.Exists(HistoryFilePath))
            return;

        try
        {
            var lines = File.ReadLines(HistoryFilePath).TakeLast(_maxInMemory);
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                try
                {
                    var rec = JsonSerializer.Deserialize<ActionRecord>(line, JsonOptions);
                    if (rec is not null)
                        _records.Add(rec);
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }

    private static string EscapeCsv(string value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            return $"\"{value.Replace("\"", "\"\"")}\"";
        return value;
    }
}
