using DockHub.Core.Diagnostics;
using DockHub.Core.Start;

namespace DockHub.Platform;

/// <summary>
/// The files and folders Windows lists as used lately (its Recent folder), unless the user turned that list off in
/// Windows (Settings, Personalization, Start: show recently opened items), which DockHub follows.
/// </summary>
public static class RecentFiles
{
    public static bool Enabled
    {
        get
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
                return key?.GetValue("Start_TrackDocs") is not int value || value != 0;
            }
            catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException)
            {
                return true;
            }
        }
    }

    public static IReadOnlyList<RecentItem> Read(int count)
    {
        if (!Enabled) return [];
        try
        {
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
            if (folder.Length == 0 || !Directory.Exists(folder)) return [];
            var shortcuts = new DirectoryInfo(folder).EnumerateFiles("*.lnk").Select(f => (f.FullName, f.LastWriteTime));
            return RecentItems.From(shortcuts, count);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Warn("recent files: " + e.Message);
            return [];
        }
    }
}
