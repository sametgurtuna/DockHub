namespace DockHub.Core.Desktop;

/// <summary>The size of a widget on the desktop. Natural: as on the dock (configs from before 1.5).</summary>
public enum DesktopSize { Natural, Small, Medium, Large }

/// <summary>
/// Desktop widget sizes on a cell grid, the way macOS lays out its widgets: small 2x2 cells, medium 4x2, large 4x4.
/// Every size is a multiple of the desktop's 16 DIP snap grid, so sized widgets line up with each other.
/// </summary>
public static class DesktopCells
{
    public const double Cell = 72;
    public const double Gap = DesktopLayout.Grid;

    /// <summary>How far a dock-sized widget is scaled up to fill a small or medium card.</summary>
    public const double MaxScale = 2.2;

    public static (double Width, double Height) SizeOf(DesktopSize size) => size switch
    {
        DesktopSize.Small => (Span(2), Span(2)),
        DesktopSize.Medium => (Span(4), Span(2)),
        DesktopSize.Large => (Span(4), Span(4)),
        _ => (double.NaN, double.NaN),
    };

    private static double Span(int cells) => cells * Cell + (cells - 1) * Gap;

    /// <summary>The size a corner drag to this width and height means: the closest one, Large only if offered.</summary>
    public static DesktopSize Nearest(double width, double height, bool largeOffered)
    {
        var sizes = largeOffered ? new[] { DesktopSize.Small, DesktopSize.Medium, DesktopSize.Large } : new[] { DesktopSize.Small, DesktopSize.Medium };
        return sizes.MinBy(size =>
        {
            var (w, h) = SizeOf(size);
            return (w - width) * (w - width) + (h - height) * (h - height);
        });
    }

    public static DesktopSize Parse(string? value) => value?.ToLowerInvariant() switch
    {
        "small" => DesktopSize.Small,
        "medium" => DesktopSize.Medium,
        "large" => DesktopSize.Large,
        _ => DesktopSize.Natural,
    };

    public static string? Format(DesktopSize size) => size == DesktopSize.Natural ? null : size.ToString().ToLowerInvariant();

    /// <summary>
    /// The scale that fits content of this size into the area: as large as fits, at most <paramref name="maxScale"/>,
    /// and shrunk when the content is bigger than the area.
    /// </summary>
    public static double Fit(double contentWidth, double contentHeight, double areaWidth, double areaHeight, double maxScale = MaxScale)
    {
        if (contentWidth <= 0 || contentHeight <= 0 || areaWidth <= 0 || areaHeight <= 0) return 1;
        return Math.Min(maxScale, Math.Min(areaWidth / contentWidth, areaHeight / contentHeight));
    }
}
