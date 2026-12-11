using System.Runtime.InteropServices;
using FreezeGuard.Core.Contracts;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Diagnostics.Debug;
using Windows.Win32.System.Diagnostics.ToolHelp;
using Windows.Win32.System.Threading;

namespace FreezeGuard.Engine.Diagnostics;

public sealed record ThreadWaitChainResult(
    uint InspectedThreadId,
    bool IsCycle,
    IReadOnlyList<WaitChainNodeRecord> Nodes);

/// <summary>
/// Member 3: Wraps Windows Wait Chain Traversal (OpenThreadWaitChainSession / GetThreadWaitChain)
/// to extract kernel synchronization wait graphs and detect circular deadlock chains.
/// </summary>
public sealed unsafe class WaitChainAnalyzer
{
    private const uint WCT_MAX_NODE_COUNT = 16;
    private const uint WCT_OUT_OF_PROC_FLAG = 0x1;
    private const uint WCT_OUT_OF_PROC_COM_FLAG = 0x2;
    private const uint WCT_OUT_OF_PROC_CS_FLAG = 0x4;
    private const uint WCT_ALL_FLAGS = WCT_OUT_OF_PROC_FLAG | WCT_OUT_OF_PROC_COM_FLAG | WCT_OUT_OF_PROC_CS_FLAG;

    public ThreadWaitChainResult InspectThread(uint threadId)
    {
        if (threadId == 0)
            return new ThreadWaitChainResult(0, false, []);

        var hWct = PInvoke.OpenThreadWaitChainSession(0, null);
        if (hWct == null)
            return new ThreadWaitChainResult(threadId, false, []);

        try
        {
            return QuerySingleThread(hWct, threadId);
        }
        finally
        {
            PInvoke.CloseThreadWaitChainSession(hWct);
        }
    }

    /// <summary>
    /// Inspects the primary UI thread first; if no cycle is found on the UI thread directly,
    /// also checks up to 12 worker threads of the same process to catch worker-pool deadlocks stalling the UI.
    /// </summary>
    public ThreadWaitChainResult InspectProcessWithPrimaryThread(int pid, uint primaryUiThreadId)
    {
        var hWct = PInvoke.OpenThreadWaitChainSession(0, null);
        if (hWct == null)
            return new ThreadWaitChainResult(primaryUiThreadId, false, []);

        try
        {
            var uiChain = QuerySingleThread(hWct, primaryUiThreadId);
            if (uiChain.IsCycle)
                return uiChain;

            int checkedWorkers = 0;
            foreach (uint workerTid in EnumerateProcessThreads(pid))
            {
                if (workerTid == primaryUiThreadId)
                    continue;
                if (++checkedWorkers > 12)
                    break;

                var workerChain = QuerySingleThread(hWct, workerTid);
                if (workerChain.IsCycle)
                    return workerChain;
            }

            return uiChain;
        }
        finally
        {
            PInvoke.CloseThreadWaitChainSession(hWct);
        }
    }

    private static ThreadWaitChainResult QuerySingleThread(void* hWct, uint threadId)
    {
        Span<WAITCHAIN_NODE_INFO> rawNodes = stackalloc WAITCHAIN_NODE_INFO[(int)WCT_MAX_NODE_COUNT];
        uint count = WCT_MAX_NODE_COUNT;
        bool ok = PInvoke.GetThreadWaitChain(
            hWct,
            0,
            (WAIT_CHAIN_THREAD_OPTIONS)WCT_ALL_FLAGS,
            threadId,
            ref count,
            rawNodes,
            out BOOL isCycle);

        if (!ok || count == 0)
            return new ThreadWaitChainResult(threadId, false, []);

        int safeCount = (int)Math.Min(count, WCT_MAX_NODE_COUNT);
        var parsed = new List<WaitChainNodeRecord>(safeCount);

        for (int i = 0; i < safeCount; i++)
        {
            ref readonly var n = ref rawNodes[i];
            string objType = FormatObjectType(n.ObjectType);
            string status = FormatObjectStatus(n.ObjectStatus);

            if (n.ObjectType == WCT_OBJECT_TYPE.WctThreadType)
            {
                parsed.Add(new WaitChainNodeRecord(
                    Index: i,
                    ObjectType: objType,
                    ObjectName: $"PID {n.Anonymous.ThreadObject.ProcessId} / TID {n.Anonymous.ThreadObject.ThreadId}",
                    ProcessId: n.Anonymous.ThreadObject.ProcessId,
                    ThreadId: n.Anonymous.ThreadObject.ThreadId,
                    WaitStatus: status,
                    WaitTimeMs: n.Anonymous.ThreadObject.WaitTime,
                    ContextSwitches: (int)n.Anonymous.ThreadObject.ContextSwitches));
            }
            else
            {
                string lockName = ExtractLockObjectName(in n);
                parsed.Add(new WaitChainNodeRecord(
                    Index: i,
                    ObjectType: objType,
                    ObjectName: string.IsNullOrWhiteSpace(lockName) ? $"<Unnamed {objType}>" : lockName,
                    ProcessId: 0,
                    ThreadId: 0,
                    WaitStatus: status,
                    WaitTimeMs: 0,
                    ContextSwitches: 0));
            }
        }

        return new ThreadWaitChainResult(threadId, (bool)isCycle, parsed);
    }

