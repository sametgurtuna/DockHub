using System.Runtime.InteropServices;
using DockHub.Core.Windowing;

namespace DockHub.Platform;

/// <summary>
/// Tells when the user starts and stops dragging another app's window by its title bar, for 1.x's Shift drag zones.
/// A WinEvent hook on the thread that made it (the UI thread), so the events come in through its message loop.
/// Presses on the frame's edge resize, and are left out.
/// </summary>
public sealed class WindowDrags : IDisposable
{
    private const uint EVENT_SYSTEM_MOVESIZESTART = 0x000A, EVENT_SYSTEM_MOVESIZEEND = 0x000B;
    private const uint GA_ROOT = 2;
    private const int VK_SHIFT = 0x10;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    private readonly Action<nint> _started;
    private readonly Action<nint> _ended;
    private readonly Win32.WinEventProc _proc;
    private nint _hook;

    public WindowDrags(Action<nint> started, Action<nint> ended)
    {
        _started = started;
        _ended = ended;
        _proc = OnEvent;
    }

    public bool Watching => _hook != 0;

    /// <summary>The window being moved now (0 when none).</summary>
    public nint Dragged { get; private set; }

    public bool Start()
    {
        if (_hook != 0) return true;
        _hook = Win32.SetWinEventHook(EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZEEND, 0, _proc, 0, 0,
            Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS);
        return _hook != 0;
    }

    public void Stop()
    {
        if (_hook != 0) Win32.UnhookWinEvent(_hook);
        _hook = 0;
        Dragged = 0;
    }

    public void Dispose() => Stop();

    private void OnEvent(nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != Win32.OBJID_WINDOW) return;
        if (eventType == EVENT_SYSTEM_MOVESIZESTART)
        {
            hwnd = GetAncestor(hwnd, GA_ROOT);
            if (!WindowPlacer.IsMovable(hwnd) || Resizing(hwnd)) return;
            Dragged = hwnd;
            _started(hwnd);
        }
        else if (eventType == EVENT_SYSTEM_MOVESIZEEND && Dragged != 0)
        {
            var was = Dragged;
            Dragged = 0;
            _ended(was);
        }
    }

    /// <summary>A press within a few pixels of the visible frame's edge resizes; only moves get zones.</summary>
    private static bool Resizing(nint hwnd)
    {
        if (IsZoomed(hwnd) || !Win32.GetCursorPos(out var cursor)) return false;
        var frame = WindowPlacer.VisibleFrame(hwnd);
        const int edge = 4;
        return cursor.X < frame.X + edge || cursor.X >= frame.Right - edge || cursor.Y < frame.Y + edge || cursor.Y >= frame.Bottom - edge;
    }

    public static bool ShiftHeld => (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;

    /// <summary>The display under the pointer: its work area, whole screen and device name (1.x's key for its layout).</summary>
    public static (ScreenBox Work, ScreenBox Screen, string Device, int X, int Y)? UnderPointer()
    {
        if (!Win32.GetCursorPos(out var cursor)) return null;
        nint monitor = MonitorFromPoint(cursor, MONITOR_DEFAULTTONEAREST);
        foreach (var display in Displays.All())
            if (display.Monitor == monitor)
                return (Box(display.WorkArea), Box(display.Bounds), display.Device, cursor.X, cursor.Y);
        return null;
    }

    private static ScreenBox Box(Win32.RECT r) => ScreenBox.FromEdges(r.Left, r.Top, r.Right, r.Bottom);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(nint hwnd);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(Win32.POINT point, uint flags);
}
