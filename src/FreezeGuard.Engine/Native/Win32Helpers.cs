using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;
using FILETIME = System.Runtime.InteropServices.ComTypes.FILETIME;

namespace FreezeGuard.Engine.Native;

public static partial class NtdllNative
{
    [LibraryImport("ntdll.dll")]
    public static partial int NtSuspendProcess(nint processHandle);

    [LibraryImport("ntdll.dll")]
    public static partial int NtResumeProcess(nint processHandle);
}

public static unsafe class Win32Helpers
{
    public const uint ATTACH_PARENT_PROCESS = 0xFFFFFFFF;
    public const uint WAIT_TIMEOUT_CODE = 0x00000102;
    public const uint STILL_ACTIVE_CODE = 259;

    public static void AttachParentConsoleForCli()
    {
        try
        {
            if (!Console.IsOutputRedirected)
            {
                PInvoke.AttachConsole(ATTACH_PARENT_PROCESS);
            }
        }
        catch
        {
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong FileTimeToUInt64(FILETIME ft)
        => ((ulong)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long FileTimeToSignedTicks(FILETIME ft)
        => (long)FileTimeToUInt64(ft);

    public static bool TryGetProcessStartTimeTicks(HANDLE hProcess, out long startTimeTicks)
    {
        startTimeTicks = 0;
        if (!PInvoke.GetProcessTimes(hProcess, out var creation, out _, out _, out _))
            return false;

        startTimeTicks = FileTimeToSignedTicks(creation);
        return startTimeTicks > 0;
    }

    public static long GetCurrentProcessStartTimeTicks()
    {
        var hCur = PInvoke.GetCurrentProcess();
        return TryGetProcessStartTimeTicks(hCur, out var ticks) ? ticks : 0;
    }

    public static bool IsProcessAliveOnHandle(HANDLE hProcess)
    {
        var wait = PInvoke.WaitForSingleObject(hProcess, 0);
        return (uint)wait == WAIT_TIMEOUT_CODE;
    }

    /// <summary>
    /// Opens a process handle and verifies on that exact kernel handle that the process is still running
    /// and its CreationTime matches <paramref name="expectedStartTimeTicks"/> (eliminates PID-reuse TOCTOU).
    /// Caller owns closing <paramref name="handle"/> when true is returned.
    /// </summary>
    public static bool TryOpenVerifiedProcess(
        int pid,
        long expectedStartTimeTicks,
        PROCESS_ACCESS_RIGHTS desiredAccess,
        out HANDLE handle,
        out string? failureReason)
    {
        handle = HANDLE.Null;
        failureReason = null;

        if (pid <= 4)
        {
            failureReason = "Kernel/System PID <= 4 cannot be opened.";
            return false;
        }

        var access = desiredAccess | PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE;
        var h = PInvoke.OpenProcess(access, false, (uint)pid);
        if (h.IsNull)
        {
            // Retry without SYNCHRONIZE in case a sandboxed process denies SYNCHRONIZE
            access = desiredAccess | PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION;
            h = PInvoke.OpenProcess(access, false, (uint)pid);
            if (h.IsNull)
            {
                var err = Marshal.GetLastWin32Error();
                failureReason = $"OpenProcess failed (Win32 error {err}).";
                return false;
            }
        }

        if (!TryGetProcessStartTimeTicks(h, out var actualStartTicks))
        {
            var err = Marshal.GetLastWin32Error();
            PInvoke.CloseHandle(h);
            failureReason = $"GetProcessTimes failed (Win32 error {err}).";
            return false;
        }

        if (expectedStartTimeTicks > 0 && actualStartTicks != expectedStartTimeTicks)
        {
            PInvoke.CloseHandle(h);
            failureReason = $"PID {pid} was reused (expected start {expectedStartTimeTicks}, actual {actualStartTicks}).";
            return false;
        }

        if (PInvoke.GetExitCodeProcess(h, out var exitCode) && exitCode != STILL_ACTIVE_CODE)
        {
            PInvoke.CloseHandle(h);
            failureReason = $"PID {pid} has already exited (code {exitCode}).";
            return false;
        }

        handle = h;
        return true;
    }

    public static string QueryExecutablePath(HANDLE hProcess)
    {
        Span<char> buffer = stackalloc char[1024];
        uint size = (uint)buffer.Length;
        if (PInvoke.QueryFullProcessImageName(hProcess, PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32, buffer, ref size) && size > 0)
        {
            return new string(buffer[..(int)size]);
        }
        return string.Empty;
    }

    /// <summary>
    /// Resolves the active foreground window PID, plus any hosted UWP CoreWindow PID inside ApplicationFrameHost.exe.
    /// </summary>
    public static (int PrimaryPid, HashSet<int> AllForegroundPids) GetForegroundProcessIds()
    {
        var set = new HashSet<int>();
        var hwnd = PInvoke.GetForegroundWindow();
        if (hwnd.IsNull)
            return (0, set);

        uint pid = 0;
        PInvoke.GetWindowThreadProcessId(hwnd, &pid);
        if (pid == 0)
            return (0, set);

        int primary = (int)pid;
        set.Add(primary);

        // Check for hosted child windows (e.g. UWP CoreWindow inside ApplicationFrameHost.exe)
        var handleGc = GCHandle.Alloc(set);
        try
        {
            PInvoke.EnumChildWindows(hwnd, EnumChildWindowCallback, new LPARAM(GCHandle.ToIntPtr(handleGc)));
        }
        finally
        {
            handleGc.Free();
        }

        // If ApplicationFrameHost hosts a distinct real app PID, prefer the hosted app as PrimaryPid
        if (set.Count > 1)
        {
            foreach (var childPid in set)
            {
                if (childPid != primary)
                {
                    primary = childPid;
                    break;
                }
            }
        }

        return (primary, set);
    }

    private static BOOL EnumChildWindowCallback(HWND childHwnd, LPARAM lParam)
    {
        if (lParam.Value == 0)
            return true;

        var gch = GCHandle.FromIntPtr(lParam.Value);
        if (gch.Target is HashSet<int> set)
        {
            uint cPid = 0;
            PInvoke.GetWindowThreadProcessId(childHwnd, &cPid);
            if (cPid > 4)
                set.Add((int)cPid);
        }
        return true;
    }

    public static string GetWindowTitle(HWND hwnd)
    {
        int len = PInvoke.GetWindowTextLength(hwnd);
        if (len <= 0)
            return string.Empty;

        int cap = Math.Min(len + 2, 512);
        Span<char> buf = stackalloc char[cap];
        fixed (char* p = buf)
        {
            int copied = PInvoke.GetWindowText(hwnd, p, cap);
            return copied > 0 ? new string(buf[..copied]) : string.Empty;
        }
    }

    public static bool IsWindowCloaked(HWND hwnd)
    {
        const int DWMWA_CLOAKED = 14;
        int cloaked = 0;
        var hr = PInvoke.DwmGetWindowAttribute(
            hwnd,
            Windows.Win32.Graphics.Dwm.DWMWINDOWATTRIBUTE.DWMWA_CLOAKED,
            &cloaked,
            (uint)sizeof(int));
        if (hr.Succeeded && cloaked != 0)
            return true;
        _ = DWMWA_CLOAKED;
        return false;
    }
}
