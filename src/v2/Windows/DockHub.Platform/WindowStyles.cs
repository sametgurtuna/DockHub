using System.Runtime.InteropServices;
using static DockHub.Platform.Win32;

namespace DockHub.Platform;

/// <summary>What makes a window a dock: no frame, not in the taskbar or Alt+Tab, never activated, see-through.</summary>
public static class WindowStyles
{
    /// <summary>A bare popup: no caption, frame or border bits left for DWM to draw. Pair with WM_NCCALCSIZE returning 0.</summary>
    public static void MakeFrameless(nint hwnd)
    {
        long style = GetWindowLongPtr(hwnd, GWL_STYLE);
        SetWindowLongPtr(hwnd, GWL_STYLE, (nint)((style & ~WS_FRAME_BITS) | WS_POPUP));
        SetWindowPos(hwnd, 0, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    public static void ChangeExStyle(nint hwnd, long add, long remove = 0)
    {
        long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, (nint)((ex | add) & ~remove));
    }

    /// <summary>Not in the taskbar or Alt+Tab, and clicks don't take focus from the window the user works in.</summary>
    public static void MakeToolWindow(nint hwnd) => ChangeExStyle(hwnd, WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, WS_EX_APPWINDOW);

    /// <summary>A menu needs a window that can be active: the dock allows it only while one is open.</summary>
    public static void SetActivatable(nint hwnd, bool activatable)
    {
        if (activatable) ChangeExStyle(hwnd, 0, WS_EX_NOACTIVATE);
        else ChangeExStyle(hwnd, WS_EX_NOACTIVATE);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS { public nint hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }

    /// <summary>For WM_WINDOWPOSCHANGING: a change of order puts the window under all others.</summary>
    public static void KeepAtBottom(nint windowPos)
    {
        var pos = Marshal.PtrToStructure<WINDOWPOS>(windowPos);
        if ((pos.flags & SWP_NOZORDER) != 0) return;
        pos.hwndInsertAfter = HWND_BOTTOM;
        Marshal.StructureToPtr(pos, windowPos, false);
    }

    /// <summary>Windows 11 draws a thin border around every window; the dock has none. Asked again after every glass change.</summary>
    public static void HideBorder(nint hwnd)
    {
        int none = unchecked((int)0xFFFFFFFE);
        DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref none, sizeof(int));
    }

    /// <summary>1: square (the dock draws its own corners), 2: rounded by DWM.</summary>
    public static void SetCorners(nint hwnd, bool rounded)
    {
        int value = rounded ? 2 : 1;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref value, sizeof(int));
    }

    /// <summary>Lets a host backdrop brush show the blurred desktop behind this window.</summary>
    public static void AllowHostBackdrop(nint hwnd)
    {
        int on = 1;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_HOSTBACKDROPBRUSH, ref on, sizeof(int));
    }

    /// <summary>
    /// See-through where nothing is drawn: DWM blur-behind with an empty region (no blur is drawn) and a black, that
    /// is transparent, erased background (WM_ERASEBKGND).
    /// </summary>
    public static void MakeSeeThrough(nint hwnd)
    {
        var margins = new MARGINS();
        DwmExtendFrameIntoClientArea(hwnd, ref margins);
        nint region = CreateRectRgn(-2, -2, -1, -1);
        var blur = new DWM_BLURBEHIND { dwFlags = 3, fEnable = 1, hRgnBlur = region };
        DwmEnableBlurBehindWindow(hwnd, ref blur);
        DeleteObject(region);
    }

    /// <summary>Undoes MakeSeeThrough (before the Acrylic controller takes the window).</summary>
    public static void ResetSeeThrough(nint hwnd)
    {
        var blur = new DWM_BLURBEHIND { dwFlags = 1, fEnable = 0 };
        DwmEnableBlurBehindWindow(hwnd, ref blur);
    }

    /// <summary>Paints the client area black (transparent with MakeSeeThrough). For WM_ERASEBKGND; true when done.</summary>
    public static bool EraseTransparent(nint hwnd, nint hdc)
    {
        if (!GetClientRect(hwnd, out var rect)) return false;
        nint black = CreateSolidBrush(0);
        FillRect(hdc, ref rect, black);
        DeleteObject(black);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy { public int AccentState, AccentFlags; public uint GradientColor; public int AnimationId; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData { public int Attribute; public nint Data; public int SizeOfData; }

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(nint hwnd, ref WindowCompositionAttributeData data);

    /// <summary>The blur DockHub 1.x uses over the whole window: 0 off, 3 blur, 4 acrylic. Color is AABBGGRR.</summary>
    public static void SetAccent(nint hwnd, int state, uint color)
    {
        var accent = new AccentPolicy { AccentState = state, GradientColor = color };
        int size = Marshal.SizeOf<AccentPolicy>();
        nint ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new WindowCompositionAttributeData { Attribute = 19, Data = ptr, SizeOfData = size };
            SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    /// <summary>0xAARRGGBB to the accent blur's AABBGGRR.</summary>
    public static uint ToAbgr(uint argb) => (argb & 0xFF00FF00) | ((argb & 0x00FF0000) >> 16) | ((argb & 0x000000FF) << 16);
}
