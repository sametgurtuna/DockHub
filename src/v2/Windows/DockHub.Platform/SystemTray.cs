using System.Runtime.InteropServices;
using System.Text;
using DockHub.Core.Diagnostics;
using DockHub.Core.Tray;
using Microsoft.Win32;
using static DockHub.Platform.Win32;

namespace DockHub.Platform;

/// <summary>An icon as the dock draws it: a copy taken on the tray's thread.</summary>
public sealed record TrayIconInfo(string Key, string Path, string Tip, IconPixels? Pixels, int IconStamp);

/// <summary>
/// The notification area while DockHub stands in for the taskbar. Apps give their icons to the first window of class
/// "Shell_TrayWnd" they find, so DockHub has one of its own, above Explorer's and never shown. Everything it is told
/// goes on to Explorer too, whose answer is the one the caller gets for everything but icons: screen edges keep
/// working, and when the taskbar comes back its icons are all there.
/// <para>
/// The window lives on a thread of its own, so a busy dock never makes an app wait. The way DockHub 1.x did this was
/// ManagedShell (Apache-2.0); this is the small part of it the dock needs.
/// </para>
/// </summary>
public sealed class SystemTray : IDisposable
{
    private const string TrayClass = "Shell_TrayWnd";
    private const uint WM_DESTROY = 2, WM_CLOSE = 0x10, WM_COPYDATA = 0x4A, WM_TIMER = 0x113, WM_USER = 0x400;
    private static readonly nint HWND_TOPMOST = -1;

    private readonly Action<IReadOnlyList<TrayIconInfo>> _changed;
    private readonly TrayList _list = new();
    private readonly Dictionary<TrayIcon, (IconPixels? Pixels, int Stamp)> _pixels = [];
    private readonly Dictionary<string, RECT> _places = [];
    private readonly Lock _gate = new();
    private readonly ManualResetEventSlim _ready = new();
    // A window class keeps the procedure it was first registered with for as long as DockHub runs, whichever tray made it:
    // one procedure for all of them, and each tray has a thread of its own.
    private static readonly WndProc Procedure = (hwnd, msg, wParam, lParam) =>
        _mine is { } tray ? tray.OnMessage(hwnd, msg, wParam, lParam) : DefWindowProc(hwnd, msg, wParam, lParam);

    [ThreadStatic]
    private static SystemTray? _mine;
    private Thread? _thread;
    private nint _hwnd;
    private int _stamp;
    private bool _told;
    private (string Key, TrayButton Button, long At) _lastClick;

    /// <param name="changed">Called on the tray's thread with every icon there is, after each change.</param>
    public SystemTray(Action<IReadOnlyList<TrayIconInfo>> changed)
    {
        _changed = changed;
    }

    private static long _calledAt = long.MinValue / 2;

    /// <summary>"TaskbarCreated" was DockHub's own call for icons just now: Explorer didn't restart.</summary>
    public static bool JustCalled => Environment.TickCount64 - _calledAt < 2000;

    public bool Running => _hwnd != 0;

