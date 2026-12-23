using System.Runtime.InteropServices;
using DockHub.Platform;

namespace DockHub.Diagnostics;

/// <summary>A notification area icon as any app makes one, for the measurement: it notes the clicks it is told about.</summary>
internal sealed class TestTrayIcon : IDisposable
{
    private const uint Callback = Win32.WM_APP + 40;
    private readonly nint _hwnd;
    private readonly Win32.SubclassProc _proc;

    public TestTrayIcon(string tip)
    {
        _proc = OnMessage;
        _hwnd = CreateWindowEx(0, "Static", "", 0, 0, 0, 0, 0, 0, 0, 0, 0);
        Win32.SetWindowSubclass(_hwnd, _proc, 1, 0);
        var data = Data();
        data.uFlags = 7;
        data.uCallbackMessage = Callback;
        data.hIcon = LoadIcon(0, 32516 /* information */);
        data.szTip = tip;
        Added = Shell_NotifyIcon(0, ref data);
    }

    public bool Added { get; }
    public List<uint> Heard { get; } = [];

    /// <summary>Where Windows says the icon is.</summary>
    public string Place()
    {
        var id = new Identifier { cbSize = Marshal.SizeOf<Identifier>(), hWnd = _hwnd, uID = 7 };
        return Shell_NotifyIconGetRect(ref id, out var r) == 0 ? r.ToString() : "unknown";
    }

    public void Dispose()
    {
        var data = Data();
        Shell_NotifyIcon(2, ref data);
        Win32.RemoveWindowSubclass(_hwnd, _proc, 1);
        DestroyWindow(_hwnd);
    }

    private NotifyIconData Data() => new() { cbSize = Marshal.SizeOf<NotifyIconData>(), hWnd = _hwnd, uID = 7, szTip = "", szInfo = "", szInfoTitle = "" };

    private nint OnMessage(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint data)
    {
        if (msg != Callback) return Win32.DefSubclassProc(hwnd, msg, wParam, lParam);
        Heard.Add((uint)lParam);
        return 0;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int cbSize;
        public nint hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Identifier { public int cbSize; public nint hWnd; public uint uID; public Guid guidItem; }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);
    [DllImport("shell32.dll")] private static extern int Shell_NotifyIconGetRect(ref Identifier id, out Win32.RECT rect);
    [DllImport("user32.dll", EntryPoint = "LoadIconW")] private static extern nint LoadIcon(nint instance, nint name);
    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
}
