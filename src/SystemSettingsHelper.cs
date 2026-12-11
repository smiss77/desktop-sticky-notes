using System.IO;
using Microsoft.Win32;

namespace DesktopStickyNotes;

public static class SystemSettingsHelper
{
    private const string RegistryRunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovalPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string AppKeyName = "DesktopStickyNotes";
    private const string LegacyKey = "PaperTodo";
    private static string LegacyExecutable => Path.Combine(AppContext.BaseDirectory, "PaperTodo.exe");

    private static bool Matches(object? value, string path) => value is string command &&
        path.Length > 0 && string.Equals(command.Trim().Trim('"'), path, StringComparison.OrdinalIgnoreCase);

    private static string EntryName(RegistryKey? run, string path) => run?.GetValue(AppKeyName) == null &&
        (Matches(run?.GetValue(LegacyKey), LegacyExecutable) || Matches(run?.GetValue(LegacyKey), path)) ? LegacyKey : AppKeyName;

    // Retarget only this installation. Keeping the value name preserves Task Manager's startup approval.
    internal static void MigrateStartupTarget()
    {
        var path = Environment.ProcessPath;
        if (!Matches(path, Path.Combine(AppContext.BaseDirectory, "DesktopStickyNotes.exe"))) return;
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(RegistryRunPath, writable: true);
            if (run == null) return;
            foreach (var key in new[] { AppKeyName, LegacyKey })
                if (Matches(run.GetValue(key), LegacyExecutable)) run.SetValue(key, $"\"{path}\"", RegistryValueKind.String);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
    }

    public static bool IsStartupEnabled()
    {
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(RegistryRunPath);
            using var approval = Registry.CurrentUser.OpenSubKey(ApprovalPath);
            var path = Environment.ProcessPath ?? "";
            var key = EntryName(run, path);
            var value = run?.GetValue(key);
            return IsStartupEnabled(value, approval?.GetValue(key), path) ||
                key == LegacyKey && IsStartupEnabled(value, approval?.GetValue(key), LegacyExecutable);
        }
        catch { return false; }
    }

    public static bool ToggleStartup(bool enable)
    {
        try
        {
            var path = Environment.ProcessPath;
            if (string.IsNullOrEmpty(path)) return false;
            using var run = Registry.CurrentUser.CreateSubKey(RegistryRunPath, true);
            if (run == null) return false;
            var key = EntryName(run, path);
            if (!enable)
            {
                run.DeleteValue(key, false);
                return run.GetValue(key) == null;
            }
            run.SetValue(key, $"\"{path}\"", RegistryValueKind.String);
            using var approval = Registry.CurrentUser.OpenSubKey(ApprovalPath, true);
            if (!StartupApprovalAllowsLaunch(approval?.GetValue(key))) approval?.DeleteValue(key, false);
            return IsStartupEnabled(run.GetValue(key), approval?.GetValue(key), path);
        }
        catch { return false; }
    }

    internal static bool IsStartupEnabled(object? runValue, object? approvalValue, string processPath) =>
        Matches(runValue, processPath) && StartupApprovalAllowsLaunch(approvalValue);

    internal static bool StartupApprovalAllowsLaunch(object? approvalValue) => approvalValue is not byte[] data ||
        data.Length < 12 || (data[1] == 0 && data[2] == 0 && data[3] == 0 && data[0] is 0x00 or 0x02 or 0x06);
}
