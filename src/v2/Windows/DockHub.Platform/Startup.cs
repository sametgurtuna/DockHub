using DockHub.Core.Diagnostics;
using Microsoft.Win32;

namespace DockHub.Platform;

/// <summary>
/// "Start with Windows", as 1.x does it: a value in the user's Run key (no administrator rights), the same name 1.x
/// uses, so only one DockHub starts at sign-in whichever version wrote it last.
/// </summary>
public static class Startup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DockHub";
    private const string LegacyValueName = "CustomDock";
    public const string Argument = "--startup";

    private static string Command => $"\"{Environment.ProcessPath}\" {Argument}";

    /// <summary>True when Windows starts this DockHub.exe at sign-in.</summary>
    public static bool IsThisApp()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string value && string.Equals(value, Command, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static void Set(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (key.GetValue(LegacyValueName) is not null) key.DeleteValue(LegacyValueName, throwOnMissingValue: false);
            if (enabled) key.SetValue(ValueName, Command);
            else if (key.GetValue(ValueName) is not null) key.DeleteValue(ValueName, throwOnMissingValue: false);
            Log.Info(enabled ? "starts with Windows" : "doesn't start with Windows");
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            Log.Error("start with Windows", e);
        }
    }
}