    /// <summary>Explorer's taskbar window, never DockHub's own stand-in.</summary>
    public static nint ExplorerTray()
    {
        nint hwnd = 0;
        while ((hwnd = FindWindowEx(0, hwnd, TrayClass, null)) != 0)
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != (uint)Environment.ProcessId) return hwnd;
        }
        return 0;
    }

    public void Start()
    {
        if (_thread is not null) return;
        _thread = new Thread(Run) { IsBackground = true, Name = "DockHub.Tray" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(3));
        if (_hwnd == 0)
        {
            Log.Warn("tray: no window");
            return;
        }
        // Apps add their icons again on this, now to DockHub's window.
        _calledAt = Environment.TickCount64;
        SendNotifyMessage(HWND_BROADCAST, RegisterWindowMessage("TaskbarCreated"), 0, 0);
        Log.Info("tray: listening");
    }

    /// <summary>Closes the window: apps find Explorer's again. Any thread, more than once is fine.</summary>
    public void Dispose()
    {
        nint hwnd = _hwnd;
        if (hwnd == 0) return;
        PostMessage(hwnd, WM_CLOSE, 0, 0);
        if (Environment.CurrentManagedThreadId != _thread?.ManagedThreadId) _thread?.Join(TimeSpan.FromSeconds(1));
    }

    /// <summary>Where the dock draws an icon, in physical pixels: apps ask, to open their panels beside it.</summary>
    public void SetPlace(string key, RECT rect)
    {
        lock (_gate) _places[key] = rect;
    }

    /// <summary>Tells an icon's app about a click at a place on the screen, as Explorer would.</summary>
    public void Click(string key, TrayButton button, int x, int y)
    {
        long now = Environment.TickCount64;
        bool second = _lastClick.Key == key && _lastClick.Button == button && now - _lastClick.At <= GetDoubleClickTime();
        _lastClick = second ? default : (key, button, now);
        Tell(key, icon => TrayClicks.Click(button, icon.Version, second), x, y);
    }

    /// <summary>The pointer moved over an icon.</summary>
    public void Hover(string key, int x, int y) => Tell(key, _ => new[] { TrayClicks.Move }, x, y);

    private void Tell(string key, Func<TrayIcon, IReadOnlyList<uint>> messages, int x, int y)
    {
        TrayIcon? icon;
        lock (_gate) icon = _list.All.FirstOrDefault(i => i.Key == key);
        if (icon is null || icon.Callback == 0) return;
        nint window = (nint)icon.Window;
        // The app may bring its menu to the front.
        GetWindowThreadProcessId(window, out uint pid);
        AllowSetForegroundWindow(pid);
        foreach (uint message in messages(icon))
        {
            var (w, l) = TrayClicks.Args(icon, message, x, y);
            SendNotifyMessage(window, icon.Callback, w, l);
        }
    }

    // ---------------------------------------------------------------- The window

    private void Run()
    {
        _mine = this;
        try
        {
            nint module = GetModuleHandle(null);
            foreach (string name in new[] { TrayClass, "TrayNotifyWnd" })
            {
                var c = new WNDCLASS { lpfnWndProc = Procedure, hInstance = module, lpszClassName = name };
                if (RegisterClass(ref c) == 0 && Marshal.GetLastWin32Error() != 1410 /* already there */)
                {
                    Log.Warn($"tray: class {name} refused ({Marshal.GetLastWin32Error()})");
                    return;
                }
            }
            const uint popup = 0x80000000, child = 0x40000000, topmost = 0x8, toolWindow = 0x80, noActivate = 0x08000000;
            nint hwnd = CreateWindowEx(topmost | toolWindow | noActivate, TrayClass, "", popup, 0, 0, 0, 0, 0, 0, module, 0);
            if (hwnd == 0)
            {
                Log.Warn($"tray: window refused ({Marshal.GetLastWin32Error()})");
                return;
            }
            // Some apps look for this child to find the icons' place.
            CreateWindowEx(0, "TrayNotifyWnd", "", child, 0, 0, 0, 0, hwnd, 0, module, 0);
            ShareTaskband(hwnd);
            SetTimer(hwnd, 1, 2000, 0);
            StayFirst(hwnd);
            _hwnd = hwnd;
            s_window = _hwnd;
            _ready.Set();
            while (GetMessage(out var m, 0, 0, 0) > 0)
            {
                TranslateMessage(ref m);
                DispatchMessage(ref m);
            }
        }
        catch (Exception e)
        {
            Log.Error("tray", e);
        }
        finally
        {
            _hwnd = 0;
            s_window = _hwnd;
            _ready.Set();
        }
    }

    private nint OnMessage(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            switch (msg)
            {
                case WM_COPYDATA when lParam != 0:
                    return OnCopyData(msg, wParam, lParam);
                case WM_TIMER:
                    StayFirst(hwnd);
                    ShareTaskband(hwnd);
                    RemoveDead();
                    if (!_told) Publish();
                    return 0;
                case WM_CLOSE when hwnd == _hwnd:
                    KillTimer(hwnd, 1);
                    RemoveProp(hwnd, TaskbandProperty);
                    DestroyWindow(hwnd);
                    return 0;
                case WM_DESTROY when hwnd == _hwnd:
                    PostQuitMessage(0);
                    return 0;
                // What apps say to the taskbar itself (not the messages registered by name, which reach every window).
                case WM_COMMAND or (>= WM_USER and < 0xC000):
                    return Forward(msg, wParam, lParam);
            }
        }
        catch (Exception e)
        {
            // An exception must not leave a window procedure.
            Log.Error("tray message", e);
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private nint OnCopyData(uint msg, nint wParam, nint lParam)
    {
        var copy = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);
        if (copy.lpData != 0 && copy.cbData is > 0 and < 65536)
        {
            var data = new byte[copy.cbData];
            Marshal.Copy(copy.lpData, data, 0, data.Length);
            if (copy.dwData == 1 && TrayMessage.Parse(data) is { } message)
            {
                nint explorer = Forward(msg, wParam, lParam);
                bool known = OnIcon(message);
                return known ? 1 : explorer;
            }
            if (copy.dwData == 3 && PlaceOf(data) is { } place) return place;
        }
        return Forward(msg, wParam, lParam);
    }

    private bool OnIcon(TrayMessage message)
    {
        TrayIcon? icon;
        bool changed;
        lock (_gate)
        {
            icon = _list.Apply(message, PathOf);
            if (icon is null) return false;
            changed = message.Action != TrayAction.SetVersion;
            if (message.Action == TrayAction.Delete)
            {
                _pixels.Remove(icon);
                _places.Remove(icon.Key);
            }
            else if (message.Has(TrayMessage.HasIcon))
            {
                // Read before the call returns: the app may destroy its icon right after.
                _pixels[icon] = (message.Icon == 0 ? null : ShellIcons.FromHandle((nint)message.Icon), ++_stamp);
            }
        }
        if (changed) Publish();
        return true;
    }

    /// <summary>Shell_NotifyIconGetRect: the icon's top left corner, then its bottom right.</summary>
    private nint? PlaceOf(byte[] data)
    {
        if (data.Length < 40) return null;
        uint what = BitConverter.ToUInt32(data, 4);
        lock (_gate)
        {
            var icon = _list.Find(BitConverter.ToUInt32(data, 16), BitConverter.ToUInt32(data, 20), new Guid(data.AsSpan(24, 16)));
            if (icon is null || !_places.TryGetValue(icon.Key, out var r)) return null;
            return what switch
            {
                1 => (nint)(uint)((ushort)r.Left | (ushort)r.Top << 16),
                2 => (nint)(uint)((ushort)r.Right | (ushort)r.Bottom << 16),
                _ => null,
            };
        }
    }

    private static nint Forward(uint msg, nint wParam, nint lParam)
    {
        nint explorer = ExplorerTray();
        if (explorer == 0) return 0;
        const uint abortIfHung = 2;
        if (SendMessageTimeout(explorer, msg, wParam, lParam, abortIfHung, 4000, out nint result) != 0) return result;
        Log.Warn($"tray: Explorer didn't answer message 0x{msg:X} (error {Marshal.GetLastPInvokeError()})");
        return 0;
    }

    /// <summary>Apps take the first window of the class from the top, so DockHub's stays above Explorer's.</summary>
    /// <summary>
    /// ITaskbarList (progress on a button, WinUI's IsShownInSwitchers) asks the first "Shell_TrayWnd" which window has
    /// the buttons, and fails without an answer: apps that don't expect that stop. The answer is Explorer's own,
    /// which still keeps them. Read again on the timer, as Explorer may restart.
    /// </summary>
    private static void ShareTaskband(nint hwnd)
    {
        nint band = ExplorerTray() is var explorer and not 0 ? GetProp(explorer, TaskbandProperty) : 0;
        if (band != 0 && band != GetProp(hwnd, TaskbandProperty)) SetProp(hwnd, TaskbandProperty, band);
    }

    private const string TaskbandProperty = "TaskbandHWND";

    private static readonly object AsideGate = new();
    private static nint s_window;

    /// <summary>
    /// A taskbar message of DockHub's own (a strip at a screen edge, the taskbar's state). Windows hands it to the first
    /// "Shell_TrayWnd"; passed on from DockHub's, Explorer answered but kept no strip. So DockHub's window goes below
    /// Explorer's for the length of the call.
    /// </summary>
    internal static nuint Directly(Func<nuint> call)
    {
        lock (AsideGate)
        {
            nint own = s_window;
            if (own == 0) return call();
            SetWindowPos(own, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            try { return call(); }
            finally { SetWindowPos(own, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE); }
        }
    }

    private static void StayFirst(nint hwnd)
    {
        // Never waits: the thread that holds the gate waits for this one.
        if (!Monitor.TryEnter(AsideGate)) return;
        try { Raise(hwnd); }
        finally { Monitor.Exit(AsideGate); }
    }

    private static void Raise(nint hwnd)
    {
        if (FindWindow(TrayClass, null) != hwnd) SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    private void RemoveDead()
    {
        lock (_gate)
        {
            var dead = _list.RemoveDead(w => IsWindow((nint)w));
            if (dead.Count == 0) return;
            foreach (var icon in dead)
            {
                _pixels.Remove(icon);
                _places.Remove(icon.Key);
            }
        }
        Publish();
    }

    private void Publish()
    {
        TrayIconInfo[] icons;
        lock (_gate)
            icons = _list.Visible.Select(i => _pixels.TryGetValue(i, out var p) ? new TrayIconInfo(i.Key, i.Path, i.Tip, p.Pixels, p.Stamp) : new TrayIconInfo(i.Key, i.Path, i.Tip, null, 0))
                .DistinctBy(i => i.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        _told = true;
        _changed(icons);
    }

    private static string PathOf(uint window)
    {
        GetWindowThreadProcessId((nint)window, out uint pid);
        nint process = OpenProcess(0x1000 /* query limited information */, false, pid);
        if (process == 0) return "";
        try
        {
            var name = new StringBuilder(1024);
            int size = name.Capacity;
            return QueryFullProcessImageName(process, 0, name, ref size) ? name.ToString() : "";
        }
        finally { CloseHandle(process); }
    }

    /// <summary>The programs whose icons Windows shows outside its overflow (HKCU\Control Panel\NotifyIconSettings).</summary>
    public static HashSet<string> PromotedPaths()
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
            foreach (string name in root?.GetSubKeyNames() ?? [])
            {
                using var key = root!.OpenSubKey(name);
                if (key?.GetValue("IsPromoted") is int promoted && promoted != 0 && key.GetValue("ExecutablePath") is string path && path.Length > 0)
                    result.Add(ExpandFolder(path));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Warn("tray: Windows' choices not read: " + e.Message);
        }
        return result;
    }

    /// <summary>"{known folder id}\app.exe" to a path.</summary>
    private static string ExpandFolder(string path)
    {
        int end = path.IndexOf('}');
        if (!path.StartsWith('{') || end < 0 || !Guid.TryParse(path[..(end + 1)], out var id)) return path;
        if (SHGetKnownFolderPath(ref id, 0, 0, out nint text) != 0) return path;
        try { return Marshal.PtrToStringUni(text) + path[(end + 1)..]; }
        finally { Marshal.FreeCoTaskMem(text); }
    }

    // ---------------------------------------------------------------- Win32

    private delegate nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASS
    {
        public uint style;
        public WndProc lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public nint hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public nint hwnd; public uint message; public nint wParam, lParam; public uint time; public POINT pt; }

    [StructLayout(LayoutKind.Sequential)]
    private struct COPYDATASTRUCT { public nint dwData; public int cbData; public nint lpData; }

    [DllImport("user32.dll", EntryPoint = "RegisterClassW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClass(ref WNDCLASS c);

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")] private static extern nint DefWindowProc(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "GetMessageW")] private static extern int GetMessage(out MSG msg, nint hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")] private static extern nint DispatchMessage(ref MSG msg);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "GetPropW", CharSet = CharSet.Unicode)] private static extern nint GetProp(nint hwnd, string name);
    [DllImport("user32.dll", EntryPoint = "SetPropW", CharSet = CharSet.Unicode)] private static extern bool SetProp(nint hwnd, string name, nint value);
    [DllImport("user32.dll", EntryPoint = "RemovePropW", CharSet = CharSet.Unicode)] private static extern nint RemoveProp(nint hwnd, string name);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] private static extern nint SetTimer(nint hwnd, nint id, uint ms, nint proc);
    [DllImport("user32.dll")] private static extern bool KillTimer(nint hwnd, nint id);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetDoubleClickTime();
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint pid);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendMessageTimeout(nint hwnd, uint msg, nint wParam, nint lParam, uint flags, uint ms, out nint result);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
    [DllImport("kernel32.dll")] private static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(nint process, int flags, StringBuilder name, ref int size);
    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, nint token, out nint path);
}
