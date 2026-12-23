using System.Runtime.InteropServices;
using DockHub.Core.Windowing;

namespace DockHub.Platform;

/// <summary>
/// 1.x's window shortcuts: the window in front goes to a half, a third, a corner, the middle or another display.
/// Works in screen pixels on the visible frame (the invisible resize border around Windows 11 windows is added back),
/// so windows meet edge to edge on every display and DPI. A port of 1.x's WindowManager; its drag zones are
/// <see cref="WindowDrags"/> and the app's zone overlay.
/// </summary>
public static class WindowPlacer
{
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int SW_MAXIMIZE = 3, SW_RESTORE = 9;
    private const long WS_CAPTION = 0x00C00000L, WS_THICKFRAME = 0x00040000L;
    private const uint GA_ROOT = 2, MONITOR_DEFAULTTONEAREST = 2;
    private const uint SWP_NOOWNERZORDER = 0x0200;
    private const int ERROR_ACCESS_DENIED = 5;

    private static readonly string[] ShellClasses = ["Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow"];

    /// <summary>Where a window was before the first shortcut moved it, so Center pressed again can put it back.</summary>
    private static readonly Dictionary<nint, ScreenBox> Before = [];
    private static (nint Window, SnapAction Action, int Step, ScreenBox Placed) _last;

    /// <summary>Raised once when a window can't be moved because its app runs as administrator.</summary>
    public static event Action? Refused;

    /// <summary>Applies a shortcut to the window in front. False when there was nothing to move.</summary>
    public static bool Snap(SnapAction action) => FrontWindow() is var hwnd and not 0 && Snap(hwnd, action);

    public static bool Snap(nint hwnd, SnapAction action)
    {
        var work = WorkAreaOf(hwnd);
        if (work.IsEmpty) return false;
        switch (action)
        {
            case SnapAction.Maximize:
                Remember(hwnd);
                ShowWindow(hwnd, SW_MAXIMIZE);
                _last = default;
                return true;
            case SnapAction.ToggleMaximize:
                if (IsZoomed(hwnd)) ShowWindow(hwnd, SW_RESTORE);
                else
                {
                    Remember(hwnd);
                    ShowWindow(hwnd, SW_MAXIMIZE);
                }
                _last = default;
                return true;
            case SnapAction.NextDisplay or SnapAction.PreviousDisplay:
                return MoveToDisplay(hwnd, action == SnapAction.NextDisplay ? 1 : -1);
        }

        bool again = _last.Window == hwnd && _last.Action == action && VisibleFrame(hwnd).Near(_last.Placed);
        if (action == SnapAction.Center && again && Before.Remove(hwnd, out var before))
        {
            // A second press puts the window back where it was before the shortcuts moved it.
            Place(hwnd, before);
            _last = default;
            return true;
        }

        int step = again && action is SnapAction.Left or SnapAction.Right ? _last.Step + 1 : 0;
        Remember(hwnd);
        var target = WindowLayout.Target(action, work, step);
        if (!Place(hwnd, target)) return false;
        _last = (hwnd, action, step, target);
        return true;
    }

    /// <summary>The window in front, if it is one the user can move (not the desktop, the taskbar or DockHub).</summary>
    public static nint FrontWindow()
    {
        nint hwnd = Win32.GetForegroundWindow();
        if (hwnd == 0) return 0;
        hwnd = GetAncestor(hwnd, GA_ROOT);
        return IsMovable(hwnd) ? hwnd : 0;
    }

