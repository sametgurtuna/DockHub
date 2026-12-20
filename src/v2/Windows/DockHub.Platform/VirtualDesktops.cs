using System.Runtime.InteropServices;
using DockHub.Core.Diagnostics;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace DockHub.Platform;

/// <summary>A Windows virtual desktop: its id as Windows keeps it, and its name.</summary>
public sealed record VirtualDesktop(string Id, string Name);

/// <summary>
/// Windows' virtual desktops as Explorer writes them to the registry (their ids, names and the current one), which is
/// steady across Windows 11 releases where the COM interfaces aren't. Only read: switching desktops stays Windows'
/// (Win+Ctrl+arrows, Task view); DockHub follows. Watched with a registry change notice, no polling.
/// </summary>
public sealed class VirtualDesktops : IDisposable
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";

    private RegistryKey? _key;
    private EventWaitHandle? _signal;
    private RegisteredWaitHandle? _wait;
    private bool _disposed;

    /// <summary>Raised on a worker thread when the desktops or the current one may have changed.</summary>
    public event Action? Changed;

    public static IReadOnlyList<VirtualDesktop> List()
    {
        var list = new List<VirtualDesktop>();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            if (key?.GetValue("VirtualDesktopIDs") is not byte[] ids) return list;
            for (int i = 0; i + 16 <= ids.Length; i += 16)
            {
                string id = new Guid(ids.AsSpan(i, 16)).ToString("B").ToUpperInvariant();
                using var desktop = key.OpenSubKey(@"Desktops\" + id);
                string name = desktop?.GetValue("Name") as string is { Length: > 0 } n ? n : "";
                list.Add(new(id, name));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Warn("virtual desktops: " + e.Message);
        }
        return list;
    }

    /// <summary>The desktop on screen now (null with one desktop, or when Windows doesn't say).</summary>
    public static string? Current()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            if (key?.GetValue("CurrentVirtualDesktop") is byte[] { Length: 16 } current) return new Guid(current).ToString("B").ToUpperInvariant();
            // Older layout: per session.
            using var session = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\SessionInfo\{System.Diagnostics.Process.GetCurrentProcess().SessionId}\VirtualDesktops");
            if (session?.GetValue("CurrentVirtualDesktop") is byte[] { Length: 16 } old) return new Guid(old).ToString("B").ToUpperInvariant();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
        }
        return null;
    }

    public void Start()
    {
        if (_key is not null || _disposed) return;
        try
        {
            _key = Registry.CurrentUser.CreateSubKey(Key, writable: false);
            _signal = new AutoResetEvent(false);
            Arm();
            _wait = ThreadPool.RegisterWaitForSingleObject(_signal, (_, _) =>
            {
                if (_disposed) return;
                Arm();
                Changed?.Invoke();
            }, null, Timeout.Infinite, executeOnlyOnce: false);
        }
        catch (Exception e)
        {
            Log.Warn("virtual desktops not watched: " + e.Message);
        }
    }

    /// <summary>One notice per call: armed again after each.</summary>
    private void Arm()
    {
        if (_key is null || _signal is null) return;
        const int NameAndValues = 0x1 | 0x4; // REG_NOTIFY_CHANGE_NAME | REG_NOTIFY_CHANGE_LAST_SET
        RegNotifyChangeKeyValue(_key.Handle, true, NameAndValues, _signal.SafeWaitHandle, true);
    }

    public void Dispose()
    {
        _disposed = true;
        _wait?.Unregister(null);
        _signal?.Dispose();
        _key?.Dispose();
    }

    /// <summary>Sets the wallpaper (a picture file), as the Personalization page does.</summary>
    public static bool SetWallpaper(string path)
    {
        if (!File.Exists(path)) return false;
        const uint SetDeskWallpaper = 0x0014, UpdateAndBroadcast = 0x01 | 0x02;
        return SystemParametersInfo(SetDeskWallpaper, 0, path, UpdateAndBroadcast);
    }

    [DllImport("advapi32.dll")]
    private static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, bool watchSubtree, int filter, SafeWaitHandle evt, bool asynchronous);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, string value, uint winIni);
}
