using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using CustomDock.Core;
using CustomDock.Native;
using static CustomDock.Native.NativeMethods;

namespace CustomDock.Shell;

/// <summary>
/// Window management: the Ctrl+Alt shortcuts that put the window in front on a half, a third, a corner, the middle or
/// another display, and the zones that appear while a window is dragged with Shift held. Works in screen pixels on
/// the visible frame (the invisible resize border around Windows 10 and 11 windows is added back), so windows meet
/// edge to edge on every display and DPI.
/// </summary>
public static class WindowManager
{
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const uint EVENT_SYSTEM_MOVESIZESTART = 0x000A;
    private const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B;
    private const int SW_MAXIMIZE = 3;
    private const long WS_CAPTION = 0x00C00000L;
    private const long WS_THICKFRAME = 0x00040000L;
    private const int VK_SHIFT = 0x10;
    private const int ERROR_ACCESS_DENIED = 5;

    private static readonly string[] ShellClasses = { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow" };

    /// <summary>Where a window was before the first shortcut moved it, so Center can put it back.</summary>
    private static readonly Dictionary<IntPtr, Box> s_before = new();
    private static (IntPtr Hwnd, SnapAction Action, int Step, Box Placed) s_last;
    private static bool s_warnedElevated;

    // ------------------------------------------------------------------ Shortcuts

    public static readonly (string Id, SnapAction Action)[] Shortcuts =
    {
        (HotkeyActions.SnapLeft, SnapAction.Left),
        (HotkeyActions.SnapRight, SnapAction.Right),
        (HotkeyActions.SnapMaximize, SnapAction.Maximize),
        (HotkeyActions.SnapCenter, SnapAction.Center),
        (HotkeyActions.SnapTopLeft, SnapAction.TopLeft),
        (HotkeyActions.SnapTopRight, SnapAction.TopRight),
        (HotkeyActions.SnapBottomLeft, SnapAction.BottomLeft),
        (HotkeyActions.SnapBottomRight, SnapAction.BottomRight),
        (HotkeyActions.SnapToggleMaximize, SnapAction.ToggleMaximize),
        (HotkeyActions.SnapNextDisplay, SnapAction.NextDisplay),
        (HotkeyActions.SnapPreviousDisplay, SnapAction.PreviousDisplay),
    };

    /// <summary>Applies a shortcut to the window in front.</summary>
    public static void Snap(SnapAction action)
    {
        var hwnd = FrontWindow();
        if (hwnd == IntPtr.Zero) return;
        var (work, _, _) = MonitorOf(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST));
        if (work.IsEmpty) return;

        switch (action)
        {
            case SnapAction.Maximize:
                Remember(hwnd);
                ShowWindow(hwnd, SW_MAXIMIZE);
                s_last = default;
                return;
            case SnapAction.ToggleMaximize:
                if (IsZoomed(hwnd)) ShowWindow(hwnd, SW_RESTORE);
                else
                {
                    Remember(hwnd);
                    ShowWindow(hwnd, SW_MAXIMIZE);
                }
                s_last = default;
                return;
            case SnapAction.NextDisplay:
            case SnapAction.PreviousDisplay:
                MoveToDisplay(hwnd, action == SnapAction.NextDisplay ? 1 : -1);
                return;
        }

        bool again = s_last.Hwnd == hwnd && s_last.Action == action && VisibleFrame(hwnd).Near(s_last.Placed);
        if (action == SnapAction.Center && again && s_before.Remove(hwnd, out var before))
        {
            // A second press puts the window back where it was before the shortcuts moved it.
            Place(hwnd, before);
            s_last = default;
            return;
        }

        int step = again && action is SnapAction.Left or SnapAction.Right ? s_last.Step + 1 : 0;
        Remember(hwnd);
        var target = WindowLayout.Target(action, work, step);
        if (Place(hwnd, target)) s_last = (hwnd, action, step, target);
    }

