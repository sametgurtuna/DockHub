using DockHub.Core.Settings;

namespace DockHub.Dock;

/// <summary>
/// The layout settings one dock window follows. The dock reads them from config.json's own names; the top bar has its
/// own ("topBar": edge, size, layout, auto-hide) and is always as wide as its edge with its widgets from the start, as
/// in 1.x. The theme, the tint and the edge margin are shared; the glass too, unless the bar has its own (1.x's
/// "topBar.backdrop").
/// </summary>
internal sealed class DockSurface(SharedConfig shared, DockRole role)
{
    public DockRole Role => role;

    public bool IsBar => role == DockRole.Bar;

    public DockEdge Edge => IsBar ? TopBarSettings.EdgeFor(shared.TopBar.Edge, shared.Edge) : shared.Edge;

    public DockSize Size => IsBar ? shared.TopBar.Size : shared.Size;

    public DockLayout Layout => IsBar ? shared.TopBar.Layout : shared.Layout;

    /// <summary>Focus mode hides the dock while it is on ("focusHideDock").</summary>
    public bool FocusHides { get; set; }

    public bool AutoHide => (IsBar ? shared.TopBar.AutoHide : shared.AutoHide) || FocusHides;

    public DockWidthMode WidthMode => IsBar ? DockWidthMode.Full : shared.WidthMode;

    public DockAlignment Alignment => IsBar ? DockAlignment.Start : shared.Alignment;

    /// <summary>Widgets and the clock don't grow; neither does the bar.</summary>
    public double Magnification => IsBar ? 0 : shared.Magnification;

    public bool ShowStartButton => !IsBar && shared.ShowStartButton;

    /// <summary>The dock's glass, or the bar's own. A glass asked for on the command line (--glass) is used by both.</summary>
    public GlassKind GlassOf(GlassKind dockGlass, bool forced) =>
        IsBar && !forced && shared.TopBar.Backdrop is { } own ? Migration1x.GlassFor(own) : dockGlass;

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
            "topBar.backdrop" => "glass",
            "topBar.showClock" or "hideControlCenterButton" or "timeFormat" => "items",
            "size" or "layout" or "autoHide" or "widthMode" or "alignment" or "magnification" or "showRunningApps" or "hotkeys"
                or "winNumberHotkeys" or "runningIndicator" or "showStartButton" or "taskbarMode" => null,
            _ when name.StartsWith("topBar.", StringComparison.Ordinal) => null,
            _ => name,
        };
    }
}
