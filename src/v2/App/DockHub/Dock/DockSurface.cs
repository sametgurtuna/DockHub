using DockHub.Core.Settings;

namespace DockHub.Dock;

/// <summary>
/// The layout settings one dock window follows. The dock reads them from config.json's own names; the top bar has its
/// own ("topBar": edge, size, layout, auto-hide) and is always as wide as its edge with its widgets from the start, as
/// in 1.x. The glass, the theme, the tint and the edge margin are shared.
/// </summary>
internal sealed class DockSurface(SharedConfig shared, DockRole role)
{
    public DockRole Role => role;

    public bool IsBar => role == DockRole.Bar;

    public DockEdge Edge => IsBar ? TopBarSettings.EdgeFor(shared.TopBar.Edge, shared.Edge) : shared.Edge;

    public DockSize Size => IsBar ? shared.TopBar.Size : shared.Size;

    public DockLayout Layout => IsBar ? shared.TopBar.Layout : shared.Layout;

    public bool AutoHide => IsBar ? shared.TopBar.AutoHide : shared.AutoHide;

    public DockWidthMode WidthMode => IsBar ? DockWidthMode.Full : shared.WidthMode;

    public DockAlignment Alignment => IsBar ? DockAlignment.Start : shared.Alignment;

    /// <summary>Widgets and the clock don't grow; neither does the bar.</summary>
    public double Magnification => IsBar ? 0 : shared.Magnification;

    public bool ShowStartButton => !IsBar && shared.ShowStartButton;

    /// <summary>
    /// What a change of a setting means to this window, as the dock's own name (null: nothing). The bar's own
    /// settings come as "topBar.edge" and so on; the dock's edge moves the bar too when they meet.
    /// </summary>
    public string? Concerns(string name)
    {
        if (!IsBar) return name.StartsWith("topBar.", StringComparison.Ordinal) ? null : name;
        return name switch
        {
            "topBar.edge" or "edge" => "edge",
            "topBar.size" => "size",
            "topBar.layout" => "layout",
            "topBar.autoHide" => "autoHide",
            "topBar.showClock" or "hideControlCenterButton" or "timeFormat" => "items",
            "size" or "layout" or "autoHide" or "widthMode" or "alignment" or "magnification" or "showRunningApps" or "hotkeys"
                or "winNumberHotkeys" or "runningIndicator" or "showStartButton" or "taskbarMode" => null,
            _ when name.StartsWith("topBar.", StringComparison.Ordinal) => null,
            _ => name,
        };
    }
}
