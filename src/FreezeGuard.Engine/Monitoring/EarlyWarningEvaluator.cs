using FreezeGuard.Core.Configuration;
using FreezeGuard.Core.Contracts;

namespace FreezeGuard.Engine.Monitoring;

/// <summary>
/// Member 1: Evaluates sustained pressure alerts (CPU > 85%, Avail RAM < 15%, Overshoot > 50ms for >= 3s)
/// and 15s calm recovery hysteresis, plus foreground CPU saturation detection for Headroom prompts.
/// </summary>
public sealed class EarlyWarningEvaluator
{
    private DateTimeOffset? _breachStartUtc;
    private DateTimeOffset? _calmStartUtc;
    private DateTimeOffset? _fgSaturationStartUtc;
    private int _lastFgSaturatorPid;
    private readonly HashSet<string> _dismissedHeadroomKeys = new(StringComparer.Ordinal);
    private bool _isAlerted;

    public bool IsAlerted => _isAlerted;

    public void Reset()
    {
        _breachStartUtc = null;
        _calmStartUtc = null;
        _fgSaturationStartUtc = null;
        _isAlerted = false;
    }

    public void DismissHeadroomPrompt(ProcessIdentity identity)
    {
        _dismissedHeadroomKeys.Add(identity.UniqueKey);
    }

    public PressureAlert Evaluate(SystemSnapshot snapshot, GuardConfig config)
    {
        var now = snapshot.TimestampUtc;
        var thresholds = config.GetEffectiveThresholds();

        var triggers = AlertTriggerFlags.None;
        var triggerDescriptions = new List<string>(3);

        if (snapshot.TotalCpuPercent > thresholds.CpuAlertPercent)
        {
            triggers |= AlertTriggerFlags.HighCpu;
            triggerDescriptions.Add($"Total CPU {snapshot.TotalCpuPercent:F1}% > {thresholds.CpuAlertPercent:F0}%");
        }

        if (snapshot.AvailableRamPercent < thresholds.MinAvailableRamPercent)
        {
            triggers |= AlertTriggerFlags.LowMemory;
            triggerDescriptions.Add($"Avail RAM {snapshot.AvailableRamPercent:F1}% < {thresholds.MinAvailableRamPercent:F0}%");
        }

        if (snapshot.SchedulerOvershootMs > thresholds.MaxOvershootMs)
        {
            triggers |= AlertTriggerFlags.SchedulerOvershoot;
            triggerDescriptions.Add($"Probe overshoot {snapshot.SchedulerOvershootMs:F1}ms > {thresholds.MaxOvershootMs:F0}ms");
        }

        double sustainedSec = 0.0;
        double calmSec = 0.0;

        if (triggers != AlertTriggerFlags.None)
        {
            _calmStartUtc = null;
            _breachStartUtc ??= now;
            sustainedSec = Math.Max(0.0, (now - _breachStartUtc.Value).TotalSeconds);

            if (sustainedSec >= thresholds.SustainedAlertSeconds)
            {
                _isAlerted = true;
            }
        }
        else
        {
            _breachStartUtc = null;
            _calmStartUtc ??= now;
            calmSec = Math.Max(0.0, (now - _calmStartUtc.Value).TotalSeconds);

            if (_isAlerted && calmSec >= thresholds.CalmRestoreSeconds)
            {
                _isAlerted = false;
            }
        }

        // Team Feature #2: Detect if the active foreground app ITSELF is saturating CPU for >= SustainedAlertSeconds
        bool headroomEligible = false;
        ProcessSample? fgSaturator = null;

        if (config.EnableHeadroomPrompt)
        {
            var fgProc = snapshot.Processes.FirstOrDefault(p => p.Identity.Pid == snapshot.ForegroundPid)
                         ?? snapshot.Processes.FirstOrDefault(p => p.IsForeground);

            if (fgProc is not null &&
                !fgProc.IsProtected &&
                fgProc.RoleState != ProcessRoleState.HeadroomLimited &&
                !_dismissedHeadroomKeys.Contains(fgProc.Identity.UniqueKey) &&
                fgProc.CpuPercent > thresholds.ForegroundSaturationCpuPercent)
            {
                if (_lastFgSaturatorPid != fgProc.Identity.Pid)
                {
                    _lastFgSaturatorPid = fgProc.Identity.Pid;
                    _fgSaturationStartUtc = now;
                }
                else
                {
                    _fgSaturationStartUtc ??= now;
                }

                double fgSec = (now - _fgSaturationStartUtc.Value).TotalSeconds;
                if (fgSec >= thresholds.SustainedAlertSeconds)
                {
                    triggers |= AlertTriggerFlags.ForegroundCpuSaturation;
                    headroomEligible = true;
                    fgSaturator = fgProc;
                }
            }
            else
            {
                _fgSaturationStartUtc = null;
                _lastFgSaturatorPid = 0;
            }
        }

        string summary;
        if (_isAlerted && triggerDescriptions.Count > 0)
        {
            summary = $"{string.Join(", ", triggerDescriptions)} (for {sustainedSec:F1}s)";
        }
        else if (_isAlerted)
        {
            summary = $"Alerted — recovering ({calmSec:F1}s / {thresholds.CalmRestoreSeconds:F0}s calm)";
        }
        else if (triggerDescriptions.Count > 0)
        {
            summary = $"Pre-alert: {string.Join(", ", triggerDescriptions)} ({sustainedSec:F1}s / {thresholds.SustainedAlertSeconds:F1}s)";
        }
        else
        {
            summary = "System calm";
        }

        return new PressureAlert(
            IsAlerted: _isAlerted,
            ActiveTriggers: triggers,
            SustainedSeconds: Math.Round(sustainedSec, 1),
            CalmSeconds: Math.Round(calmSec, 1),
            SummaryReason: summary,
            HeadroomPromptEligible: headroomEligible,
            ForegroundSaturator: fgSaturator);
    }
}
