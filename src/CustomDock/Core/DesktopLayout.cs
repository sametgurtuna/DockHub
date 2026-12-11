namespace CustomDock.Core;

/// <summary>Where widgets go on the desktop: an invisible grid they snap to, and the first free spot for a new one.</summary>
public static class DesktopLayout
{
    /// <summary>Widgets snap to this grid (DIP).</summary>
    public const double Grid = 16;

    /// <summary>Space kept free along the edges of the work area (DIP).</summary>
    public const double Margin = 24;

    public static double Snap(double value) => Math.Round(value / Grid) * Grid;

    /// <summary>
    /// A widget's top left corner snapped to the grid and kept wholly inside the area (as far as it fits).
    /// </summary>
    public static (double X, double Y) Clamp(double x, double y, double width, double height, double areaWidth, double areaHeight)
    {
        x = Snap(x);
        y = Snap(y);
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
}
