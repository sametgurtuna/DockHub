using System.Runtime.InteropServices;

namespace DockHub.Platform;

/// <summary>
/// The window a plugin's script runs in: real and shown, but one pixel far off the screen (WebView2 doesn't reliably run
/// pages in a window that was never shown). No taskbar button, and it never takes the focus.
/// </summary>
public static class ScriptWindow
{
    private static nint s_hwnd;

    /// <summary>The window if there is one, else 0.</summary>
    public static nint Current => s_hwnd;

    public static nint Handle
    {
        get
        {
            if (s_hwnd == 0) s_hwnd = CreateWindowEx(0x08000080 /* no activate, tool window */, "Static", "DockHub plugins", 0x90000000 /* popup, visible */, -32000, -32000, 1, 1, 0, 0, 0, 0);
            return s_hwnd;
        }
    }

    public static void Close()
    {
        if (s_hwnd != 0) DestroyWindow(s_hwnd);
        s_hwnd = 0;
    }

    /// <summary>Ctrl+V in the window that has the keyboard.</summary>
    public static void Paste()
    {
        const byte control = 0x11, v = 0x56;
        Win32.keybd_event(control, 0, 0, 0);
        Win32.keybd_event(v, 0, 0, 0);
        Win32.keybd_event(v, 0, Win32.KEYEVENTF_KEYUP, 0);
        Win32.keybd_event(control, 0, Win32.KEYEVENTF_KEYUP, 0);
    }

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hwnd);
}
