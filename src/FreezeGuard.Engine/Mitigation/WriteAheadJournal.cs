using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FreezeGuard.Core.Contracts;

namespace FreezeGuard.Engine.Mitigation;

/// <summary>
/// Member 2: Crash-safe Write-Ahead JSON Journal.
/// Every mutation persists PID, exact CreationTime ticks, and immutable original baseline values
/// atomically (FlushToDisk + atomic rename under a named mutex) BEFORE changing any OS setting.
/// </summary>
public sealed class WriteAheadJournal
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _journalPath;
    private readonly string _mutexName;
    private readonly int _ownerPid;

    public string JournalPath => _journalPath;

    public WriteAheadJournal(string journalPath, int? ownerPid = null)
    {
        _journalPath = Path.GetFullPath(journalPath);
        _ownerPid = ownerPid ?? Environment.ProcessId;

        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(_journalPath.ToLowerInvariant()));
        var shortHash = Convert.ToHexString(hashBytes)[..16];
        _mutexName = $@"Local\FreezeGuard_Journal_{shortHash}";
    }

    public JournalDocument ReadDocument()
    {
        return ExecuteLocked(() => ReadDocumentUnsafe());
    }

    public IReadOnlyList<JournalEntry> GetEntries()
    {
        return ExecuteLocked(() => ReadDocumentUnsafe().Entries.ToList());
    }

    public IReadOnlyDictionary<string, JournalEntry> GetActiveEntriesMap()
    {
        return ExecuteLocked(() =>
        {
            var doc = ReadDocumentUnsafe();
            var dict = new Dictionary<string, JournalEntry>(StringComparer.Ordinal);
            foreach (var e in doc.Entries)
            {
                dict[e.UniqueKey] = e;
            }
            return dict;
        });
    }

    /// <summary>
    /// Write-Ahead Registration: Captures and flushes the immutable original baseline to disk
    /// BEFORE any Win32 setter runs. Never overwrites an already-captured baseline for the same (Pid, StartTimeTicks).
    /// </summary>
    public JournalEntry WriteAheadPrepare(
        ProcessIdentity identity,
        JournalBaseline capturedBaselineIfNew,
        Action<JournalEntry> preMutationStateUpdater)
    {
        return ExecuteLocked(() =>
        {
            var doc = ReadDocumentUnsafe();

            // Evict any stale entry that had the same PID with a DIFFERENT StartTimeUtcTicks (reused PID)
            doc.Entries.RemoveAll(e => e.Pid == identity.Pid && e.StartTimeUtcTicks != identity.StartTimeUtcTicks);

            var existing = doc.Entries.FirstOrDefault(
                e => e.Pid == identity.Pid && e.StartTimeUtcTicks == identity.StartTimeUtcTicks);

            if (existing is null)
            {
                existing = new JournalEntry
                {
                    Pid = identity.Pid,
                    StartTimeUtcTicks = identity.StartTimeUtcTicks,
                    ProcessName = identity.Name,
                    ExecutablePath = identity.ExecutablePath,
                    FirstModifiedUtc = DateTimeOffset.UtcNow,
                    LastUpdatedUtc = DateTimeOffset.UtcNow,
                    Baseline = capturedBaselineIfNew
                };
                doc.Entries.Add(existing);
            }
            else
            {
                existing.LastUpdatedUtc = DateTimeOffset.UtcNow;
            }

            preMutationStateUpdater(existing);
            doc.SchemaVersion = JournalDocument.CurrentSchemaVersion;
            doc.OwnerEnginePid = _ownerPid;
            doc.UpdatedAtUtc = DateTimeOffset.UtcNow;

            WriteDocumentAtomicUnsafe(doc);
            return CloneEntry(existing);
        });
    }

    public bool TryGetEntry(int pid, long startTimeUtcTicks, out JournalEntry? entry)
    {
        JournalEntry? found = null;
        ExecuteLocked(() =>
        {
            var doc = ReadDocumentUnsafe();
            var match = doc.Entries.FirstOrDefault(e => e.Pid == pid && e.StartTimeUtcTicks == startTimeUtcTicks);
            if (match is not null)
                found = CloneEntry(match);
        });
        entry = found;
        return found is not null;
    }

    public void UpdateExistingEntry(int pid, long startTimeUtcTicks, Action<JournalEntry> updater)
    {
        ExecuteLocked(() =>
        {
            var doc = ReadDocumentUnsafe();
            var existing = doc.Entries.FirstOrDefault(e => e.Pid == pid && e.StartTimeUtcTicks == startTimeUtcTicks);
            if (existing is null)
                return;

            updater(existing);
            existing.LastUpdatedUtc = DateTimeOffset.UtcNow;
            doc.UpdatedAtUtc = DateTimeOffset.UtcNow;
            WriteDocumentAtomicUnsafe(doc);
        });
    }

    public void RemoveEntry(int pid, long startTimeUtcTicks)
    {
        ExecuteLocked(() =>
        {
            var doc = ReadDocumentUnsafe();
            if (doc.Entries.RemoveAll(e => e.Pid == pid && e.StartTimeUtcTicks == startTimeUtcTicks) > 0)
            {
                doc.UpdatedAtUtc = DateTimeOffset.UtcNow;
                WriteDocumentAtomicUnsafe(doc);
            }
        });
    }

    public void ReplaceRemainingEntries(IEnumerable<JournalEntry> remainingEntries)
    {
        ExecuteLocked(() =>
        {
            var doc = new JournalDocument
            {
                SchemaVersion = JournalDocument.CurrentSchemaVersion,
                OwnerEnginePid = _ownerPid,
                UpdatedAtUtc = DateTimeOffset.UtcNow,
                Entries = remainingEntries.ToList()
            };
            WriteDocumentAtomicUnsafe(doc);
        });
    }

    private JournalDocument ReadDocumentUnsafe()
    {
        if (!File.Exists(_journalPath))
            return new JournalDocument { OwnerEnginePid = _ownerPid };

        try
        {
            var json = File.ReadAllText(_journalPath, Encoding.UTF8);
            var doc = JsonSerializer.Deserialize<JournalDocument>(json, JsonOptions);
            return NormalizeLoadedDocument(doc);
        }
        catch
        {
            // Check if .tmp exists from an interrupted move
            var tmp = _journalPath + ".tmp";
            if (File.Exists(tmp))
            {
                try
                {
                    var json = File.ReadAllText(tmp, Encoding.UTF8);
                    var doc = JsonSerializer.Deserialize<JournalDocument>(json, JsonOptions);
                    return NormalizeLoadedDocument(doc);
                }
                catch
                {
                }
            }
            return new JournalDocument { OwnerEnginePid = _ownerPid };
        }
    }

    private JournalDocument NormalizeLoadedDocument(JournalDocument? doc)
    {
        if (doc is null)
            return new JournalDocument { OwnerEnginePid = _ownerPid };

        if (doc.SchemaVersion <= 0)
            doc.SchemaVersion = 1;

        // Migrate v1 -> v2 in-memory seamlessly (v2 shares field structure, adds explicit versioning)
        if (doc.SchemaVersion < JournalDocument.CurrentSchemaVersion)
            doc.SchemaVersion = JournalDocument.CurrentSchemaVersion;

        doc.Entries ??= [];
        return doc;
    }

    private void WriteDocumentAtomicUnsafe(JournalDocument doc)
    {
        var dir = Path.GetDirectoryName(_journalPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tmpPath = _journalPath + ".tmp";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(doc, JsonOptions);

        using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(flushToDisk: true);
        }

        File.Move(tmpPath, _journalPath, overwrite: true);
    }

    private T ExecuteLocked<T>(Func<T> action)
    {
        using var mutex = new Mutex(false, _mutexName);
        bool acquired = false;
        try
        {
            try
            {
                acquired = mutex.WaitOne(TimeSpan.FromSeconds(5));
            }
            catch (AbandonedMutexException)
            {
                // Critically important: If the Engine was force-killed while holding the journal mutex,
                // AbandonedMutexException means WE now own the mutex so Watchdog/--restore can recover cleanly!
                acquired = true;
            }
            return action();
        }
        finally
        {
            if (acquired)
            {
                try { mutex.ReleaseMutex(); } catch { }
            }
        }
    }

    private void ExecuteLocked(Action action)
    {
        ExecuteLocked(() =>
        {
            action();
            return true;
        });
    }

    private static JournalEntry CloneEntry(JournalEntry src) => new()
    {
        Pid = src.Pid,
        StartTimeUtcTicks = src.StartTimeUtcTicks,
        ProcessName = src.ProcessName,
        ExecutablePath = src.ExecutablePath,
        FirstModifiedUtc = src.FirstModifiedUtc,
        LastUpdatedUtc = src.LastUpdatedUtc,
        Baseline = src.Baseline,
        CurrentThrottleStage = src.CurrentThrottleStage,
        IsForegroundBoosted = src.IsForegroundBoosted,
        IsHeadroomLimited = src.IsHeadroomLimited,
        IsSuspended = src.IsSuspended,
        SuspendedAtUtc = src.SuspendedAtUtc,
        ResumeDeadlineUtc = src.ResumeDeadlineUtc,
        LastReason = src.LastReason
    };
}
