using System.Runtime.InteropServices;
using System.Text;
using DockHub.Core.Apps;
using DockHub.Core.Diagnostics;

namespace DockHub.Platform;

/// <summary>
/// The windows the taskbar would show, and when they change. Listens the way a shell does: the shell hook (windows
/// created, destroyed, activated, flashing) on the dock's window, and a few window events the hook doesn't cover
/// (shown, hidden, minimized, cloaked when the virtual desktop changes, foreground). Events only say "something
/// changed"; <see cref="Snapshot"/> reads the whole list again, which is cheap (one pass over the top-level windows,
/// each process asked once). Made and used on the UI thread, whose message loop delivers the events.
/// </summary>
public sealed class WindowTracker : IDisposable
{
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003, EVENT_SYSTEM_MOVESIZEEND = 0x000B;
    private const uint EVENT_SYSTEM_MINIMIZESTART = 0x0016, EVENT_SYSTEM_MINIMIZEEND = 0x0017;
    private const uint EVENT_OBJECT_SHOW = 0x8002, EVENT_OBJECT_HIDE = 0x8003;
    private const uint EVENT_OBJECT_CLOAKED = 0x8017, EVENT_OBJECT_UNCLOAKED = 0x8018;
    private const int HSHELL_WINDOWCREATED = 1, HSHELL_WINDOWDESTROYED = 2, HSHELL_WINDOWACTIVATED = 4, HSHELL_REDRAW = 6;
    private const int HSHELL_HIGHBIT = 0x8000, HSHELL_FLASH = HSHELL_REDRAW | HSHELL_HIGHBIT, HSHELL_RUDEAPPACTIVATED = HSHELL_WINDOWACTIVATED | HSHELL_HIGHBIT;

