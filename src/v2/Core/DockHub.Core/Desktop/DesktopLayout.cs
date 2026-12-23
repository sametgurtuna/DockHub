namespace DockHub.Core.Desktop;

/// <summary>
/// Where widgets go on the desktop: anywhere (since 1.5.1 there is no grid), lined up with the others when dragged near
/// them, never over another widget or a desktop icon, and the first free spot for a new one.
/// </summary>
public static class DesktopLayout
{
    /// <summary>The step of the search for a free spot, and the gap between cards (DIP).</summary>
    public const double Grid = 16;

    /// <summary>How close (DIP) an edge has to come to another to line up with it.</summary>
    public const double SnapDistance = 6;

    /// <summary>Space kept free along the edges of the work area (DIP).</summary>
    public const double Margin = 24;

    public static double Snap(double value) => Math.Round(value / Grid) * Grid;

    /// <summary>A widget's top left corner kept wholly inside the area (as far as it fits).</summary>
    public static (double X, double Y) Clamp(double x, double y, double width, double height, double areaWidth, double areaHeight)
    {
        x = Math.Max(0, Math.Min(x, areaWidth - width));
        y = Math.Max(0, Math.Min(y, areaHeight - height));
        return (x, y);
    }

    /// <summary>
    /// The first free spot for a widget of this size: down columns from the top right corner, the way widgets line up
    /// on macOS, each column as wide as the widget; the top right corner when nothing is free.
    /// </summary>
    public static (double X, double Y) FirstFree(double width, double height, double areaWidth, double areaHeight,
        IReadOnlyList<(double X, double Y, double W, double H)> taken)
    {
        double step = Grid;
        for (double x = Snap(areaWidth - Margin - width); x >= Margin - 0.01; x -= Snap(width + Grid))
        {
            for (double y = Margin; y + height <= areaHeight - Margin + 0.01; y += step)
            {
                bool free = taken.All(t => x + width + Grid / 2 <= t.X || t.X + t.W + Grid / 2 <= x || y + height + Grid / 2 <= t.Y || t.Y + t.H + Grid / 2 <= y);
                if (free) return (x, y);
            }
        }
        return (Math.Max(0, Snap(areaWidth - Margin - width)), Margin);
    }

    /// <summary>
    /// The free spot closest to where a widget was dropped: the drop itself when nothing is in the way (a desktop icon),
    /// otherwise the nearest grid position that is free; the drop when no spot is.
    /// </summary>
    public static (double X, double Y) NearestFree(double x, double y, double width, double height, double areaWidth, double areaHeight,
        IReadOnlyList<(double X, double Y, double W, double H)> taken)
    {
        bool Free(double cx, double cy) => taken.All(t => cx + width <= t.X || t.X + t.W <= cx || cy + height <= t.Y || t.Y + t.H <= cy);
        if (Free(x, y)) return (x, y);
        (double X, double Y)? best = null;
        double bestDistance = double.MaxValue;
        for (double cy = 0; cy + height <= areaHeight + 0.01; cy += Grid)
        {
            for (double cx = 0; cx + width <= areaWidth + 0.01; cx += Grid)
            {
                double d = (cx - x) * (cx - x) + (cy - y) * (cy - y);
                if (d >= bestDistance || !Free(cx, cy)) continue;
                best = (cx, cy);
                bestDistance = d;
            }
        }
        return best ?? (x, y);
    }

    /// <summary>
    /// Lines a dragged card up with the others and with the middle of the area: an edge (or the middle) that comes
    /// within <see cref="SnapDistance"/> of another card's edge (or middle) moves onto it. Returns the new corner and
    /// the guides to draw (a vertical line at <c>GuideX</c>, a horizontal one at <c>GuideY</c>), or null where nothing lines up.
    /// </summary>
    public static Alignment Align(double x, double y, double width, double height, double areaWidth, double areaHeight,
        IReadOnlyList<(double X, double Y, double W, double H)> others)
    {
        var xs = new List<double> { areaWidth / 2 };
        var ys = new List<double> { areaHeight / 2 };
        foreach (var o in others)
        {
            xs.Add(o.X);
            xs.Add(o.X + o.W);
            xs.Add(o.X + o.W / 2);
            ys.Add(o.Y);
            ys.Add(o.Y + o.H);
            ys.Add(o.Y + o.H / 2);
        }
        var (nx, gx) = Closest(x, width, xs);
        var (ny, gy) = Closest(y, height, ys);
        return new Alignment(nx, ny, gx, gy);
    }

    /// <summary>The nearest line within reach of the card's start, end or middle: the moved start and the line.</summary>
    private static (double Start, double? Line) Closest(double start, double size, List<double> lines)
    {
        double best = SnapDistance + 0.001;
        (double, double?) result = (start, null);
        foreach (double line in lines)
        {
            foreach (double offset in new[] { 0, size, size / 2 })
            {
                double distance = Math.Abs(start + offset - line);
                if (distance >= best) continue;
                best = distance;
                result = (line - offset, line);
            }
        }
        return result;
    }

    /// <summary>A card moved one step by the keyboard: 1 DIP, 10 with Shift; kept inside the area.</summary>
    public static (double X, double Y) Nudge(double x, double y, int dx, int dy, bool large, double width, double height, double areaWidth, double areaHeight)
    {
        double step = large ? 10 : 1;
        return Clamp(x + dx * step, y + dy * step, width, height, areaWidth, areaHeight);
    }
}

/// <summary>Where a dragged card lines up (see <see cref="DesktopLayout.Align"/>).</summary>
public readonly record struct Alignment(double X, double Y, double? GuideX, double? GuideY);
