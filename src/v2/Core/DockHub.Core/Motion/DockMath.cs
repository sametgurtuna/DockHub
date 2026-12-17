namespace DockHub.Core.Motion;

/// <summary>Where the dock's items go and how big they get. Pure math, shared by the dock and its tests.</summary>
public static class DockMath
{
    /// <summary>How far from the pointer an icon still grows, in icon widths.</summary>
    public const double Reach = 2.6;

    /// <summary>
    /// How big an item is with the pointer <paramref name="distance"/> DIP from its center: 1 + amount at the center,
    /// easing to 1 at <see cref="Reach"/> icon widths, on a cosine so the curve has no corners.
    /// </summary>
    public static double Magnify(double distance, double iconSize, double amount)
    {
        if (amount <= 0 || iconSize <= 0) return 1;
        double t = Math.Clamp(Math.Abs(distance) / (iconSize * Reach), 0, 1);
        return 1 + amount * (Math.Cos(Math.PI * t) + 1) / 2;
    }

    /// <summary>
    /// Lays the items out left to right: each takes its width times its scale, with a gap between them and padding
    /// at both ends. Returns each item's left edge and the bar's width. Grown items push their neighbors aside.
    /// </summary>
    public static (double[] Left, double Width) Arrange(IReadOnlyList<double> widths, IReadOnlyList<double> scales, double gap, double padding)
    {
        var left = new double[widths.Count];
        double x = padding;
        for (int i = 0; i < widths.Count; i++)
        {
            if (i > 0) x += gap;
            left[i] = x;
            x += widths[i] * (i < scales.Count ? scales[i] : 1);
        }
        return (left, x + padding);
    }

    /// <summary>The index of the item under x (in the bar's coordinates), or -1 when x falls in a gap or outside.</summary>
    public static int HitTest(IReadOnlyList<double> left, IReadOnlyList<double> widths, IReadOnlyList<double> scales, double x)
    {
        for (int i = 0; i < left.Count; i++)
        {
            double width = widths[i] * (i < scales.Count ? scales[i] : 1);
            if (x >= left[i] && x < left[i] + width) return i;
        }
        return -1;
    }
}
