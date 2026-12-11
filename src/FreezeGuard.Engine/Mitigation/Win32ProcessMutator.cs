using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Engine.Native;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Memory;
using Windows.Win32.System.Threading;

[assembly: SupportedOSPlatform("windows10.0")]

namespace FreezeGuard.Engine.Mitigation;

public interface IProcessMutator
{
    bool TryCaptureBaseline(int pid, long expectedStartTicks, out JournalBaseline baseline, out string? error);
    bool TryApplyStage1(int pid, long expectedStartTicks, out string beforeState, out string afterState, out string? error);
    bool TryApplyStage2(int pid, long expectedStartTicks, out string beforeState, out string afterState, out string? error);
    bool TryApplyStage3LeaveOneCoreFree(int pid, long expectedStartTicks, out string beforeState, out string afterState, out string? error);
    bool TryApplyForegroundBoost(int pid, long expectedStartTicks, long currentWorkingSetBytes, out string beforeState, out string afterState, out string? error);
    bool TrySuspendProcess(int pid, long expectedStartTicks, out string? error);
    bool TryResumeProcess(int pid, long expectedStartTicks, out string? error);
    RestoreOutcome RestoreProcess(JournalEntry entry);
}

public enum RestoreDisposition
{
    Restored = 0,
    SkippedExitedOrReused = 1,
    Failed = 2
}

public sealed record RestoreOutcome(
    RestoreDisposition Disposition,
    string Summary,
    string? ErrorMessage = null);

/// <summary>
/// Member 2: User-mode Win32 process mutator using CsWin32.
/// Every single handle opened verifies (PID, StartTimeUtcTicks) on that open kernel handle before acting.
/// </summary>
public sealed unsafe class Win32ProcessMutator : IProcessMutator
{
    public const uint IDLE_PRIORITY = 0x00000040;
    public const uint BELOW_NORMAL_PRIORITY = 0x00004000;
    public const uint NORMAL_PRIORITY = 0x00000020;
    public const uint ABOVE_NORMAL_PRIORITY = 0x00008000;
    public const uint HIGH_PRIORITY = 0x00000080;
    public const uint REALTIME_PRIORITY = 0x00000100;

    public const uint MEMORY_PRIORITY_VERY_LOW = 1;
    public const uint MEMORY_PRIORITY_LOW = 2;
    public const uint MEMORY_PRIORITY_MEDIUM = 3;
    public const uint MEMORY_PRIORITY_BELOW_NORMAL = 4;
    public const uint MEMORY_PRIORITY_NORMAL = 5;

    public const uint POWER_THROTTLING_VERSION = 1;
    public const uint POWER_THROTTLING_EXECUTION_SPEED = 0x1;

