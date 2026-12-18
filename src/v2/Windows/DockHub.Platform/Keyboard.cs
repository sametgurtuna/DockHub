using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DockHub.Platform;

/// <summary>Global shortcuts (RegisterHotKey) on one window: WM_HOTKEY carries the id they were registered with.</summary>
public sealed class GlobalHotkeys(nint window) : IDisposable
{
    public const uint WM_HOTKEY = 0x0312;
    private const uint MOD_NOREPEAT = 0x4000;

    private readonly HashSet<int> _ids = [];

    /// <summary>False when another app holds the shortcut already.</summary>
    public bool Register(int id, uint modifiers, uint key)
    {
        Unregister(id);
        if (!RegisterHotKey(window, id, modifiers | MOD_NOREPEAT, key)) return false;
        _ids.Add(id);
        return true;
    }

    public void Unregister(int id)
    {
        if (_ids.Remove(id)) UnregisterHotKey(window, id);
    }

    public void Clear()
    {
        foreach (int id in _ids) UnregisterHotKey(window, id);
        _ids.Clear();
    }

    public void Dispose() => Clear();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(nint window, int id);
}

/// <summary>
/// Win+1..9 and Win+0, as the taskbar has them. Explorer keeps these keys even while its taskbar is hidden, so
/// RegisterHotKey can't have them: a low-level keyboard hook takes them first (1.x does the same, only while the
/// taskbar is hidden). Holding Shift asks for a new window. The hook runs on the thread that made it, which must
/// pump messages (the UI thread).
/// </summary>
public sealed class WinNumberKeys : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
    private const int VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_SHIFT = 0x10;
    private const uint LLKHF_INJECTED = 0x10;

    /// <summary>A key no keyboard has: tapped before Win goes up, so releasing Win doesn't open Start.</summary>
    private const byte VK_UNASSIGNED = 0xE8;

    private readonly Action<int, bool> _pressed;
    private readonly Action<bool>? _winHeld;
    private readonly HookProc _proc;
    private nint _hook;
    private bool _winDown;
    private bool _used;

    /// <param name="pressed">The app's place (0 for Win+1, 9 for Win+0) and whether Shift was down. Called on the hook's thread.</param>
    /// <param name="winHeld">True when Win goes down alone, false when it goes up or another key joins it (the numbers' hint).</param>
    public WinNumberKeys(Action<int, bool> pressed, Action<bool>? winHeld = null)
    {
        _pressed = pressed;
        _winHeld = winHeld;
        _proc = OnKey; // kept alive while hooked
    }

    public bool Enabled => _hook != 0;

    public bool Enable()
    {
        if (_hook != 0) return true;
        using var module = Process.GetCurrentProcess().MainModule;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(module?.ModuleName), 0);
        return _hook != 0;
    }

    public void Disable()
    {
        if (_hook == 0) return;
        UnhookWindowsHookEx(_hook);
        _hook = 0;
        _winDown = false;
    }

    public void Dispose() => Disable();

    private nint OnKey(int code, nint wParam, nint lParam)
    {
        try
        {
            if (code >= 0 && Handle((int)wParam, Marshal.PtrToStructure<KeyInfo>(lParam))) return 1;
        }
        catch (Exception)
        {
            // A hook that throws would lose every key of the session: the key goes on as if not seen.
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    /// <summary>True: the key is taken.</summary>
    private bool Handle(int message, KeyInfo key)
    {
        if ((key.Flags & LLKHF_INJECTED) != 0) return false;
        bool down = message is WM_KEYDOWN or WM_SYSKEYDOWN;
        bool up = message is WM_KEYUP or WM_SYSKEYUP;
        if (key.VirtualKey is VK_LWIN or VK_RWIN)
        {
            if (down && !_winDown)
            {
                _winDown = true;
                _used = false;
                _winHeld?.Invoke(true);
            }
            else if (up)
            {
                _winDown = false;
                _winHeld?.Invoke(false);
                if (_used) TapUnassigned();
                _used = false;
            }
            return false;
        }
        if (_winDown && down && key.VirtualKey is < 0x30 or > 0x39) _winHeld?.Invoke(false); // Win+E, Win+Tab...
        if (!_winDown || !down || key.VirtualKey is < 0x30 or > 0x39) return false;
        int place = key.VirtualKey == 0x30 ? 9 : (int)key.VirtualKey - 0x31;
        _used = true;
        _pressed(place, (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0);
        return true;
    }

    private static void TapUnassigned()
    {
        Win32.keybd_event(VK_UNASSIGNED, 0, 0, 0);
        Win32.keybd_event(VK_UNASSIGNED, 0, Win32.KEYEVENTF_KEYUP, 0);
    }

    private delegate nint HookProc(int code, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyInfo
    {
        public uint VirtualKey;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int kind, HookProc proc, nint module, uint thread);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? name);
}
