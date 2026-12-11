using System.Runtime.InteropServices;
using FreezeGuard.Core.Configuration;
using FreezeGuard.Core.Contracts;
using FreezeGuard.Core.Storage;
using FreezeGuard.Engine.Mitigation;
using FreezeGuard.Engine.Native;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Diagnostics.ToolHelp;
using Windows.Win32.System.ProcessStatus;
using Windows.Win32.System.SystemInformation;
using Windows.Win32.System.Threading;

namespace FreezeGuard.Engine.Monitoring;

/// <summary>
/// Member 1: Low-overhead user-mode Win32 system & per-process sampler via CsWin32.
/// Tracks CPU% (0-100% total system scale matching Task Manager), Working Set, Private Bytes,
/// Page Fault deltas, and I/O deltas keyed by (PID, CreationTimeTicks).
/// </summary>
public sealed unsafe class Win32SystemSampler
{
    private sealed class ProcessCounterCache
    {
        public long StartTimeTicks;
        public string ExecutablePath = string.Empty;
        public uint SessionId;
        public ulong LastCpuTicks;
        public uint LastPageFaultCount;
        public ulong LastIoBytes;
        public ulong LastIoOps;
    }

    private readonly ProcessSafetyPolicy _safetyPolicy;
    private readonly ChildToolRegistry? _toolRegistry;
    private readonly Dictionary<int, ProcessCounterCache> _cache = [];

    private ulong _prevSysIdle;
    private ulong _prevSysKernel;
    private ulong _prevSysUser;
    private bool _hasBaseline;

    public Win32SystemSampler(ProcessSafetyPolicy safetyPolicy, ChildToolRegistry? toolRegistry = null)
    {
        _safetyPolicy = safetyPolicy;
        _toolRegistry = toolRegistry;
        CaptureInitialSystemTimes();
    }

    private void CaptureInitialSystemTimes()
    {
        if (PInvoke.GetSystemTimes(out var idle, out var kernel, out var user))
        {
            _prevSysIdle = Win32Helpers.FileTimeToUInt64(idle);
            _prevSysKernel = Win32Helpers.FileTimeToUInt64(kernel);
            _prevSysUser = Win32Helpers.FileTimeToUInt64(user);
            _hasBaseline = true;
        }
    }

