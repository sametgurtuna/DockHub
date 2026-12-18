using System.Runtime.InteropServices;

namespace DockHub.Platform;

/// <summary>
/// Whether the desktop (or the taskbar, or nothing) is in front, from a foreground hook that runs only while someone
/// asks (1.x's "mediaNotchDesktopOnly"). DockHub's own windows keep what was decided before, so opening the notch
/// itself or the dock changes nothing. The hook is out of context: its calls come on the thread that made it.
/// </summary>
public sealed class DesktopWatch : IDisposable
{
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;

    private readonly Win32.WinEventProc _proc;
    private readonly Action _changed;
    private nint _hook;

    public DesktopWatch(Action changed)
    {
        _changed = changed;
        _proc = OnForeground;
        _hook = Win32.SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, _proc, 0, 0, Win32.WINEVENT_OUTOFCONTEXT);
        nint now = Win32.GetForegroundWindow();
        DesktopInFront = IsDesktop(now);
    }

    public bool DesktopInFront { get; private set; }

    private void OnForeground(nint hook, uint type, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (_hook == 0 || IsOwn(hwnd)) return;
        bool desktop = IsDesktop(hwnd);
        if (desktop == DesktopInFront) return;
        DesktopInFront = desktop;
        _changed();
    }

    public static bool IsDesktop(nint hwnd) =>
        hwnd == 0 || IsOwn(hwnd) || Win32.ClassOf(hwnd) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";

    private static readonly uint OwnProcessId = (uint)Environment.ProcessId;

    private static bool IsOwn(nint hwnd) => hwnd != 0 && GetWindowThreadProcessId(hwnd, out uint pid) != 0 && pid == OwnProcessId;

    public void Dispose()
    {
        if (_hook == 0) return;
        Win32.UnhookWinEvent(_hook);
        _hook = 0;
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
}
