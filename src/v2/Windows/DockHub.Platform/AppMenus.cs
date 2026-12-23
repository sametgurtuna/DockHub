using System.Diagnostics;
using System.Runtime.InteropServices;
using DockHub.Core.Apps;
using DockHub.Core.Diagnostics;

namespace DockHub.Platform;

/// <summary>What an app's menu on the dock offers beyond its windows (<see cref="JumpLists"/>), and ending an app that hangs.</summary>
public static class AppMenus
{
    public sealed record Recent(string Name, string Path);

    /// <summary>The app's recent files and folders. Reads shortcuts, so not on the UI thread.</summary>
    public static IReadOnlyList<Recent> RecentFor(string exe, int count = 6)
    {
        var found = new List<Recent>();
        if (!RecentFiles.Enabled) return found;
        string app = JumpLists.AppName(exe);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string path)
        {
            if (found.Count >= count || !seen.Add(path) || !(Directory.Exists(path) || File.Exists(path))) return;
            string name = Path.GetFileName(path.TrimEnd('\\'));
            found.Add(new(name.Length > 0 ? name : path, path));
        }
        try
        {
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), recent = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
            if (app == "explorer")
            {
                // Explorer's own jump list: its frequent folders.
                string file = Path.Combine(recent, "AutomaticDestinations", "f01b4d95cf55d32a.automaticDestinations-ms");
                if (File.Exists(file))
                    foreach (string path in JumpLists.PathsIn(File.ReadAllBytes(file)))
                        if (Directory.Exists(path)) Add(path);
            }
            if (app is "code" or "code - insiders")
            {
                string file = Path.Combine(roaming, app == "code" ? "Code" : "Code - Insiders", "User", "globalStorage", "storage.json");
                if (File.Exists(file))
                    foreach (string path in JumpLists.CodeProjects(File.ReadAllText(file))) Add(path);
            }
            foreach (var item in RecentFiles.Read(80))
            {
                if (found.Count >= count) break;
                // The name says what kind of file it is: only shortcuts that may match are opened.
                if (!JumpLists.Opens(app, item.Name, folder: !Path.HasExtension(item.Name))) continue;
                if (AppResolver.ReadShortcut(item.Shortcut)?.Target is { } target && JumpLists.Opens(app, target, Directory.Exists(target))) Add(target);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Warn("recent files of an app: " + e.Message);
        }
        return found;
    }

    [DllImport("user32.dll")]
    private static extern bool EndTask(nint hwnd, bool shutDown, bool force);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    /// <summary>Ends the programs that own the windows, as Task Manager's "End task" does. Never Explorer or DockHub.</summary>
    public static Task EndAsync(IReadOnlyList<nint> windows) => Task.Run(() =>
    {
        foreach (var group in windows.GroupBy(w => { GetWindowThreadProcessId(w, out uint pid); return pid; }))
        {
            if (group.Key <= 4 || group.Key == (uint)Environment.ProcessId) continue;
            try
            {
                using var process = Process.GetProcessById((int)group.Key);
                bool explorer = process.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase);
                foreach (nint window in group) EndTask(window, false, force: !explorer);
                if (!explorer && !process.WaitForExit(500)) process.Kill(entireProcessTree: true);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                Log.Warn($"process {group.Key} not ended: {e.Message}");
            }
        }
    });
}
