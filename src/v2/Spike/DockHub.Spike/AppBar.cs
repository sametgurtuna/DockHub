using Windows.Graphics;

namespace DockHub.Spike;

/// <summary>
/// Reserves a strip at the bottom of the screen like the taskbar does (SHAppBarMessage), so maximized windows end
/// above the dock. Windows places it above the real taskbar when that is at the bottom too.
/// </summary>
internal sealed class AppBar
{
    public const uint CallbackMessage = Native.WM_APP + 1;

    private nint _hwnd;

    public bool Registered { get; private set; }
    public Native.RECT Rect { get; private set; }

    public void Register(nint hwnd)
    {
        if (Registered) return;
        _hwnd = hwnd;
        var data = Data();
        data.uCallbackMessage = CallbackMessage;
        Registered = Native.SHAppBarMessage(Native.ABM_NEW, ref data) != 0;
        Log.Write("appbar " + (Registered ? "registered" : "refused"));
    }

    /// <summary>Asks for a strip of the given height (physical pixels) at the bottom of the display; returns what Windows gave.</summary>
    public Native.RECT SetPosition(RectInt32 display, int height)
    {
        var data = Data();
        data.uEdge = Native.ABE_BOTTOM;
        data.rc = new Native.RECT { Left = display.X, Right = display.X + display.Width, Bottom = display.Y + display.Height, Top = display.Y + display.Height - height };
        Native.SHAppBarMessage(Native.ABM_QUERYPOS, ref data);
        data.rc.Top = data.rc.Bottom - height;
        Native.SHAppBarMessage(Native.ABM_SETPOS, ref data);
        Rect = data.rc;
        return data.rc;
    }

    public void Remove()
    {
        if (!Registered) return;
        var data = Data();
        Native.SHAppBarMessage(Native.ABM_REMOVE, ref data);
        Registered = false;
        Log.Write("appbar removed");
    }

    private Native.APPBARDATA Data() => new() { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.APPBARDATA>(), hWnd = _hwnd };
}
