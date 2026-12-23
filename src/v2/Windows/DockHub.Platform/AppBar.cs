using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;
using static DockHub.Platform.Win32;

namespace DockHub.Platform;

/// <summary>
/// Reserves a strip along a screen edge as the taskbar does (SHAppBarMessage), so maximized windows end where the
/// dock begins. Windows stacks it next to the real taskbar when that is on the same edge. Always removed on exit:
/// the owner calls <see cref="Remove"/> from every way out, and Windows drops it when the window is destroyed.
/// </summary>
public sealed class AppBar
{
    public const uint CallbackMessage = WM_APP + 1;

    private nint _hwnd;

    public bool Registered { get; private set; }

    /// <summary>The strip Windows gave, in physical pixels.</summary>
    public RECT Rect { get; private set; }

    public void Register(nint hwnd)
    {
        if (Registered) return;
        _hwnd = hwnd;
        var data = AppBarData(hwnd);
        data.uCallbackMessage = CallbackMessage;
        Registered = SHAppBarMessage(ABM_NEW, ref data) != 0;
        Log.Info("appbar " + (Registered ? "registered" : "refused"));
    }

    /// <summary>Asks for a strip <paramref name="thickness"/> physical pixels deep along an edge of the display; returns what Windows gave.</summary>
    public RECT SetPosition(RECT display, DockEdge edge, int thickness)
    {
        var data = AppBarData(_hwnd);
        data.uEdge = edge switch { DockEdge.Top => ABE_TOP, DockEdge.Left => ABE_LEFT, DockEdge.Right => ABE_RIGHT, _ => ABE_BOTTOM };
        data.rc = display;
        switch (edge)
        {
            case DockEdge.Top: data.rc.Bottom = display.Top + thickness; break;
            case DockEdge.Left: data.rc.Right = display.Left + thickness; break;
            case DockEdge.Right: data.rc.Left = display.Right - thickness; break;
            default: data.rc.Top = display.Bottom - thickness; break;
        }
        SHAppBarMessage(ABM_QUERYPOS, ref data);
        // Windows may move the strip (past the taskbar); its depth stays ours.
        switch (edge)
        {
            case DockEdge.Top: data.rc.Bottom = data.rc.Top + thickness; break;
            case DockEdge.Left: data.rc.Right = data.rc.Left + thickness; break;
            case DockEdge.Right: data.rc.Left = data.rc.Right - thickness; break;
            default: data.rc.Top = data.rc.Bottom - thickness; break;
        }
        SHAppBarMessage(ABM_SETPOS, ref data);
        Rect = data.rc;
        Log.Info($"appbar strip {data.rc.Left},{data.rc.Top} to {data.rc.Right},{data.rc.Bottom}");
        return data.rc;
    }

    public void Remove()
    {
        if (!Registered) return;
        var data = AppBarData(_hwnd);
        SHAppBarMessage(ABM_REMOVE, ref data);
        Registered = false;
        Log.Info("appbar removed");
    }
}
