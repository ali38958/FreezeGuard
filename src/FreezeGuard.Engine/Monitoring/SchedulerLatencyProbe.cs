using System.Diagnostics;

namespace FreezeGuard.Engine.Monitoring;

/// <summary>
/// Member 1: Dedicated normal-priority probe thread sleeping 50 ms and measuring OS scheduler wakeup overshoot.
/// </summary>
public sealed class SchedulerLatencyProbe : IDisposable
{
    private readonly Func<int> _sleepMsProvider;
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _thread;
    private double _latestOvershootMs;
    private double _peakSinceLastReadMs;
    private readonly object _sync = new();

    public double LatestOvershootMs
    {
        get { lock (_sync) return _latestOvershootMs; }
    }

    public SchedulerLatencyProbe(Func<int>? sleepMsProvider = null)
    {
        _sleepMsProvider = sleepMsProvider ?? (() => 50);
        _thread = new Thread(ProbeLoop)
        {
            Name = "FreezeGuard.SchedulerLatencyProbe",
            IsBackground = true,
            Priority = ThreadPriority.Normal
        };
    }

    public void Start()
    {
        if (!_thread.IsAlive)
            _thread.Start();
    }

    /// <summary>
    /// Returns the maximum scheduler overshoot observed since the previous sampler cycle,
    /// ensuring transient scheduler stalls between 500ms/2000ms samples are never missed.
    /// </summary>
    public double ConsumePeakOvershootMs()
    {
        lock (_sync)
        {
            double val = Math.Max(_latestOvershootMs, _peakSinceLastReadMs);
            _peakSinceLastReadMs = _latestOvershootMs;
            return val;
        }
    }

    private void ProbeLoop()
    {
        var token = _cts.Token;
        while (!token.IsCancellationRequested)
        {
            int targetMs = Math.Clamp(_sleepMsProvider(), 10, 500);
            long t0 = Stopwatch.GetTimestamp();
            Thread.Sleep(targetMs);
            if (token.IsCancellationRequested)
                break;

            double elapsedMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            double overshoot = Math.Max(0.0, elapsedMs - targetMs);

            lock (_sync)
            {
                _latestOvershootMs = overshoot;
                if (overshoot > _peakSinceLastReadMs)
                    _peakSinceLastReadMs = overshoot;
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        if (_thread.IsAlive)
            _thread.Join(TimeSpan.FromMilliseconds(250));
        _cts.Dispose();
    }
}