    private static string ExtractLockObjectName(in WAITCHAIN_NODE_INFO node)
    {
        fixed (WAITCHAIN_NODE_INFO* pNode = &node)
        {
            char* pChars = (char*)&pNode->Anonymous.LockObject.ObjectName;
            int len = 0;
            while (len < 128 && pChars[len] != '\0')
                len++;
            return len > 0 ? new string(pChars, 0, len) : string.Empty;
        }
    }

    private static List<uint> EnumerateProcessThreads(int pid)
    {
        var list = new List<uint>(16);
        var hSnap = PInvoke.CreateToolhelp32Snapshot(CREATE_TOOLHELP_SNAPSHOT_FLAGS.TH32CS_SNAPTHREAD, 0);
        if (hSnap.IsNull || hSnap == new HANDLE(new IntPtr(-1)))
            return list;

        try
        {
            var te = new THREADENTRY32 { dwSize = (uint)sizeof(THREADENTRY32) };
            if (PInvoke.Thread32First(hSnap, ref te))
            {
                do
                {
                    if ((int)te.th32OwnerProcessID == pid)
                        list.Add(te.th32ThreadID);
                }
                while (PInvoke.Thread32Next(hSnap, ref te));
            }
        }
        finally
        {
            PInvoke.CloseHandle(hSnap);
        }
        return list;
    }

    public static string FormatWaitChainArrowGraph(IReadOnlyList<WaitChainNodeRecord> nodes, bool isCycle)
    {
        if (nodes.Count == 0)
            return "No kernel wait-chain nodes returned.";

        var parts = new List<string>(nodes.Count + 1);
        foreach (var n in nodes)
        {
            if (n.ObjectType == "Thread")
                parts.Add($"Thread {n.ThreadId} (PID {n.ProcessId}, {n.WaitStatus}, wait={n.WaitTimeMs}ms)");
            else
                parts.Add($"{n.ObjectType} \"{n.ObjectName}\" [{n.WaitStatus}]");
        }

        string chain = string.Join(" --> ", parts);
        return isCycle ? $"{chain} [CYCLE DETECTED]" : chain;
    }

    private static string FormatObjectType(WCT_OBJECT_TYPE t) => t switch
    {
        WCT_OBJECT_TYPE.WctCriticalSectionType => "CriticalSection",
        WCT_OBJECT_TYPE.WctSendMessageType => "SendMessage",
        WCT_OBJECT_TYPE.WctMutexType => "Mutex",
        WCT_OBJECT_TYPE.WctAlpcType => "ALPC/RPC",
        WCT_OBJECT_TYPE.WctComType => "COM",
        WCT_OBJECT_TYPE.WctThreadWaitType => "ThreadWait",
        WCT_OBJECT_TYPE.WctProcessWaitType => "ProcessWait",
        WCT_OBJECT_TYPE.WctThreadType => "Thread",
        WCT_OBJECT_TYPE.WctComActivationType => "COMActivation",
        WCT_OBJECT_TYPE.WctSocketIoType => "SocketIO",
        WCT_OBJECT_TYPE.WctSmbIoType => "SmbFileIO",
        _ => "UnknownWait"
    };

    private static string FormatObjectStatus(WCT_OBJECT_STATUS s) => s switch
    {
        WCT_OBJECT_STATUS.WctStatusNoAccess => "NoAccess",
        WCT_OBJECT_STATUS.WctStatusRunning => "Running",
        WCT_OBJECT_STATUS.WctStatusBlocked => "Blocked",
        WCT_OBJECT_STATUS.WctStatusPidOnly => "PidOnly",
        WCT_OBJECT_STATUS.WctStatusPidOnlyRpcss => "PidOnlyRpcss",
        WCT_OBJECT_STATUS.WctStatusOwned => "Owned",
        WCT_OBJECT_STATUS.WctStatusNotOwned => "NotOwned",
        WCT_OBJECT_STATUS.WctStatusAbandoned => "Abandoned",
        _ => "Unknown"
    };
}
