using CustomDock.Core;
using static CustomDock.Native.NativeMethods;

namespace CustomDock.Native;

/// <summary>
/// Hides Windows' own volume and brightness indicator while DockHub's side indicator stands in for it, and brings it
/// back. Windows draws that indicator in a "NativeHWNDHost" window that only exists after the first volume key press;
/// minimizing it keeps it from showing. Newer Windows 11 builds draw it elsewhere, and then this does nothing.
/// </summary>
internal static class VolumeOsd
{
    private const int SW_MINIMIZE = 6;
    private const int SW_RESTORE = 9;

    private static IntPtr s_host;
    private static bool s_hidden;

    /// <summary>Hides the indicator if it can be found (it is looked for again until it exists).</summary>
    public static void Hide()
    {
        try
        {
            if (s_hidden && s_host != IntPtr.Zero && IsWindow(s_host) && IsIconic(s_host)) return;
            var host = Find();
            if (host == IntPtr.Zero) return;
            ShowWindow(host, SW_MINIMIZE);
            s_host = host;
            if (!s_hidden) Log.Info("Windows volume indicator hidden.");
            s_hidden = true;
        }
        catch (Exception ex)
        {
            Log.Debug($"Windows volume indicator could not be hidden: {ex.Message}");
        }
    }

    /// <summary>
    /// Brings the indicator back. With <paramref name="evenIfNotHiddenHere"/> it is also restored when an earlier run
    /// hid it and did not get to restore it (a crash).
    /// </summary>
    public static void Restore(bool evenIfNotHiddenHere = false)
    {
        if (!s_hidden && !evenIfNotHiddenHere) return;
        try
        {
            var host = s_host != IntPtr.Zero && IsWindow(s_host) ? s_host : Find();
            if (host != IntPtr.Zero && IsIconic(host))
            {
                ShowWindow(host, SW_RESTORE);
                Log.Info("Windows volume indicator restored.");
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"Windows volume indicator could not be restored: {ex.Message}");
        }
        s_hidden = false;
        s_host = IntPtr.Zero;
    }

    private static IntPtr Find()
    {
        IntPtr host = IntPtr.Zero;
        while ((host = FindWindowEx(IntPtr.Zero, host, "NativeHWNDHost", "")) != IntPtr.Zero)
        {
            if (FindWindowEx(host, IntPtr.Zero, "DirectUIHWND", "") != IntPtr.Zero) return host;
        }
        return IntPtr.Zero;
    }
}
