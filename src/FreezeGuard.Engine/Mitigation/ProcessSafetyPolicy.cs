using FreezeGuard.Core.Contracts;

namespace FreezeGuard.Engine.Mitigation;

/// <summary>
/// Enforces strict exclusion rules: never throttle or suspend the foreground app,
/// Windows system processes, shell, input, audio pipeline, security/AV software, or FreezeGuard itself.
/// </summary>
public sealed class ProcessSafetyPolicy
{
    private static readonly HashSet<string> CriticalProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        // Kernel & Windows core subsystems
        "System", "Idle", "Registry", "Secure System", "Memory Compression",
        "smss.exe", "csrss.exe", "wininit.exe", "services.exe", "lsass.exe", "lsaiso.exe",
        "svchost.exe", "winlogon.exe", "dwm.exe", "fontdrvhost.exe", "sihost.exe",
        "taskhostw.exe", "RuntimeBroker.exe", "SystemSettings.exe", "spoolsv.exe",
        "WmiPrvSE.exe", "dllhost.exe", "drvinst.exe", "audiodg.exe", "dasHost.exe",
        "WUDFHost.exe", "vmmem", "vmmemWSL", "wslservice.exe",

        // Windows Shell, Desktop & Task Management
        "explorer.exe", "ShellExperienceHost.exe", "StartMenuExperienceHost.exe",
        "SearchHost.exe", "SearchApp.exe", "SearchIndexer.exe", "SearchProtocolHost.exe",
        "ApplicationFrameHost.exe", "Widgets.exe", "WidgetService.exe", "LockApp.exe",
        "Taskmgr.exe", "procexp.exe", "procexp64.exe", "perfmon.exe", "resmon.exe",

        // Input, Console & Accessibility
        "ctfmon.exe", "TextInputHost.exe", "TabTip.exe", "conhost.exe", "OpenConsole.exe",
        "Magnify.exe", "Narrator.exe", "osk.exe",

        // Audio drivers / mixers (never cause audio glitches)
        "RtkAudUService64.exe", "RtkNGUI64.exe", "NahimicService.exe", "Nahimic3.exe",
        "DolbyDAX2API.exe", "voicemeeter.exe", "voicemeeterpro.exe", "voicemeeter8x64.exe",

        // Security, Defender & Antivirus
        "MsMpEng.exe", "MpDefenderCoreService.exe", "MpCmdRun.exe", "NisSrv.exe",
        "SecurityHealthService.exe", "SecurityHealthSystray.exe", "smartscreen.exe",
        "avp.exe", "bdagent.exe", "MBAMService.exe", "CrowdStrike.exe", "CSFalconService.exe"
    };

    private static readonly string WindowsDirPrefix =
        Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";

    private readonly HashSet<int> _protectedGuardianPids = [];
    private readonly object _sync = new();

    public ProcessSafetyPolicy(int enginePid, int? watchdogPid = null)
    {
        RegisterGuardianPid(enginePid);
        if (watchdogPid.HasValue && watchdogPid.Value > 0)
            RegisterGuardianPid(watchdogPid.Value);
    }

    public void RegisterGuardianPid(int pid)
    {
        if (pid <= 0) return;
        lock (_sync)
        {
            _protectedGuardianPids.Add(pid);
        }
    }

    public bool IsGuardianPid(int pid)
    {
        lock (_sync)
        {
            return _protectedGuardianPids.Contains(pid);
        }
    }

    /// <summary>
    /// Evaluates whether a process is permanently protected from throttling or suspension.
    /// Note: Foreground exemption is tracked dynamically via <paramref name="isForeground"/>.
    /// </summary>
    public (bool IsProtected, string? Reason) EvaluateProtection(
        int pid,
        string processName,
        string executablePath,
        uint sessionId,
        AppProfileMode profile,
        bool isRegisteredChildSimulator = false)
    {
        if (pid <= 4)
            return (true, "Kernel/System PID");

        if (IsGuardianPid(pid))
            return (true, "FreezeGuard Guardian/Watchdog");

        // Registered built-in test simulators (--tool cpubomb/membomb/hangsim/deadlocksim) are explicitly testable!
        if (!isRegisteredChildSimulator &&
            string.Equals(processName, "FreezeGuard.exe", StringComparison.OrdinalIgnoreCase))
        {
            return (true, "FreezeGuard Executable");
        }

        if (sessionId == 0)
            return (true, "Session 0 System Service");

        if (profile == AppProfileMode.Ignore)
            return (true, "User Profile: Ignore");

        var baseName = string.IsNullOrWhiteSpace(processName)
            ? Path.GetFileName(executablePath)
            : processName.Trim();

        if (CriticalProcessNames.Contains(baseName) ||
            CriticalProcessNames.Contains(baseName + ".exe"))
        {
            return (true, $"Protected System/Shell/Audio/Security ({baseName})");
        }

        if (!string.IsNullOrWhiteSpace(executablePath) &&
            executablePath.StartsWith(WindowsDirPrefix, StringComparison.OrdinalIgnoreCase))
        {
            // Exclude binaries inside C:\Windows\ (OS components, drivers, system hosts)
            return (true, "Windows OS Directory Binary");
        }

        return (false, null);
    }

    public bool CanThrottle(ProcessSample sample)
    {
        if (sample.IsProtected)
            return false;
        if (sample.IsForeground)
            return false;
        if (sample.Profile == AppProfileMode.Ignore)
            return false;
        return true;
    }

    public bool CanForegroundBoost(ProcessSample sample)
    {
        if (!sample.IsForeground)
            return false;
        if (sample.IsProtected)
            return false;
        if (sample.Profile == AppProfileMode.Ignore)
            return false;
        return true;
    }

    public static IReadOnlyList<string> GetCriticalProcessCatalog()
        => CriticalProcessNames.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
}
