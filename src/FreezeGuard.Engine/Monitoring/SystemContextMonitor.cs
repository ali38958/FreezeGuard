using FreezeGuard.Core.Configuration;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Engine.Native;

namespace FreezeGuard.Engine.Monitoring;

/// <summary>
/// Evaluates Windows user context (Fullscreen Gaming, Presentation, Battery Saver, Idle)
/// and calculates effective per-tick mode and notification quiet rules.
/// </summary>
public sealed class SystemContextMonitor
{
    public static SystemContextSnapshot ReadCurrentContext() => Win32Helpers.QuerySystemContext();

    public static (GlobalGuardMode EffectiveMode, bool SuppressToasts, bool SuppressHeadroom, int CalmIntervalMs)
        ResolveEffectiveBehavior(SystemContextSnapshot ctx, GuardConfig config)
    {
        var thresholds = config.GetEffectiveThresholds();
        bool suppressToasts = !config.ToastsEnabled || IsWithinQuietHours(config, DateTime.Now);
        bool suppressHeadroom = !config.EnableHeadroomPrompt;
        GlobalGuardMode mode = config.GlobalMode;
        int calmMs = thresholds.CalmSampleIntervalMs;

        if (config.AutoContextModes)
        {
            switch (ctx.Mode)
            {
                case ContextMode.Gaming:
                    suppressToasts = true;
                    suppressHeadroom = true;
                    mode = GlobalGuardMode.Light;
                    break;
                case ContextMode.Presentation:
                    suppressToasts = true;
                    suppressHeadroom = true;
                    mode = GlobalGuardMode.Light;
                    break;
                case ContextMode.BatterySaver:
                    mode = GlobalGuardMode.Light;
                    break;
            }
        }

        if (ctx.IdleSeconds >= thresholds.IdleAfterSeconds)
        {
            calmMs = Math.Max(calmMs, thresholds.IdleSampleIntervalMs);
        }

        return (mode, suppressToasts, suppressHeadroom, calmMs);
    }

    public static bool IsWithinQuietHours(GuardConfig config, DateTime localNow)
    {
        if (!config.QuietHoursEnabled)
            return false;

        int curMin = localNow.Hour * 60 + localNow.Minute;
        int start = config.QuietHoursStartMinute;
        int end = config.QuietHoursEndMinute;

        if (start == end)
            return true;
        if (start < end)
            return curMin >= start && curMin < end;

        // Wraps past midnight (e.g. 22:00 -> 07:00)
        return curMin >= start || curMin < end;
    }
}
