using System.Runtime.InteropServices;
using DockHub.Core.Diagnostics;

namespace DockHub.Platform;

/// <summary>
/// Picks the color of one pixel for a launcher plugin: a swatch follows the pointer, a click picks, Esc or a right-click
/// cancels. The click goes to nothing else, and only the pixel under the pointer is read. Runs on a thread of its own
/// while it is open (its mouse and keyboard hooks need a message loop); nothing is hooked otherwise.
/// </summary>
public static class ColorPick
{
    private const int Width = 124, Height = 36, Offset = 18;
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(2);
    private static readonly Lock Gate = new();
    private static Task<string?>? s_open;

    public static Task<string?> PickAsync()
    {
        lock (Gate)
        {
            if (s_open is { IsCompleted: false }) return s_open;
            var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try { done.TrySetResult(new Session().Run()); }
                catch (Exception e)
                {
                    Log.Warn("color picker: " + e.Message);
                    done.TrySetResult(null);
                }
            })
            { IsBackground = true, Name = "DockHub.ColorPick" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return s_open = done.Task;
        }
    }

    /// <summary>The color at a point of the screen as #RRGGBB.</summary>
    public static string At(int x, int y)
    {
        nint screen = Win32.GetDC(0);
        try
        {
            uint bgr = screen == 0 ? 0 : GetPixel(screen, x, y);
            if (bgr == 0xFFFFFFFF) bgr = 0;
            return $"#{bgr & 0xFF:X2}{(bgr >> 8) & 0xFF:X2}{(bgr >> 16) & 0xFF:X2}";
        }
        finally
        {
            if (screen != 0) ReleaseDC(0, screen);
        }
    }

    private sealed class Session
    {
        private readonly HookProc _mouseProc, _keyProc;
        private nint _hwnd, _mouse, _keys, _font;
        private string? _result;
        private string _color = "#000000";

        public Session()
        {
            _mouseProc = OnMouse; // kept alive while hooked
            _keyProc = OnKey;
        }

        public string? Run()
        {
            // A plain static control drawn by us: no window class of our own to register or leave behind.
            _hwnd = CreateWindowEx(WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_LAYERED, "Static", "DockHub color picker", WS_POPUP,
                0, 0, Width, Height, 0, 0, 0, 0);
            if (_hwnd == 0) return null;
            SetLayeredWindowAttributes(_hwnd, 0, 255, LWA_ALPHA);
            _font = CreateFont(-16, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 5, 0, "Consolas");
            nint module = GetModuleHandle(null);
            _mouse = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, module, 0);
            _keys = SetWindowsHookEx(WH_KEYBOARD_LL, _keyProc, module, 0);
            if (_mouse == 0) { Close(); return null; }
            SetTimer(0, 0, 40, 0);
            var started = DateTime.UtcNow;
            ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
            Follow();
            while (GetMessage(out var msg, 0, 0, 0) > 0)
            {
                if (msg.message == WM_TIMER)
                {
                    if (DateTime.UtcNow - started > Longest) break;
                    Follow();
                }
                else DispatchMessage(ref msg);
            }
            Close();
            return _result;
        }

        private void Close()
        {
            if (_mouse != 0) UnhookWindowsHookEx(_mouse);
            if (_keys != 0) UnhookWindowsHookEx(_keys);
            if (_hwnd != 0) DestroyWindow(_hwnd);
            if (_font != 0) DeleteObject(_font);
            _mouse = _keys = _hwnd = _font = 0;
        }

        private void Follow()
        {
            if (!Win32.GetCursorPos(out var at)) return;
            _color = At(at.X, at.Y);
            var screen = Displays.At(at.X, at.Y)?.Bounds;
            int x = at.X + Offset, y = at.Y + Offset;
            if (screen is { } b)
            {
                if (x + Width > b.Right) x = at.X - Offset - Width;
                if (y + Height > b.Bottom) y = at.Y - Offset - Height;
            }
            Win32.SetWindowPos(_hwnd, -1, x, y, Width, Height, SWP_NOACTIVATE);
            Draw();
        }

        private void Draw()
        {
            nint dc = Win32.GetDC(_hwnd);
            if (dc == 0) return;
            uint r = Convert.ToUInt32(_color[1..3], 16), g = Convert.ToUInt32(_color[3..5], 16), b = Convert.ToUInt32(_color[5..7], 16);
            var all = new RectInt { Right = Width, Bottom = Height };
            var inside = new RectInt { Left = 2, Top = 2, Right = Width - 2, Bottom = Height - 2 };
            nint rim = CreateSolidBrush(0xFFFFFF), fill = CreateSolidBrush(r | g << 8 | b << 16), before = SelectObject(dc, _font);
            FillRect(dc, ref all, rim);
            FillRect(dc, ref inside, fill);
            SetBkMode(dc, 1);
            SetTextColor(dc, r * 0.3 + g * 0.59 + b * 0.11 > 140 ? 0u : 0xFFFFFFu);
            DrawText(dc, _color, -1, ref inside, 0x25 /* center, middle, one line */);
            SelectObject(dc, before);
            DeleteObject(rim);
            DeleteObject(fill);
            ReleaseDC(_hwnd, dc);
        }

        private nint OnMouse(int code, nint wParam, nint lParam)
        {
            if (code >= 0)
                switch ((int)wParam)
                {
                    case WM_LBUTTONDOWN:
                        var at = Marshal.PtrToStructure<Win32.POINT>(lParam);
                        _result = At(at.X, at.Y);
                        return 1;
                    case WM_RBUTTONDOWN:
                        _result = null;
                        return 1;
                    // The release is taken too, so nothing under the pointer sees half a click.
                    case WM_LBUTTONUP or WM_RBUTTONUP:
                        PostQuitMessage(0);
                        return 1;
                }
            return CallNextHookEx(0, code, wParam, lParam);
        }

        private nint OnKey(int code, nint wParam, nint lParam)
        {
            if (code >= 0 && Marshal.ReadInt32(lParam) == VK_ESCAPE)
            {
                _result = null;
                PostQuitMessage(0);
                return 1;
            }
            return CallNextHookEx(0, code, wParam, lParam);
        }
    }

    private const uint WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000, WS_POPUP = 0x80000000;
    private const uint LWA_ALPHA = 2, SWP_NOACTIVATE = 0x10, WM_TIMER = 0x113;
    private const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14, SW_SHOWNOACTIVATE = 4, VK_ESCAPE = 0x1B;
    private const int WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_RBUTTONDOWN = 0x204, WM_RBUTTONUP = 0x205;

    private delegate nint HookProc(int code, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RectInt { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public nint hwnd; public uint message; public nint wParam, lParam; public uint time; public int x, y; public uint extra; }

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int how);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMessageW")] private static extern int GetMessage(out MSG msg, nint hwnd, uint min, uint max);
    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")] private static extern nint DispatchMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] private static extern nint SetTimer(nint hwnd, nint id, uint ms, nint proc);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookEx(int kind, HookProc proc, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("user32.dll")] private static extern int FillRect(nint dc, ref RectInt rect, nint brush);
    [DllImport("user32.dll", EntryPoint = "DrawTextW", CharSet = CharSet.Unicode)] private static extern int DrawText(nint dc, string text, int length, ref RectInt rect, uint format);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint dc, int x, int y);
    [DllImport("gdi32.dll")] private static extern nint CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint thing);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint thing);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(nint dc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(nint dc, uint color);
    [DllImport("gdi32.dll", EntryPoint = "CreateFontW", CharSet = CharSet.Unicode)]
    private static extern nint CreateFont(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strikeOut, uint charSet, uint outPrecision, uint clip, uint quality, uint pitch, string face);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
}
