using DockHub.Core.Settings;

namespace DockHub.Core.Motion;

/// <summary>A rectangle: left, top, width, height.</summary>
public readonly record struct Box(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;

    public bool Contains(double x, double y) => x >= X && x < Right && y >= Y && y < Bottom;

    public Box Offset(double dx, double dy) => this with { X = X + dx, Y = Y + dy };

    public Box Scaled(double factor) => new(X * factor, Y * factor, Width * factor, Height * factor);
}

/// <summary>
/// The dock along any screen edge, worked out once. The dock thinks in two directions: along the bar ("main") and out
/// from the screen edge ("cross"). Its window's anchor is the middle of the window's side on the screen edge; places
/// are given relative to it, main growing right (or down), cross growing away from the edge.
/// </summary>
public static class DockGeometry
{
    public static bool IsVertical(DockEdge edge) => edge is DockEdge.Left or DockEdge.Right;

    /// <summary>A box <paramref name="length"/> long from <paramref name="main"/>, and <paramref name="depth"/> deep from <paramref name="cross"/>, relative to the anchor.</summary>
    public static Box Place(DockEdge edge, double main, double length, double cross, double depth) => edge switch
    {
        DockEdge.Top => new Box(main, cross, length, depth),
        DockEdge.Left => new Box(cross, main, depth, length),
        DockEdge.Right => new Box(-(cross + depth), main, depth, length),
        _ => new Box(main, -(cross + depth), length, depth),
    };

    /// <summary>Where an item grows from, as a share of its box: the middle of its side facing the screen edge.</summary>
    public static (double X, double Y) GrowOrigin(DockEdge edge) => edge switch
    {
        DockEdge.Top => (0.5, 0),
        DockEdge.Left => (0, 0.5),
        DockEdge.Right => (1, 0.5),
        _ => (0.5, 1),
    };

    /// <summary>The anchor in the window's own coordinates.</summary>
    public static (double X, double Y) Anchor(DockEdge edge, double windowWidth, double windowHeight) => edge switch
    {
        DockEdge.Top => (windowWidth / 2, 0),
        DockEdge.Left => (0, windowHeight / 2),
        DockEdge.Right => (windowWidth, windowHeight / 2),
        _ => (windowWidth / 2, windowHeight),
    };

    /// <summary>The coordinate along the bar of a point in the window (for the pointer).</summary>
    public static double MainOf(DockEdge edge, double x, double y, double windowWidth, double windowHeight)
    {
        var (ax, ay) = Anchor(edge, windowWidth, windowHeight);
        return IsVertical(edge) ? y - ay : x - ax;
    }

    /// <summary>How long the display is along the edge.</summary>
    public static double MainLength(DockEdge edge, Box display) => IsVertical(edge) ? display.Height : display.Width;

    /// <summary>
    /// The part of the display a dock on <paramref name="edge"/> may span when another bar holds the strip
    /// <paramref name="strip"/> on <paramref name="other"/>, across the dock's ends (the top bar above a dock on a
    /// side, as on a Mac): the display without that strip. A bar on the same axis leaves the display whole.
    /// </summary>
    public static Box Beside(Box display, DockEdge edge, DockEdge other, Box strip)
    {
        if (IsVertical(edge) == IsVertical(other) || strip.Width <= 0 || strip.Height <= 0) return display;
        double left = display.X, top = display.Y, right = display.Right, bottom = display.Bottom;
        switch (other)
        {
            case DockEdge.Top: top = Math.Clamp(strip.Bottom, top, bottom); break;
            case DockEdge.Bottom: bottom = Math.Clamp(strip.Y, top, bottom); break;
            case DockEdge.Left: left = Math.Clamp(strip.Right, left, right); break;
            default: right = Math.Clamp(strip.X, left, right); break;
        }
        return new Box(left, top, right - left, bottom - top);
    }

    /// <summary>
    /// The window: <paramref name="length"/> along the edge, centered on the display, and <paramref name="depth"/> deep
    /// starting <paramref name="gap"/> away from <paramref name="edgeLine"/> (the screen edge, or the inner side of
    /// whatever already sits there, such as the taskbar). All in physical pixels.
    /// </summary>
    public static Box Window(DockEdge edge, Box display, double edgeLine, double gap, double length, double depth)
    {
        length = Math.Min(length, MainLength(edge, display));
        return edge switch
        {
            DockEdge.Top => new Box(display.X + Math.Round((display.Width - length) / 2), edgeLine + gap, length, depth),
            DockEdge.Left => new Box(edgeLine + gap, display.Y + Math.Round((display.Height - length) / 2), depth, length),
            DockEdge.Right => new Box(edgeLine - gap - depth, display.Y + Math.Round((display.Height - length) / 2), depth, length),
            _ => new Box(display.X + Math.Round((display.Width - length) / 2), edgeLine - gap - depth, length, depth),
        };
    }

    /// <summary>The line the dock stands on: the display's edge on that side, or the work area's (above a taskbar).</summary>
    public static double EdgeLine(DockEdge edge, Box area) => edge switch
    {
        DockEdge.Top => area.Y,
        DockEdge.Left => area.X,
        DockEdge.Right => area.Right,
        _ => area.Bottom,
    };

    /// <summary>
    /// How much longer the bar gets at most while icons grow: every icon within reach grows, by less the further it
    /// is. An upper bound, used to leave room beside the bar.
    /// </summary>
    public static double MaxGrowth(double icon, double amount) => amount <= 0 ? 0 : Math.Ceiling(icon * amount * (DockMath.Reach + 0.2));
}
