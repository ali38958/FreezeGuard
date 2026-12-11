using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Core.Storage;

namespace FreezeGuard.Core.Services;

/// <summary>
/// Tracks high-level pressure episodes (start, peak CPU/overshoot, time-to-relief, post-relief overshoot, end)
/// and produces an honest, empirically computed Impact Receipt for the user.
/// </summary>
public sealed class ImpactTracker
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _sync = new();
    private readonly List<IncidentEpisode> _episodes = [];
    private readonly string _episodesFilePath;
    private readonly int _maxInMemory;

    // Active episode state
    private Guid? _activeId;
    private DateTimeOffset _activeStartUtc;
    private string _activeTrigger = string.Empty;
    private double _peakCpu;
    private double _peakOvershoot;
    private double _minAvailRam = 100.0;
    private int _liveMitigations;
    private int _simMitigations;
    private DateTimeOffset? _firstMitigationUtc;
    private double? _timeToReliefSec;
    private readonly List<double> _postReliefOvershoots = [];
    private bool _wasAlerted;

    public event Action<IncidentEpisode>? EpisodeCompleted;

    public ImpactTracker(string episodesFilePath, int maxInMemory = 500)
    {
        _episodesFilePath = episodesFilePath;
        _maxInMemory = maxInMemory;
        LoadFromDisk();
    }

    public void RecordTick(
        SystemSnapshot snapshot,
        PressureAlert alert,
        IReadOnlyList<ActionRecord> cycleActions,
        double reliefOvershootThresholdMs = 35.0)
    {
        IncidentEpisode? completed = null;

        lock (_sync)
        {
            if (alert.IsAlerted)
            {
                if (!_wasAlerted)
                {
                    _wasAlerted = true;
                    _activeId = Guid.NewGuid();
                    _activeStartUtc = snapshot.TimestampUtc;
                    _activeTrigger = alert.SummaryReason;
                    _peakCpu = snapshot.TotalCpuPercent;
                    _peakOvershoot = snapshot.SchedulerOvershootMs;
                    _minAvailRam = snapshot.AvailableRamPercent;
                    _liveMitigations = 0;
                    _simMitigations = 0;
                    _firstMitigationUtc = null;
                    _timeToReliefSec = null;
                    _postReliefOvershoots.Clear();
                }
                else
                {
                    _peakCpu = Math.Max(_peakCpu, snapshot.TotalCpuPercent);
                    _peakOvershoot = Math.Max(_peakOvershoot, snapshot.SchedulerOvershootMs);
                    _minAvailRam = Math.Min(_minAvailRam, snapshot.AvailableRamPercent);
                }

                foreach (var a in cycleActions)
                {
                    if (a.Kind is ActionKind.ThrottleStage1 or ActionKind.ThrottleStage2 or ActionKind.ThrottleStage3 or ActionKind.RescueSuspend)
                    {
                        if (a.IsDryRun)
                            _simMitigations++;
                        else if (a.Succeeded)
                        {
                            _liveMitigations++;
                            _firstMitigationUtc ??= a.TimestampUtc;
                        }
                    }
                }

                if (_firstMitigationUtc.HasValue)
                {
                    _postReliefOvershoots.Add(snapshot.SchedulerOvershootMs);
                    if (!_timeToReliefSec.HasValue && snapshot.SchedulerOvershootMs <= reliefOvershootThresholdMs)
                    {
                        _timeToReliefSec = Math.Max(0.0, (snapshot.TimestampUtc - _activeStartUtc).TotalSeconds);
                    }
                }
            }
            else if (_wasAlerted && _activeId.HasValue)
            {
                _wasAlerted = false;
                double postAvg = _postReliefOvershoots.Count > 0
                    ? _postReliefOvershoots.Average()
                    : snapshot.SchedulerOvershootMs;

                completed = new IncidentEpisode(
                    Id: _activeId.Value,
                    StartUtc: _activeStartUtc,
                    EndUtc: snapshot.TimestampUtc,
                    Trigger: _activeTrigger,
                    PeakCpuPercent: Math.Round(_peakCpu, 1),
                    PeakOvershootMs: Math.Round(_peakOvershoot, 1),
                    MinAvailableRamPercent: Math.Round(_minAvailRam, 1),
                    MitigationsApplied: _liveMitigations,
                    MitigationsSimulated: _simMitigations,
                    TimeToReliefSeconds: _timeToReliefSec.HasValue ? Math.Round(_timeToReliefSec.Value, 2) : null,
                    PostReliefAvgOvershootMs: Math.Round(postAvg, 1),
                    Resolved: true);

                _activeId = null;
                _episodes.Add(completed);
                if (_episodes.Count > _maxInMemory)
                    _episodes.RemoveRange(0, _episodes.Count - _maxInMemory);

                AppendToDiskUnsafe(completed);
            }
        }

        if (completed is not null)
            EpisodeCompleted?.Invoke(completed);
    }

    public IReadOnlyList<IncidentEpisode> GetEpisodes()
    {
        lock (_sync)
            return _episodes.ToList();
    }

    public ImpactSummary Summarize(IReadOnlyList<ActionRecord> history, TimeSpan? window = null)
    {
        DateTimeOffset cutoff = window.HasValue ? DateTimeOffset.UtcNow - window.Value : DateTimeOffset.MinValue;

        List<IncidentEpisode> eps;
        lock (_sync)
        {
            eps = _episodes.Where(e => e.StartUtc >= cutoff).ToList();
        }

        var recs = history.Where(r => r.TimestampUtc >= cutoff).ToList();

        int liveEpCount = eps.Count(e => e.WasLive);
        int simEpCount = eps.Count(e => !e.WasLive);

        var ttr = eps
            .Where(e => e.TimeToReliefSeconds.HasValue && e.WasLive)
            .Select(e => e.TimeToReliefSeconds!.Value)
            .OrderBy(x => x)
            .ToList();
        double? medianTtr = ttr.Count > 0 ? ttr[ttr.Count / 2] : null;

        var liveEps = eps.Where(e => e.WasLive).ToList();
        double? avgPeakOv = liveEps.Count > 0 ? Math.Round(liveEps.Average(e => e.PeakOvershootMs), 1) : null;
        double? avgPostOv = liveEps.Count > 0 ? Math.Round(liveEps.Average(e => e.PostReliefAvgOvershootMs), 1) : null;

        int mitApplied = recs.Count(r => !r.IsDryRun && r.Succeeded &&
            r.Kind is ActionKind.ThrottleStage1 or ActionKind.ThrottleStage2 or ActionKind.ThrottleStage3);
        int mitSim = recs.Count(r => r.IsDryRun &&
            r.Kind is ActionKind.ThrottleStage1 or ActionKind.ThrottleStage2 or ActionKind.ThrottleStage3);
        int hangs = recs.Count(r => r.Kind == ActionKind.HangDetected);
        int rescues = recs.Count(r => r.Kind == ActionKind.RescueSuspend && !r.IsDryRun && r.Succeeded);
        int watchdogRec = recs.Count(r => r.Kind == ActionKind.WatchdogRecovery);
        int userUndos = recs.Count(r => r.Kind == ActionKind.UserUndo);
        double totalAlertSec = eps.Sum(e => e.DurationSeconds);

        string headline;
        if (eps.Count == 0 && mitApplied == 0 && mitSim == 0)
        {
            headline = "Everything has stayed smooth — 0 overload episodes recorded in this window.";
        }
        else if (liveEpCount > 0 && avgPeakOv.HasValue && avgPostOv.HasValue)
        {
            string ttrPart = medianTtr.HasValue ? $", median relief in {medianTtr.Value:F1}s" : string.Empty;
            headline = $"{liveEpCount} pressure incident(s) eased{ttrPart}; scheduler overshoot moved from {avgPeakOv.Value:F1} ms peak to {avgPostOv.Value:F1} ms post-action.";
        }
        else if (mitSim > 0)
        {
            headline = $"Previewed {mitSim} mitigation(s) across {eps.Count} episode(s) in Simulation / Learning mode.";
        }
        else
        {
            headline = $"Tracked {eps.Count} pressure episode(s), {hangs} hang diagnosis(es), and {mitApplied} live mitigation(s).";
        }

        return new ImpactSummary(
            Incidents: eps.Count,
            LiveIncidents: liveEpCount,
            SimulatedIncidents: simEpCount,
            MedianTimeToReliefSeconds: medianTtr,
            AvgPeakOvershootMs: avgPeakOv,
            AvgPostReliefOvershootMs: avgPostOv,
            MitigationsApplied: mitApplied,
            MitigationsSimulated: mitSim,
            HangsDiagnosed: hangs,
            Rescues: rescues,
            WatchdogRecoveries: watchdogRec,
            UserUndos: userUndos,
            TotalAlertedSeconds: Math.Round(totalAlertSec, 1),
            Headline: headline);
    }

    private void AppendToDiskUnsafe(IncidentEpisode ep)
    {
        try
        {
            JsonlRotation.RotateIfOversized(_episodesFilePath, 2L * 1024 * 1024, 3);
            var line = JsonSerializer.Serialize(ep, JsonOptions);
            File.AppendAllText(_episodesFilePath, line + Environment.NewLine, Encoding.UTF8);
        }
        catch
        {
        }
    }

    private void LoadFromDisk()
    {
        if (!File.Exists(_episodesFilePath))
            return;

        try
        {
            foreach (var line in File.ReadLines(_episodesFilePath).TakeLast(_maxInMemory))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var ep = JsonSerializer.Deserialize<IncidentEpisode>(line, JsonOptions);
                    if (ep is not null)
                        _episodes.Add(ep);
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
}