    /// <summary>The window in front, if it is one the user can move (not the desktop, the taskbar or DockHub).</summary>
    private static IntPtr FrontWindow()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return IntPtr.Zero;
        hwnd = GetAncestor(hwnd, GA_ROOT);
        return IsMovable(hwnd) ? hwnd : IntPtr.Zero;
    }

    private static bool IsMovable(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || hwnd == GetShellWindow() || !IsWindowVisible(hwnd)) return false;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == (uint)Environment.ProcessId) return false;
        if ((GetExStyle(hwnd) & WS_EX_TOOLWINDOW) != 0) return false;
        if ((GetStyle(hwnd) & (WS_CAPTION | WS_THICKFRAME)) == 0) return false;
        var name = new StringBuilder(64);
        GetClassName(hwnd, name, name.Capacity);
        return !ShellClasses.Contains(name.ToString());
    }

    private static void Remember(IntPtr hwnd)
    {
        // Only the place before the first move counts; snapping again keeps it.
        if (s_before.ContainsKey(hwnd) && s_last.Hwnd == hwnd) return;
        if (IsZoomed(hwnd) || IsIconic(hwnd)) return;
        var frame = VisibleFrame(hwnd);
        if (!frame.IsEmpty) s_before[hwnd] = frame;
        if (s_before.Count > 64) s_before.Remove(s_before.Keys.First());
    }

    private static void MoveToDisplay(IntPtr hwnd, int direction)
    {
        var monitors = MonitorHelper.GetAll().OrderBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top).ToList();
        if (monitors.Count < 2) return;
        var current = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        int index = monitors.FindIndex(m => m.Handle == current);
        if (index < 0) return;
        var from = ToBox(monitors[index].WorkArea);
        var to = ToBox(monitors[(index + direction + monitors.Count) % monitors.Count].WorkArea);

        bool maximized = IsZoomed(hwnd);
        if (maximized) ShowWindow(hwnd, SW_RESTORE);
        var frame = VisibleFrame(hwnd);
        Place(hwnd, WindowLayout.MoveToWork(frame, from, to));
        if (maximized) ShowWindow(hwnd, SW_MAXIMIZE);
        s_last = default;
    }

    /// <summary>Puts the visible frame of a window on <paramref name="target"/>.</summary>
    public static bool Place(IntPtr hwnd, Box target)
    {
        if (IsZoomed(hwnd) || IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        const uint flags = SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER;
        bool ok = false;
        // Twice: a window that lands on a display with another DPI rescales itself after the first move.
        for (int pass = 0; pass < 2; pass++)
        {
            if (!GetWindowRect(hwnd, out var rect)) return false;
            var window = Box.FromEdges(rect.Left, rect.Top, rect.Right, rect.Bottom);
            var place = WindowLayout.CompensateFrame(target, window, VisibleFrame(hwnd));
            ok = SetWindowPos(hwnd, IntPtr.Zero, place.X, place.Y, place.Width, place.Height, flags);
            if (!ok) break;
            if (VisibleFrame(hwnd).Near(target, 2)) break;
        }
        if (!ok && Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED) WarnElevated();
        return ok;
    }

    /// <summary>Windows of apps running as administrator can't be moved by DockHub; say so once.</summary>
    private static void WarnElevated()
    {
        if (s_warnedElevated) return;
        s_warnedElevated = true;
        AppServices.Notifications.Show(L.T("This window can't be moved"),
            L.T("It belongs to an app running as administrator. Windows lets only apps with the same rights move it."));
    }

    /// <summary>The frame you see (without the invisible resize border); the window rectangle if DWM has none.</summary>
    public static Box VisibleFrame(IntPtr hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT frame, Marshal.SizeOf<RECT>()) == 0 && frame.Width > 0)
            return Box.FromEdges(frame.Left, frame.Top, frame.Right, frame.Bottom);
        return GetWindowRect(hwnd, out var rect) ? Box.FromEdges(rect.Left, rect.Top, rect.Right, rect.Bottom) : default;
    }

    // ------------------------------------------------------------------ Displays

    /// <summary>The work area, the whole screen and the device name of a display.</summary>
    public static (Box Work, Box Screen, string Device) MonitorOf(IntPtr monitor)
    {
        var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return default;
        return (Box.FromEdges(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom),
            Box.FromEdges(info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom),
            info.szDevice ?? "");
    }

    private static Box ToBox(RECT r) => Box.FromEdges(r.Left, r.Top, r.Right, r.Bottom);

    // ------------------------------------------------------------------ Drag zones

    private static IntPtr s_hook;
    private static WinEventProc? s_proc;
    private static DispatcherTimer? s_timer;
    private static IntPtr s_dragged;
    private static bool s_resizing;
    private static ZoneOverlay? s_overlay;

    /// <summary>Watches window drags for the Shift zones, or stops watching, as the setting says.</summary>
    public static void SyncDragZones()
    {
        bool on = !AppServices.Config.DragZonesOff;
        if (on == (s_hook != IntPtr.Zero)) return;
        if (on)
        {
            s_proc = OnMoveSize;
            s_hook = SetWinEventHook(EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZEEND, IntPtr.Zero, s_proc, 0, 0,
                WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        }
        else
        {
            UnhookWinEvent(s_hook);
            s_hook = IntPtr.Zero;
            s_proc = null;
            EndDrag(apply: false);
        }
    }

    public static void Stop()
    {
        if (s_hook != IntPtr.Zero) UnhookWinEvent(s_hook);
        s_hook = IntPtr.Zero;
        EndDrag(apply: false);
        s_overlay?.Close();
        s_overlay = null;
    }

    private static void OnMoveSize(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != OBJID_WINDOW) return;
        if (eventType == EVENT_SYSTEM_MOVESIZESTART) BeginDrag(hwnd);
        else if (eventType == EVENT_SYSTEM_MOVESIZEEND && hwnd == s_dragged) EndDrag(apply: true);
    }

    private static void BeginDrag(IntPtr hwnd)
    {
        hwnd = GetAncestor(hwnd, GA_ROOT);
        if (!IsMovable(hwnd)) return;
        s_dragged = hwnd;
        // A press on the frame's edge resizes; only moves get zones.
        GetCursorPos(out var cursor);
        var frame = VisibleFrame(hwnd);
        const int edge = 4;
        s_resizing = !IsZoomed(hwnd) && (cursor.X < frame.X + edge || cursor.X >= frame.Right - edge ||
                                         cursor.Y < frame.Y + edge || cursor.Y >= frame.Bottom - edge);
        if (s_resizing) return;
        s_timer ??= CreateTimer();
        s_timer.Start();
    }

    private static DispatcherTimer CreateTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += (_, _) => TrackDrag();
        return timer;
    }

    private static void TrackDrag()
    {
        if (s_dragged == IntPtr.Zero) return;
        bool shift = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
        if (!shift)
        {
            s_overlay?.HideZones();
            return;
        }
        GetCursorPos(out var cursor);
        var monitor = MonitorFromPoint(cursor, MONITOR_DEFAULTTONEAREST);
        var (work, screen, device) = MonitorOf(monitor);
        if (work.IsEmpty) return;
        var zones = WindowLayout.Zones(AppServices.Config.GetZoneLayout(device, screen), work);
        s_overlay ??= new ZoneOverlay();
        s_overlay.ShowZones(work, zones, WindowLayout.HitZone(zones, cursor.X, cursor.Y));
    }

    private static void EndDrag(bool apply)
    {
        s_timer?.Stop();
        var hwnd = s_dragged;
        s_dragged = IntPtr.Zero;
        var zone = s_overlay?.Chosen;
        s_overlay?.HideZones();
        if (!apply || hwnd == IntPtr.Zero || zone is not { } target) return;
        // After Windows has finished its own move (and its snap, which Shift does not trigger).
        System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
        {
            Remember(hwnd);
            Place(hwnd, target);
        }, DispatcherPriority.Background);
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vk);
}
