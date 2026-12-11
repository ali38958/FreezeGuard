using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;
using System.Text;

namespace FreezeGuard.Engine.Mitigation;

/// <summary>
/// Zero-disk-I/O heartbeat channel between Engine and Watchdog via a small named MemoryMappedFile.
/// Allows the Watchdog to detect an engine loop stall even when the process has not terminated.
/// </summary>
public sealed class EngineHeartbeatChannel : IDisposable
{
    private const int CapacityBytes = 16; // [0..8]: UtcTicks (long), [8..12]: EnginePid (int)
    private readonly string _mapName;
    private MemoryMappedFile? _mmf;
    private MemoryMappedViewAccessor? _view;

    public EngineHeartbeatChannel(string baseDirectory)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(baseDirectory).ToLowerInvariant())))[..16];
        _mapName = $@"Local\FreezeGuard_HB_{hash}";
    }

    public void Beat(int enginePid, DateTimeOffset utcNow)
    {
        try
        {
            EnsureOpen(createIfMissing: true);
            if (_view is null) return;
            _view.Write(0, utcNow.UtcTicks);
            _view.Write(8, enginePid);
        }
        catch
        {
        }
    }

    public bool TryReadLastBeat(out int enginePid, out DateTimeOffset lastBeatUtc)
    {
        enginePid = 0;
        lastBeatUtc = DateTimeOffset.MinValue;
        try
        {
            EnsureOpen(createIfMissing: false);
            if (_view is null) return false;
            long ticks = _view.ReadInt64(0);
            int pid = _view.ReadInt32(8);
            if (ticks <= 0 || pid <= 0) return false;

            enginePid = pid;
            lastBeatUtc = new DateTimeOffset(ticks, TimeSpan.Zero);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void EnsureOpen(bool createIfMissing)
    {
        if (_mmf is not null && _view is not null)
            return;

        _mmf = createIfMissing
            ? MemoryMappedFile.CreateOrOpen(_mapName, CapacityBytes)
            : MemoryMappedFile.OpenExisting(_mapName);
        _view = _mmf.CreateViewAccessor(0, CapacityBytes);
    }

    public void Dispose()
    {
        _view?.Dispose();
        _mmf?.Dispose();
        _view = null;
        _mmf = null;
    }
}
