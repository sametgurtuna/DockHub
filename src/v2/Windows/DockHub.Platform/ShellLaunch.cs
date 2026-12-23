using System.Diagnostics;
using DockHub.Core.Diagnostics;

namespace DockHub.Platform;

/// <summary>Starting what a dock item points at, as Explorer would: programs, shortcuts, documents, folders, shell: links.</summary>
public static class ShellLaunch
{
    /// <summary>Asks Windows to run it as administrator; the user may say no.</summary>
    public static bool StartAsAdmin(string exe)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            Log.Info("not started as administrator: " + e.Message);
            return false;
        }
    }

    public static bool Start(string target, string? arguments = null)
    {
        try
        {
            var info = new ProcessStartInfo(target) { UseShellExecute = true };
            if (!string.IsNullOrWhiteSpace(arguments)) info.Arguments = arguments;
            string? folder = Path.IsPathFullyQualified(target) ? Path.GetDirectoryName(target) : null;
            if (folder is not null && Directory.Exists(folder)) info.WorkingDirectory = folder;
            using var _ = Process.Start(info);
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException or ArgumentException)
        {
            Log.Warn($"couldn't start {target}: {e.Message}");
            return false;
        }
    }
}