    public SystemSnapshot Sample(
        GuardConfig config,
        double latestOvershootMs,
        GuardEngineState engineState,
        int currentPollIntervalMs,
        IReadOnlyDictionary<string, JournalEntry>? activeJournalByUniqueKey = null)
    {
        var now = DateTimeOffset.UtcNow;

        // 1. System-wide CPU%
        double totalCpuPercent = 0.0;
        ulong deltaSystemTotal = 0;
        if (PInvoke.GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
        {
            ulong idle = Win32Helpers.FileTimeToUInt64(idleFt);
            ulong kernel = Win32Helpers.FileTimeToUInt64(kernelFt);
            ulong user = Win32Helpers.FileTimeToUInt64(userFt);

            if (_hasBaseline)
            {
                ulong dIdle = idle >= _prevSysIdle ? idle - _prevSysIdle : 0;
                ulong dKernel = kernel >= _prevSysKernel ? kernel - _prevSysKernel : 0;
                ulong dUser = user >= _prevSysUser ? user - _prevSysUser : 0;
                deltaSystemTotal = dKernel + dUser;

                if (deltaSystemTotal > 0)
                {
                    ulong busy = deltaSystemTotal > dIdle ? deltaSystemTotal - dIdle : 0;
                    totalCpuPercent = Math.Clamp(100.0 * busy / deltaSystemTotal, 0.0, 100.0);
                }
            }

            _prevSysIdle = idle;
            _prevSysKernel = kernel;
            _prevSysUser = user;
            _hasBaseline = true;
        }

        // 2. System-wide Physical RAM
        var memStatus = new MEMORYSTATUSEX { dwLength = (uint)sizeof(MEMORYSTATUSEX) };
        ulong totalRam = 0;
        ulong availRam = 0;
        double availRamPct = 100.0;
        if (PInvoke.GlobalMemoryStatusEx(ref memStatus))
        {
            totalRam = memStatus.ullTotalPhys;
            availRam = memStatus.ullAvailPhys;
            if (totalRam > 0)
                availRamPct = Math.Clamp(100.0 * availRam / totalRam, 0.0, 100.0);
        }

        // 3. Foreground window PIDs & registered test tools
        var (primaryFgPid, foregroundPids) = Win32Helpers.GetForegroundProcessIds();
        var registeredTools = _toolRegistry?.GetSnapshot() ?? [];

        // 4. Enumerate processes via Toolhelp32 snapshot
        var samples = new List<ProcessSample>(256);
        var seenPids = new HashSet<int>();
        string foregroundAppName = "Desktop";
        double foregroundCpuPct = 0.0;

        var hSnap = PInvoke.CreateToolhelp32Snapshot(CREATE_TOOLHELP_SNAPSHOT_FLAGS.TH32CS_SNAPPROCESS, 0);
        if (!hSnap.IsNull && hSnap != new HANDLE(new IntPtr(-1)))
        {
            try
            {
                var entry = new PROCESSENTRY32W { dwSize = (uint)sizeof(PROCESSENTRY32W) };
                if (PInvoke.Process32FirstW(hSnap, ref entry))
                {
                    do
                    {
                        int pid = (int)entry.th32ProcessID;
                        if (pid <= 4)
                            continue;

                        seenPids.Add(pid);
                        string exeName = entry.szExeFile.ToString();

                        var sample = SampleSingleProcess(
                            pid,
                            exeName,
                            deltaSystemTotal,
                            foregroundPids.Contains(pid),
                            config,
                            registeredTools,
                            activeJournalByUniqueKey);

                        if (sample is not null)
                        {
                            samples.Add(sample);
                            if (pid == primaryFgPid || (sample.IsForeground && foregroundAppName == "Desktop"))
                            {
                                foregroundAppName = sample.DisplayName;
                            }
                            if (sample.IsForeground)
                            {
                                foregroundCpuPct += sample.CpuPercent;
                            }
                        }
                    }
                    while (PInvoke.Process32NextW(hSnap, ref entry));
                }
            }
            finally
            {
                PInvoke.CloseHandle(hSnap);
            }
        }

        // Evict exited PIDs from delta cache
        if (_cache.Count > seenPids.Count + 16)
        {
            var dead = _cache.Keys.Where(k => !seenPids.Contains(k)).ToList();
            foreach (var k in dead)
                _cache.Remove(k);
        }

        // Sort descending by CPU%, then Working Set
        samples.Sort(static (a, b) =>
        {
            int cmp = b.CpuPercent.CompareTo(a.CpuPercent);
            return cmp != 0 ? cmp : b.WorkingSetBytes.CompareTo(a.WorkingSetBytes);
        });

        return new SystemSnapshot(
            TimestampUtc: now,
            TotalCpuPercent: Math.Round(totalCpuPercent, 1),
            TotalPhysicalRamBytes: totalRam,
            AvailablePhysicalRamBytes: availRam,
            AvailableRamPercent: Math.Round(availRamPct, 1),
            SchedulerOvershootMs: Math.Round(latestOvershootMs, 1),
            ForegroundPid: primaryFgPid,
            ForegroundAppName: foregroundAppName,
            ForegroundCpuPercent: Math.Round(Math.Min(100.0, foregroundCpuPct), 1),
            EngineState: engineState,
            CurrentPollIntervalMs: currentPollIntervalMs,
            Processes: samples);
    }

    private ProcessSample? SampleSingleProcess(
        int pid,
        string exeName,
        ulong deltaSystemTotal,
        bool isForeground,
        GuardConfig config,
        Dictionary<int, RegisteredToolEntry> registeredTools,
        IReadOnlyDictionary<string, JournalEntry>? activeJournal)
    {
        var hProc = PInvoke.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (hProc.IsNull)
        {
            // System/PPL protected process we cannot open in user mode; optionally expose lightweight protected stub
            uint sess = 0;
            PInvoke.ProcessIdToSessionId((uint)pid, out sess);
            var idStub = new ProcessIdentity(pid, 0, exeName, string.Empty);
            return new ProcessSample(
                Identity: idStub,
                CpuPercent: 0,
                WorkingSetBytes: 0,
                PrivateBytes: 0,
                PageFaultDelta: 0,
                IoBytesDelta: 0,
                IoOpsDelta: 0,
                SessionId: sess,
                IsForeground: isForeground,
                IsProtected: true,
                ProtectionReason: "Protected OS Process (Access Restricted)",
                Profile: AppProfileMode.Ignore,
                RoleState: ProcessRoleState.Protected);
        }

        try
        {
            if (!PInvoke.GetProcessTimes(hProc, out var creationFt, out _, out var kernelFt, out var userFt))
                return null;

            long startTicks = Win32Helpers.FileTimeToSignedTicks(creationFt);
            ulong procCpuTicks = Win32Helpers.FileTimeToUInt64(kernelFt) + Win32Helpers.FileTimeToUInt64(userFt);

            var memCounters = new PROCESS_MEMORY_COUNTERS_EX { cb = (uint)sizeof(PROCESS_MEMORY_COUNTERS_EX) };
            long workingSet = 0;
            long privateBytes = 0;
            uint pageFaults = 0;
            if (PInvoke.K32GetProcessMemoryInfo(hProc, (PROCESS_MEMORY_COUNTERS*)&memCounters, memCounters.cb))
            {
                workingSet = (long)memCounters.WorkingSetSize;
                privateBytes = (long)memCounters.PrivateUsage;
                pageFaults = memCounters.PageFaultCount;
            }

            ulong ioBytes = 0;
            ulong ioOps = 0;
            if (PInvoke.GetProcessIoCounters(hProc, out var io))
            {
                ioBytes = io.ReadTransferCount + io.WriteTransferCount;
                ioOps = io.ReadOperationCount + io.WriteOperationCount;
            }

            double cpuPct = 0.0;
            uint pageFaultDelta = 0;
            ulong ioBytesDelta = 0;
            ulong ioOpsDelta = 0;

            if (!_cache.TryGetValue(pid, out var cached) || cached.StartTimeTicks != startTicks)
            {
                uint sessId = 0;
                PInvoke.ProcessIdToSessionId((uint)pid, out sessId);
                cached = new ProcessCounterCache
                {
                    StartTimeTicks = startTicks,
                    ExecutablePath = Win32Helpers.QueryExecutablePath(hProc),
                    SessionId = sessId,
                    LastCpuTicks = procCpuTicks,
                    LastPageFaultCount = pageFaults,
                    LastIoBytes = ioBytes,
                    LastIoOps = ioOps
                };
                _cache[pid] = cached;
            }
            else
            {
                if (deltaSystemTotal > 0 && procCpuTicks >= cached.LastCpuTicks)
                {
                    ulong dProc = procCpuTicks - cached.LastCpuTicks;
                    cpuPct = Math.Clamp(100.0 * dProc / deltaSystemTotal, 0.0, 100.0);
                }
                if (pageFaults >= cached.LastPageFaultCount)
                    pageFaultDelta = pageFaults - cached.LastPageFaultCount;
                if (ioBytes >= cached.LastIoBytes)
                    ioBytesDelta = ioBytes - cached.LastIoBytes;
                if (ioOps >= cached.LastIoOps)
                    ioOpsDelta = ioOps - cached.LastIoOps;

                cached.LastCpuTicks = procCpuTicks;
                cached.LastPageFaultCount = pageFaults;
                cached.LastIoBytes = ioBytes;
                cached.LastIoOps = ioOps;
            }

            string? toolTag = null;
            bool isRegisteredTool = false;
            if (registeredTools.TryGetValue(pid, out var toolEntry) &&
                (toolEntry.StartTimeUtcTicks == 0 || toolEntry.StartTimeUtcTicks == startTicks))
            {
                toolTag = toolEntry.ToolName;
                isRegisteredTool = true;
            }

            string profileKey = isRegisteredTool && !string.IsNullOrEmpty(toolTag) ? toolTag : exeName;
            var profile = config.GetProfileForProcess(profileKey);
            var (isProtected, protReason) = _safetyPolicy.EvaluateProtection(
                pid, exeName, cached.ExecutablePath, cached.SessionId, profile, isRegisteredTool);

            var identity = new ProcessIdentity(pid, startTicks, exeName, cached.ExecutablePath);
            var roleState = ResolveRoleState(identity.UniqueKey, isForeground, isProtected, profile, activeJournal);

            return new ProcessSample(
                Identity: identity,
                CpuPercent: Math.Round(cpuPct, 1),
                WorkingSetBytes: workingSet,
                PrivateBytes: privateBytes,
                PageFaultDelta: pageFaultDelta,
                IoBytesDelta: ioBytesDelta,
                IoOpsDelta: ioOpsDelta,
                SessionId: cached.SessionId,
                IsForeground: isForeground,
                IsProtected: isProtected,
                ProtectionReason: protReason,
                Profile: profile,
                RoleState: roleState,
                ToolTag: toolTag);
        }
        finally
        {
            PInvoke.CloseHandle(hProc);
        }
    }

    private static ProcessRoleState ResolveRoleState(
        string uniqueKey,
        bool isForeground,
        bool isProtected,
        AppProfileMode profile,
        IReadOnlyDictionary<string, JournalEntry>? activeJournal)
    {
        if (activeJournal is not null && activeJournal.TryGetValue(uniqueKey, out var j))
        {
            if (j.IsSuspended)
                return ProcessRoleState.SuspendedRescue;
            if (j.IsHeadroomLimited)
                return ProcessRoleState.HeadroomLimited;
            if (j.IsForegroundBoosted)
                return ProcessRoleState.ForegroundBoosted;
            if (j.CurrentThrottleStage == MitigationStage.Stage3_LeaveOneCoreFree)
                return ProcessRoleState.ThrottledStage3;
            if (j.CurrentThrottleStage == MitigationStage.Stage2_LowMemoryPriority)
                return ProcessRoleState.ThrottledStage2;
            if (j.CurrentThrottleStage == MitigationStage.Stage1_BelowNormalAndEcoQoS)
                return ProcessRoleState.ThrottledStage1;
        }

        if (isForeground)
            return ProcessRoleState.Foreground;
        if (profile == AppProfileMode.Ignore)
            return ProcessRoleState.Ignored;
        if (isProtected)
            return ProcessRoleState.Protected;
        return ProcessRoleState.Normal;
    }
}
