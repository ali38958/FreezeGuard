using Microsoft.Win32;

namespace FreezeGuard.Core.Storage;

/// <summary>
/// Manages optional per-user Windows logon startup via HKCU\Software\Microsoft\Windows\CurrentVersion\Run.
/// Never requires elevation and always launches minimized to the System Tray (--tray).
/// </summary>
public static class UserStartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "FreezeGuard";

    public static bool IsSupportedOnCurrentOs() => OperatingSystem.IsWindows();

    public static bool IsEnabled()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var val = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static string? GetRegisteredCommand()
    {
        if (!OperatingSystem.IsWindows())
            return null;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) as string;
        }
        catch
        {
            return null;
        }
    }

    public static bool SetEnabled(bool enable, string executablePath, out string? error, string? dataDirectory = null)
    {
        error = null;
        if (!OperatingSystem.IsWindows())
        {
            error = "Startup registration is only supported on Windows.";
            return false;
        }

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                error = "Could not open HKCU Run registry key.";
                return false;
            }

            if (!enable)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                return true;
            }

            if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
            {
                error = "Executable path does not exist.";
                return false;
            }

            string fullExe = Path.GetFullPath(executablePath);
            string cmd = string.IsNullOrWhiteSpace(dataDirectory)
                ? $"\"{fullExe}\" --tray"
                : $"\"{fullExe}\" --tray --dir \"{Path.GetFullPath(dataDirectory).TrimEnd('\\')}\"";

            key.SetValue(ValueName, cmd, RegistryValueKind.String);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