    private static readonly HashSet<string> ShellClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
    };

    private readonly nint _owner;
    private readonly Action _changed;
    private readonly Win32.WinEventProc _eventProc;
    private readonly List<nint> _hooks = [];
    private readonly HashSet<nint> _flashing = [];
    private readonly Dictionary<uint, string?> _exes = [];
    private readonly Dictionary<uint, string?> _processAppIds = [];
    private readonly int _ownPid = Environment.ProcessId;
    private bool _disposed;

    /// <param name="owner">The dock's window: it receives the shell hook's messages (pass them to <see cref="OnMessage"/>).</param>
    /// <param name="changed">Called on the UI thread when the list may have changed. Often several times in a row: debounce.</param>
    public WindowTracker(nint owner, Action changed)
    {
        _owner = owner;
        _changed = changed;
        _eventProc = OnEvent;
        Hook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND);
        // A window dragged to another display: docks on every display list apps by display.
        Hook(EVENT_SYSTEM_MOVESIZEEND, EVENT_SYSTEM_MOVESIZEEND);
        Hook(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND);
        Hook(EVENT_OBJECT_SHOW, EVENT_OBJECT_HIDE);
        Hook(EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED);
        ShellHookMessage = Win32.RegisterWindowMessage("SHELLHOOK");
        if (!RegisterShellHookWindow(owner)) Log.Warn("shell hook not registered");
    }

    /// <summary>The registered message the shell hook sends to the owner window.</summary>
    public uint ShellHookMessage { get; }

    /// <summary>The lookups app keys need (shortcuts, packages); set by the app.</summary>
    public AppLookups? Lookups { get; set; }

    private void Hook(uint min, uint max)
    {
        nint hook = Win32.SetWinEventHook(min, max, 0, _eventProc, 0, 0, Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS);
        if (hook != 0) _hooks.Add(hook);
    }

    private void OnEvent(nint hook, uint type, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        // Only whole top-level windows: shows and hides of menus, tooltips and child windows are most of the traffic.
        if (_disposed || idObject != Win32.OBJID_WINDOW || idChild != 0 || hwnd == 0) return;
        if (type is EVENT_OBJECT_SHOW or EVENT_OBJECT_HIDE && GetAncestor(hwnd, GA_ROOT) != hwnd) return;
        if (type == EVENT_SYSTEM_FOREGROUND) _flashing.Remove(hwnd);
        _changed();
    }

    /// <summary>A message the owner window received; true when it was the shell hook's.</summary>
    public bool OnMessage(uint msg, nint wParam, nint lParam)
    {
        if (msg != ShellHookMessage || ShellHookMessage == 0) return false;
        switch ((int)wParam)
        {
            case HSHELL_FLASH:
                _flashing.Add(lParam);
                break;
            case HSHELL_WINDOWACTIVATED or HSHELL_RUDEAPPACTIVATED:
                _flashing.Remove(lParam);
                break;
            case HSHELL_WINDOWDESTROYED:
                _flashing.Remove(lParam);
                break;
            case HSHELL_WINDOWCREATED or HSHELL_REDRAW:
                break;
            default:
                return true;
        }
        _changed();
        return true;
    }

    /// <summary>The taskbar's windows now, topmost first (the order Windows keeps them in).</summary>
    public IReadOnlyList<OpenWindow> Snapshot()
    {
        var list = new List<OpenWindow>();
        nint foreground = Win32.GetForegroundWindow();
        EnumWindows((hwnd, _) =>
        {
            if (IsTaskbarWindow(hwnd, out uint pid)) list.Add(Describe(hwnd, pid, foreground));
            return true;
        }, 0);
        var pids = new HashSet<uint>();
        foreach (var window in list)
            if (GetWindowThreadProcessId(window.Handle, out uint pid) != 0) pids.Add(pid);
        foreach (uint pid in _exes.Keys.Where(p => !pids.Contains(p)).ToList())
        {
            _exes.Remove(pid);
            _processAppIds.Remove(pid);
        }
        _flashing.RemoveWhere(h => !IsWindow(h));
        return list;
    }

    private bool IsTaskbarWindow(nint hwnd, out uint pid)
    {
        pid = 0;
        if (!Win32.IsWindowVisible(hwnd)) return false;
        if (GetWindowThreadProcessId(hwnd, out pid) == 0 || pid == _ownPid) return false;
        long ex = Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE);
        if ((ex & Win32.WS_EX_APPWINDOW) == 0)
        {
            if ((ex & Win32.WS_EX_TOOLWINDOW) != 0 || (ex & Win32.WS_EX_NOACTIVATE) != 0) return false;
            if (GetWindow(hwnd, GW_OWNER) != 0) return false;
        }
        if (IsCloaked(hwnd)) return false;
        if (GetWindowTextLength(hwnd) == 0) return false;
        return !ShellClasses.Contains(Win32.ClassOf(hwnd));
    }

    private OpenWindow Describe(nint hwnd, uint pid, nint foreground)
    {
        string? exe = ExeOf(pid);
        string? windowAppId = WindowAppId(hwnd);
        string? appId = windowAppId ?? ProcessAppId(pid);
        bool frameHost = Win32.ClassOf(hwnd) == "ApplicationFrameWindow";
        string key = AppKey.ForWindow(exe, appId, frameHost, hwnd, Lookups);
        return new OpenWindow(hwnd, key, TitleOf(hwnd), hwnd == foreground, _flashing.Contains(hwnd), IsIconic(hwnd), exe, windowAppId);
    }

    private string? ExeOf(uint pid)
    {
        if (_exes.TryGetValue(pid, out string? known)) return known;
        string? exe = null;
        nint process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process != 0)
        {
            try
            {
                var buffer = new StringBuilder(1024);
                int size = buffer.Capacity;
                if (QueryFullProcessImageName(process, 0, buffer, ref size)) exe = buffer.ToString(0, size);
                _processAppIds[pid] = PackagedAppId(process);
            }
            finally
            {
                CloseHandle(process);
            }
        }
        _exes[pid] = exe;
        return exe;
    }

    private string? ProcessAppId(uint pid) => _processAppIds.GetValueOrDefault(pid);

    private static string? PackagedAppId(nint process)
    {
        int length = 0;
        if (GetApplicationUserModelId(process, ref length, null) != ERROR_INSUFFICIENT_BUFFER || length <= 0) return null;
        var buffer = new StringBuilder(length);
        return GetApplicationUserModelId(process, ref length, buffer) == 0 ? buffer.ToString() : null;
    }

    /// <summary>The AppUserModelID the window carries in its property store (web apps, UWP frames, Edge), or null.</summary>
    private static string? WindowAppId(nint hwnd)
    {
        var iid = typeof(ShellProperties.IPropertyStore).GUID;
        return SHGetPropertyStoreForWindow(hwnd, ref iid, out var store) == 0 ? ShellProperties.AppUserModelId(store) : null;
    }

    public static string TitleOf(nint hwnd)
    {
        int length = GetWindowTextLength(hwnd);
        if (length <= 0) return "";
        var buffer = new StringBuilder(length + 1);
        GetWindowText(hwnd, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    private static bool IsCloaked(nint hwnd) =>
        DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    // ---------------------------------------------------------------- Acting on windows

    /// <summary>Brings a window forward, restoring it if minimized.</summary>
    public static void Activate(nint hwnd)
    {
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        if (SetForegroundWindow(hwnd) && Win32.GetForegroundWindow() == hwnd) return;
        // Windows lets the process that got the last input set the foreground; a dock that never activates may not
        // count. An Alt press makes it so, as the taskbar's own trick.
        Win32.keybd_event(VK_MENU, 0, 0, 0);
        Win32.keybd_event(VK_MENU, 0, Win32.KEYEVENTF_KEYUP, 0);
        SetForegroundWindow(hwnd);
    }

    public static void Minimize(nint hwnd) => ShowWindow(hwnd, SW_MINIMIZE);

    /// <summary>Asks a window to close, as its close button would.</summary>
    public static void Close(nint hwnd) => PostMessage(hwnd, WM_CLOSE, 0, 0);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (nint hook in _hooks) Win32.UnhookWinEvent(hook);
        _hooks.Clear();
        DeregisterShellHookWindow(_owner);
    }

    // ---------------------------------------------------------------- Native

    private const uint GW_OWNER = 4, GA_ROOT = 2;
    private const int SW_RESTORE = 9, SW_MINIMIZE = 6;
    private const uint WM_CLOSE = 0x0010;
    private const byte VK_MENU = 0x12;
    private const int DWMWA_CLOAKED = 14;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;

    private delegate bool EnumWindowsProc(nint hwnd, nint param);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc proc, nint param);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint hwnd, uint cmd);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hwnd, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(nint hwnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(nint hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, StringBuilder text, int max);

    [DllImport("user32.dll")]
    private static extern bool RegisterShellHookWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool DeregisterShellHookWindow(nint hwnd);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);

    [DllImport("kernel32.dll")]
    private static extern nint OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(nint process, uint flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(nint process, ref int length, StringBuilder? id);

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(nint hwnd, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out ShellProperties.IPropertyStore? store);
}
