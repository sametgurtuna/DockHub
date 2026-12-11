using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CustomDock.Core;

/// <summary>
/// Windows' own light and dark mode (Settings › Personalization › Colors): the same two values the Settings app
/// writes, followed by the broadcast that tells open apps and the taskbar to repaint.
/// </summary>
public static class WindowsTheme
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    /// <summary>Sets apps and Windows (taskbar, Start) to dark or light; false when the setting couldn't be written.</summary>
    public static bool SetDark(bool dark)
    {
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(Key))
            {
                key.SetValue("AppsUseLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
                key.SetValue("SystemUsesLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
            }
            SendMessageTimeout(HWND_BROADCAST, WM_SETTINGCHANGE, IntPtr.Zero, "ImmersiveColorSet", SMTO_ABORTIFHUNG, 300, out _);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not switch Windows to {(dark ? "dark" : "light")} mode: {ex.Message}");
            return false;
        }
    }

    private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);
    private const uint WM_SETTINGCHANGE = 0x001A;
    private const uint SMTO_ABORTIFHUNG = 0x0002;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);
}