    public bool TryCaptureBaseline(int pid, long expectedStartTicks, out JournalBaseline baseline, out string? error)
    {
        baseline = new JournalBaseline(NORMAL_PRIORITY, false, MEMORY_PRIORITY_NORMAL, 0, 0, 0, 0);

        if (!Win32Helpers.TryOpenVerifiedProcess(
                pid,
                expectedStartTicks,
                PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION,
                out var hProc,
                out error))
        {
            return false;
        }

        try
        {
            uint prio = PInvoke.GetPriorityClass(hProc);
            if (prio == 0) prio = NORMAL_PRIORITY;

            // Query EcoQoS (supported on Win11+; gracefully defaults to false on Win10 19045 where query returns 87)
            bool ecoEnabled = false;
            var powerState = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = POWER_THROTTLING_VERSION
            };
            if (PInvoke.GetProcessInformation(
                    hProc,
                    PROCESS_INFORMATION_CLASS.ProcessPowerThrottling,
                    &powerState,
                    (uint)sizeof(PROCESS_POWER_THROTTLING_STATE)))
            {
                ecoEnabled = (powerState.ControlMask & POWER_THROTTLING_EXECUTION_SPEED) != 0 &&
                             (powerState.StateMask & POWER_THROTTLING_EXECUTION_SPEED) != 0;
            }

            // Query Memory Priority (Win8+)
            uint memPrio = MEMORY_PRIORITY_NORMAL;
            var memInfo = new MEMORY_PRIORITY_INFORMATION();
            if (PInvoke.GetProcessInformation(
                    hProc,
                    PROCESS_INFORMATION_CLASS.ProcessMemoryPriority,
                    &memInfo,
                    (uint)sizeof(MEMORY_PRIORITY_INFORMATION)))
            {
                if ((uint)memInfo.MemoryPriority is >= 1 and <= 5)
                    memPrio = (uint)memInfo.MemoryPriority;
            }

            // Query Affinity Mask
            nuint procMask = 0;
            nuint sysMask = 0;
            PInvoke.GetProcessAffinityMask(hProc, &procMask, &sysMask);

            // Query Working Set bounds
            PInvoke.GetProcessWorkingSetSizeEx(hProc, out nuint minWs, out nuint maxWs, out var wsFlagsTyped);
            uint wsFlags = (uint)wsFlagsTyped;

            baseline = new JournalBaseline(
                OriginalPriorityClass: prio,
                OriginalEcoQosEnabled: ecoEnabled,
                OriginalMemoryPriority: memPrio,
                OriginalAffinityMask: procMask,
                OriginalMinWorkingSetBytes: minWs,
                OriginalMaxWorkingSetBytes: maxWs,
                OriginalWorkingSetFlags: wsFlags);
            return true;
        }
        finally
        {
            PInvoke.CloseHandle(hProc);
        }
    }

    public bool TryApplyStage1(
        int pid,
        long expectedStartTicks,
        out string beforeState,
        out string afterState,
        out string? error)
    {
        beforeState = string.Empty;
        afterState = string.Empty;

        if (!Win32Helpers.TryOpenVerifiedProcess(
                pid,
                expectedStartTicks,
                PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION,
                out var hProc,
                out error))
        {
            return false;
        }

        try
        {
            uint currentPrio = PInvoke.GetPriorityClass(hProc);
            if (currentPrio == 0) currentPrio = NORMAL_PRIORITY;
            beforeState = $"Priority={FormatPriority(currentPrio)}";

            // Never raise an IDLE process; lower anything above BelowNormal to BelowNormal
            if (currentPrio != IDLE_PRIORITY && currentPrio != BELOW_NORMAL_PRIORITY)
            {
                if (!PInvoke.SetPriorityClass(hProc, PROCESS_CREATION_FLAGS.BELOW_NORMAL_PRIORITY_CLASS))
                {
                    int err = Marshal.GetLastWin32Error();
                    error = $"SetPriorityClass(BelowNormal) failed (Win32 error {err}).";
                    return false;
                }
            }

            // Enable EcoQoS execution speed throttling
            var eco = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = POWER_THROTTLING_VERSION,
                ControlMask = POWER_THROTTLING_EXECUTION_SPEED,
                StateMask = POWER_THROTTLING_EXECUTION_SPEED
            };
            bool ecoOk = PInvoke.SetProcessInformation(
                hProc,
                PROCESS_INFORMATION_CLASS.ProcessPowerThrottling,
                &eco,
                (uint)sizeof(PROCESS_POWER_THROTTLING_STATE));

            uint newPrio = PInvoke.GetPriorityClass(hProc);
            afterState = $"Priority={FormatPriority(newPrio)}, EcoQoS={(ecoOk ? "On" : "Unsupported")}";
            return true;
        }
        finally
        {
            PInvoke.CloseHandle(hProc);
        }
    }

    public bool TryApplyStage2(
        int pid,
        long expectedStartTicks,
        out string beforeState,
        out string afterState,
        out string? error)
    {
        beforeState = string.Empty;
        afterState = string.Empty;

        if (!Win32Helpers.TryOpenVerifiedProcess(
                pid,
                expectedStartTicks,
                PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION,
                out var hProc,
                out error))
        {
            return false;
        }

        try
        {
            uint curMemPrio = MEMORY_PRIORITY_NORMAL;
            var curInfo = new MEMORY_PRIORITY_INFORMATION();
            if (PInvoke.GetProcessInformation(
                    hProc,
                    PROCESS_INFORMATION_CLASS.ProcessMemoryPriority,
                    &curInfo,
                    (uint)sizeof(MEMORY_PRIORITY_INFORMATION)))
            {
                curMemPrio = (uint)curInfo.MemoryPriority;
            }
            beforeState = $"MemoryPriority={curMemPrio}";

            if (curMemPrio > MEMORY_PRIORITY_LOW)
            {
                var lowInfo = new MEMORY_PRIORITY_INFORMATION
                {
                    MemoryPriority = (MEMORY_PRIORITY)MEMORY_PRIORITY_LOW
                };
                if (!PInvoke.SetProcessInformation(
                        hProc,
                        PROCESS_INFORMATION_CLASS.ProcessMemoryPriority,
                        &lowInfo,
                        (uint)sizeof(MEMORY_PRIORITY_INFORMATION)))
                {
                    int err = Marshal.GetLastWin32Error();
                    error = $"SetProcessInformation(MemoryPriority=Low) failed (Win32 error {err}).";
                    return false;
                }
            }

            afterState = $"MemoryPriority={MEMORY_PRIORITY_LOW} (Low)";
            return true;
        }
        finally
        {
            PInvoke.CloseHandle(hProc);
        }
    }

    public bool TryApplyStage3LeaveOneCoreFree(
        int pid,
        long expectedStartTicks,
        out string beforeState,
        out string afterState,
        out string? error)
    {
        beforeState = string.Empty;
        afterState = string.Empty;

        if (!Win32Helpers.TryOpenVerifiedProcess(
                pid,
                expectedStartTicks,
                PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION,
                out var hProc,
                out error))
        {
            return false;
        }

        try
        {
            nuint procMaskN = 0;
            nuint sysMaskN = 0;
            if (!PInvoke.GetProcessAffinityMask(hProc, &procMaskN, &sysMaskN))
            {
                int err = Marshal.GetLastWin32Error();
                error = $"GetProcessAffinityMask failed (Win32 error {err}).";
                return false;
            }

            ulong procMask = procMaskN;
            ulong sysMask = sysMaskN;
            beforeState = $"Affinity=0x{procMask:X}";

            if (BitOperations.PopCount(sysMask) < 2)
            {
                afterState = $"Affinity=0x{procMask:X} (Single-core system, unchanged)";
                return true;
            }

            // Reserve the highest logical core bit in sysMask so all throttled hogs leave the SAME core completely free
            int highestCoreBitIndex = 63 - BitOperations.LeadingZeroCount(sysMask);
            ulong reservedBit = 1UL << highestCoreBitIndex;
            ulong newMask = (procMask & sysMask) & ~reservedBit;

            if (newMask == 0)
            {
                // Process was previously pinned solely to the reserved core; move it to remaining system cores
                newMask = sysMask & ~reservedBit;
            }

            if (newMask != 0 && newMask != procMask)
            {
                if (!PInvoke.SetProcessAffinityMask(hProc, (nuint)newMask))
                {
                    int err = Marshal.GetLastWin32Error();
                    error = $"SetProcessAffinityMask(0x{newMask:X}) failed (Win32 error {err}).";
                    return false;
                }
            }

            afterState = $"Affinity=0x{newMask:X} (Core #{highestCoreBitIndex} reserved)";
            return true;
        }
        finally
        {
            PInvoke.CloseHandle(hProc);
        }
    }

    public bool TryApplyForegroundBoost(
        int pid,
        long expectedStartTicks,
        long currentWorkingSetBytes,
        out string beforeState,
        out string afterState,
        out string? error)
    {
        beforeState = string.Empty;
        afterState = string.Empty;

        // Try opening with SET_INFORMATION | SET_QUOTA first; fall back to SET_INFORMATION if SET_QUOTA is denied
        if (!Win32Helpers.TryOpenVerifiedProcess(
                pid,
                expectedStartTicks,
                PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA,
                out var hProc,
                out error))
        {
            if (!Win32Helpers.TryOpenVerifiedProcess(
                    pid,
                    expectedStartTicks,
                    PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION,
                    out hProc,
                    out error))
            {
                return false;
            }
        }

        try
        {
            uint curPrio = PInvoke.GetPriorityClass(hProc);
            if (curPrio == 0) curPrio = NORMAL_PRIORITY;

            PInvoke.GetProcessWorkingSetSizeEx(hProc, out nuint minWs, out nuint maxWs, out _);
            beforeState = $"Priority={FormatPriority(curPrio)}, MinWS={minWs / (1024 * 1024)}MB";

            // Spec rule: "AboveNormal priority and a minimum working set for the active app. Never High or Realtime."
            if (curPrio is NORMAL_PRIORITY or BELOW_NORMAL_PRIORITY or IDLE_PRIORITY)
            {
                if (!PInvoke.SetPriorityClass(hProc, PROCESS_CREATION_FLAGS.ABOVE_NORMAL_PRIORITY_CLASS))
                {
                    int err = Marshal.GetLastWin32Error();
                    error = $"SetPriorityClass(AboveNormal) failed (Win32 error {err}).";
                    return false;
                }
            }

            // Soft minimum working set floor (no hard limit flags so user-mode succeeds without admin quota privilege)
            ulong targetMinWs = (ulong)Math.Clamp(currentWorkingSetBytes, 16L * 1024 * 1024, 128L * 1024 * 1024);
            ulong effMaxWs = maxWs > targetMinWs ? maxWs : targetMinWs * 2;
            bool wsApplied = false;
            if (targetMinWs > minWs)
            {
                wsApplied = PInvoke.SetProcessWorkingSetSizeEx(
                    hProc,
                    (nuint)targetMinWs,
                    (nuint)effMaxWs,
                    0);
            }

            uint afterPrio = PInvoke.GetPriorityClass(hProc);
            afterState = wsApplied
                ? $"Priority={FormatPriority(afterPrio)}, MinWS={targetMinWs / (1024 * 1024)}MB"
                : $"Priority={FormatPriority(afterPrio)}, MinWS=SoftDefault";
            return true;
        }
        finally
        {
            PInvoke.CloseHandle(hProc);
        }
    }

    public bool TrySuspendProcess(int pid, long expectedStartTicks, out string? error)
    {
        if (!Win32Helpers.TryOpenVerifiedProcess(
                pid,
                expectedStartTicks,
                PROCESS_ACCESS_RIGHTS.PROCESS_SUSPEND_RESUME,
                out var hProc,
                out error))
        {
            return false;
        }

        try
        {
            int status = NtdllNative.NtSuspendProcess((nint)hProc.Value);
            if (status < 0)
            {
                error = $"NtSuspendProcess returned NTSTATUS 0x{status:X8}.";
                return false;
            }
            return true;
        }
        finally
        {
            PInvoke.CloseHandle(hProc);
        }
    }

    public bool TryResumeProcess(int pid, long expectedStartTicks, out string? error)
    {
        if (!Win32Helpers.TryOpenVerifiedProcess(
                pid,
                expectedStartTicks,
                PROCESS_ACCESS_RIGHTS.PROCESS_SUSPEND_RESUME,
                out var hProc,
                out error))
        {
            return false;
        }

        try
        {
            int status = NtdllNative.NtResumeProcess((nint)hProc.Value);
            if (status < 0)
            {
                error = $"NtResumeProcess returned NTSTATUS 0x{status:X8}.";
                return false;
            }
            return true;
        }
        finally
        {
            PInvoke.CloseHandle(hProc);
        }
    }

    public RestoreOutcome RestoreProcess(JournalEntry entry)
    {
        var rights = PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION;
        if (entry.IsSuspended)
            rights |= PROCESS_ACCESS_RIGHTS.PROCESS_SUSPEND_RESUME;
        if (entry.IsForegroundBoosted)
            rights |= PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA;

        if (!Win32Helpers.TryOpenVerifiedProcess(
                entry.Pid,
                entry.StartTimeUtcTicks,
                rights,
                out var hProc,
                out var openErr))
        {
            // Fallback without SET_QUOTA if foreground boosted process denied SET_QUOTA
            if (entry.IsForegroundBoosted &&
                Win32Helpers.TryOpenVerifiedProcess(
                    entry.Pid,
                    entry.StartTimeUtcTicks,
                    PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION |
                    (entry.IsSuspended ? PROCESS_ACCESS_RIGHTS.PROCESS_SUSPEND_RESUME : 0),
                    out hProc,
                    out openErr))
            {
                // Opened successfully without SET_QUOTA
            }
            else
            {
                // Process exited or PID was reused -> safe no-op!
                if (openErr is not null &&
                    (openErr.Contains("reused", StringComparison.OrdinalIgnoreCase) ||
                     openErr.Contains("exited", StringComparison.OrdinalIgnoreCase) ||
                     openErr.Contains("error 87", StringComparison.OrdinalIgnoreCase) || // ERROR_INVALID_PARAMETER (dead PID)
                     openErr.Contains("error 5", StringComparison.OrdinalIgnoreCase)))
                {
                    return new RestoreOutcome(
                        RestoreDisposition.SkippedExitedOrReused,
                        $"Skipped PID {entry.Pid} ({entry.ProcessName}): {openErr}");
                }

                return new RestoreOutcome(
                    RestoreDisposition.SkippedExitedOrReused,
                    $"Skipped PID {entry.Pid} ({entry.ProcessName}): {openErr}");
            }
        }

        try
        {
            var actionsRestored = new List<string>(5);

            // 1. Always resume first if suspended
            if (entry.IsSuspended)
            {
                int nt = NtdllNative.NtResumeProcess((nint)hProc.Value);
                if (nt >= 0)
                    actionsRestored.Add("Resumed");
            }

            // 2. Restore original Priority Class
            uint origPrio = entry.Baseline.OriginalPriorityClass != 0
                ? entry.Baseline.OriginalPriorityClass
                : NORMAL_PRIORITY;
            if (PInvoke.SetPriorityClass(hProc, (PROCESS_CREATION_FLAGS)origPrio))
                actionsRestored.Add($"Priority={FormatPriority(origPrio)}");

            // 3. Restore original EcoQoS state
            var eco = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = POWER_THROTTLING_VERSION,
                ControlMask = entry.Baseline.OriginalEcoQosEnabled ? POWER_THROTTLING_EXECUTION_SPEED : POWER_THROTTLING_EXECUTION_SPEED,
                StateMask = entry.Baseline.OriginalEcoQosEnabled ? POWER_THROTTLING_EXECUTION_SPEED : 0
            };
            if (PInvoke.SetProcessInformation(
                    hProc,
                    PROCESS_INFORMATION_CLASS.ProcessPowerThrottling,
                    &eco,
                    (uint)sizeof(PROCESS_POWER_THROTTLING_STATE)))
            {
                // Release explicit control back to Windows default if originally off
                if (!entry.Baseline.OriginalEcoQosEnabled)
                {
                    var ecoDefault = new PROCESS_POWER_THROTTLING_STATE
                    {
                        Version = POWER_THROTTLING_VERSION,
                        ControlMask = 0,
                        StateMask = 0
                    };
                    PInvoke.SetProcessInformation(
                        hProc,
                        PROCESS_INFORMATION_CLASS.ProcessPowerThrottling,
                        &ecoDefault,
                        (uint)sizeof(PROCESS_POWER_THROTTLING_STATE));
                }
                actionsRestored.Add($"EcoQoS={(entry.Baseline.OriginalEcoQosEnabled ? "On" : "Off")}");
            }

            // 4. Restore original Memory Priority
            uint origMem = entry.Baseline.OriginalMemoryPriority is >= 1 and <= 5
                ? entry.Baseline.OriginalMemoryPriority
                : MEMORY_PRIORITY_NORMAL;
            var memInfo = new MEMORY_PRIORITY_INFORMATION { MemoryPriority = (MEMORY_PRIORITY)origMem };
            if (PInvoke.SetProcessInformation(
                    hProc,
                    PROCESS_INFORMATION_CLASS.ProcessMemoryPriority,
                    &memInfo,
                    (uint)sizeof(MEMORY_PRIORITY_INFORMATION)))
            {
                actionsRestored.Add($"MemPrio={origMem}");
            }

            // 5. Restore original CPU Affinity Mask
            if (entry.Baseline.OriginalAffinityMask != 0)
            {
                if (PInvoke.SetProcessAffinityMask(hProc, (nuint)entry.Baseline.OriginalAffinityMask))
                    actionsRestored.Add($"Affinity=0x{entry.Baseline.OriginalAffinityMask:X}");
            }

            // 6. Restore original Working Set bounds if Foreground Boost touched them
            if (entry.IsForegroundBoosted &&
                entry.Baseline.OriginalMinWorkingSetBytes > 0 &&
                entry.Baseline.OriginalMaxWorkingSetBytes > 0)
            {
                PInvoke.SetProcessWorkingSetSizeEx(
                    hProc,
                    (nuint)entry.Baseline.OriginalMinWorkingSetBytes,
                    (nuint)entry.Baseline.OriginalMaxWorkingSetBytes,
                    (SETPROCESSWORKINGSETSIZEEX_FLAGS)entry.Baseline.OriginalWorkingSetFlags);
            }

            return new RestoreOutcome(
                RestoreDisposition.Restored,
                $"Restored {entry.ProcessName} (PID {entry.Pid}): {string.Join(", ", actionsRestored)}");
        }
        finally
        {
            PInvoke.CloseHandle(hProc);
        }
    }

    public static string FormatPriority(uint prio) => prio switch
    {
        IDLE_PRIORITY => "Idle",
        BELOW_NORMAL_PRIORITY => "BelowNormal",
        NORMAL_PRIORITY => "Normal",
        ABOVE_NORMAL_PRIORITY => "AboveNormal",
        HIGH_PRIORITY => "High",
        REALTIME_PRIORITY => "Realtime",
        _ => $"0x{prio:X}"
    };
}
