using System.Runtime.InteropServices;
using System.Text;
using DockHub.Core.Apps;
using DockHub.Core.Diagnostics;

namespace DockHub.Platform;

/// <summary>
/// The Windows answers app keys need (<see cref="AppLookups"/>): what a shortcut points at, the app in a package,
/// whether a folder is a Squirrel install. Each answer is remembered: pins don't change often, and a wrong guess only
/// costs a running indicator.
/// </summary>
public static class AppResolver
{
    private static readonly Dictionary<string, ShortcutTarget?> Shortcuts = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string?> PackageApps = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, bool> SquirrelRoots = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lock Gate = new();

    public static AppLookups Lookups { get; } = new()
    {
        Shortcut = ReadShortcut,
        PackageAppId = PackageAppId,
        IsSquirrelRoot = IsSquirrelRoot,
    };

    public static ShortcutTarget? ReadShortcut(string path)
    {
        lock (Gate)
            if (Shortcuts.TryGetValue(path, out var known)) return known;
        ShortcutTarget? result = null;
        try
        {
            var link = (IShellLinkW)new ShellLink();
            try
            {
                ((IPersistFile)link).Load(path, 0);
                var target = new StringBuilder(1024);
                link.GetPath(target, target.Capacity, 0, 0);
                var arguments = new StringBuilder(2048);
                link.GetArguments(arguments, arguments.Capacity);
                string? appId = ShellProperties.AppUserModelId(link as ShellProperties.IPropertyStore);
                result = new ShortcutTarget(Empty(target), Empty(arguments), appId);
            }
            finally
            {
                Marshal.ReleaseComObject(link);
            }
        }
        catch (Exception e)
        {
            Log.Warn($"shortcut {path}: {e.Message}");
        }
        lock (Gate) Shortcuts[path] = result;
        return result;
    }

    /// <summary>The AppUserModelID of a package family's app, when it has exactly one.</summary>
    public static string? PackageAppId(string familyName)
    {
        lock (Gate)
            if (PackageApps.TryGetValue(familyName, out var known)) return known;
        string? result = null;
        try
        {
            var manager = new Windows.Management.Deployment.PackageManager();
            var package = manager.FindPackagesForUser(string.Empty, familyName).FirstOrDefault();
            var entries = package?.GetAppListEntries();
            if (entries is { Count: 1 }) result = entries[0].AppUserModelId;
        }
        catch (Exception e)
        {
            Log.Warn($"package {familyName}: {e.Message}");
        }
        lock (Gate) PackageApps[familyName] = result;
        return result;
    }

    public static bool IsSquirrelRoot(string directory)
    {
        lock (Gate)
            if (SquirrelRoots.TryGetValue(directory, out bool known)) return known;
        bool result = false;
        try
        {
            result = File.Exists(Path.Combine(directory, "Update.exe")) && Directory.EnumerateDirectories(directory, "app-*").Any();
        }
        catch (Exception)
        {
            // Not readable: not ours to match.
        }
        lock (Gate) SquirrelRoots[directory] = result;
        return result;
    }

    private static string? Empty(StringBuilder text) => text.Length == 0 ? null : text.ToString();

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, nint findData, uint flags);
        void GetIDList(out nint list);
        void SetIDList(nint list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int max);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int command);
        void SetShowCmd(int command);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int max, out int icon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int icon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(nint hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid id);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string file, bool remember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
    }
}