    public static bool IsMovable(nint hwnd)
    {
        if (hwnd == 0 || hwnd == GetShellWindow() || !Win32.IsWindowVisible(hwnd)) return false;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == (uint)Environment.ProcessId) return false;
        if ((Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE) & Win32.WS_EX_TOOLWINDOW) != 0) return false;
        if ((Win32.GetWindowLongPtr(hwnd, Win32.GWL_STYLE) & (WS_CAPTION | WS_THICKFRAME)) == 0) return false;
        return !ShellClasses.Contains(Win32.ClassOf(hwnd));
    }

    public static bool IsMaximized(nint hwnd) => IsZoomed(hwnd);

    /// <summary>The desktop itself (its icons' window).</summary>
    public static bool IsDesktop(nint hwnd) => Win32.ClassOf(hwnd) is "Progman" or "WorkerW";

    public static bool IsMinimized(nint hwnd) => IsIconic(hwnd);

    public static void Maximize(nint hwnd) => ShowWindow(hwnd, SW_MAXIMIZE);

    /// <summary>Sends a window away without giving another the focus, and brings one back the same way.</summary>
    public static void MinimizeQuietly(nint hwnd) => ShowWindowAsync(hwnd, 7 /* SW_SHOWMINNOACTIVE */);

    public static void RestoreQuietly(nint hwnd) => ShowWindowAsync(hwnd, 4 /* SW_SHOWNOACTIVATE */);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(nint hwnd, int command);

    /// <summary>The frame you see (without the invisible resize border); the window rectangle if DWM has none.</summary>
    public static ScreenBox VisibleFrame(nint hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out Win32.RECT frame, Marshal.SizeOf<Win32.RECT>()) == 0 && frame.Width > 0)
            return ScreenBox.FromEdges(frame.Left, frame.Top, frame.Right, frame.Bottom);
        return Win32.GetWindowRect(hwnd, out var rect) ? ScreenBox.FromEdges(rect.Left, rect.Top, rect.Right, rect.Bottom) : default;
    }

    /// <summary>Puts the visible frame of a window on <paramref name="target"/>.</summary>
    public static bool Place(nint hwnd, ScreenBox target)
    {
        if (IsZoomed(hwnd) || IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        const uint flags = Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | SWP_NOOWNERZORDER;
        bool ok = false;
        // Twice: a window that lands on a display with another DPI rescales itself after the first move.
        for (int pass = 0; pass < 2; pass++)
        {
            if (!Win32.GetWindowRect(hwnd, out var rect)) return false;
            var window = ScreenBox.FromEdges(rect.Left, rect.Top, rect.Right, rect.Bottom);
            var place = WindowLayout.CompensateFrame(target, window, VisibleFrame(hwnd));
            ok = Win32.SetWindowPos(hwnd, 0, place.X, place.Y, place.Width, place.Height, flags);
            if (!ok) break;
            if (VisibleFrame(hwnd).Near(target, 2)) break;
        }
        if (!ok && Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED) Refused?.Invoke();
        return ok;
    }

    /// <summary>Keeps where a window is before DockHub moves it, so Center pressed twice puts it back.</summary>
    public static void Remember(nint hwnd)
    {
        // Only the place before the first move counts; snapping again keeps it.
        if (Before.ContainsKey(hwnd) && _last.Window == hwnd) return;
        if (IsZoomed(hwnd) || IsIconic(hwnd)) return;
        var frame = VisibleFrame(hwnd);
        if (!frame.IsEmpty) Before[hwnd] = frame;
        if (Before.Count > 64) Before.Remove(Before.Keys.First());
    }

    private static bool MoveToDisplay(nint hwnd, int direction)
    {
        var displays = Displays.All().OrderBy(d => d.Bounds.Left).ThenBy(d => d.Bounds.Top).ToList();
        if (displays.Count < 2) return false;
        nint current = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        int index = displays.FindIndex(d => d.Monitor == current);
        if (index < 0) return false;
        var from = ToBox(displays[index].WorkArea);
        var to = ToBox(displays[(index + direction + displays.Count) % displays.Count].WorkArea);
        bool maximized = IsZoomed(hwnd);
        if (maximized) ShowWindow(hwnd, SW_RESTORE);
        bool ok = Place(hwnd, WindowLayout.MoveToWork(VisibleFrame(hwnd), from, to));
        if (maximized) ShowWindow(hwnd, SW_MAXIMIZE);
        _last = default;
        return ok;
    }

    /// <summary>The work area of the display a window is on (most of it).</summary>
    public static ScreenBox WorkAreaOf(nint hwnd)
    {
        nint monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        foreach (var display in Displays.All())
            if (display.Monitor == monitor) return ToBox(display.WorkArea);
        return default;
    }

    private static ScreenBox ToBox(Win32.RECT r) => ScreenBox.FromEdges(r.Left, r.Top, r.Right, r.Bottom);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern nint GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hwnd, int command);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out Win32.RECT value, int size);
}
