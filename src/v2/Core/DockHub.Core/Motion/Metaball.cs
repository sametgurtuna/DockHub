namespace DockHub.Core.Motion;

/// <summary>
/// The neck that joins two circles of liquid when they are close, as drops of water pull together: two curves from one
/// circle to the other, which with both circles make one gooey shape.
/// </summary>
public static class Metaball
{
    public readonly record struct Point2(double X, double Y);

    /// <summary>
    /// The neck as a closed figure: <see cref="P1"/>, a Bezier through <see cref="H1"/> and <see cref="H3"/> to
    /// <see cref="P3"/> on the second circle, across to <see cref="P4"/>, a Bezier through <see cref="H4"/> and
    /// <see cref="H2"/> back to <see cref="P2"/> on the first, and closed.
    /// </summary>
    public readonly record struct Neck(Point2 P1, Point2 H1, Point2 H3, Point2 P3, Point2 P4, Point2 H4, Point2 H2, Point2 P2);

    /// <summary>
    /// The neck between circle 1 (x1, y1, r1) and circle 2 (x2, y2, r2), or null when they are too far apart to join
    /// or one is inside the other. Spread (0 to 1) is how far round the circles the neck takes hold; handle is how full
    /// its curves are.
    /// </summary>
    public static Neck? Bridge(double x1, double y1, double r1, double x2, double y2, double r2,
        double spread = 0.5, double handle = 2.4)
    {
        double dx = x2 - x1, dy = y2 - y1;
        double d = Math.Sqrt(dx * dx + dy * dy);
        if (r1 <= 0 || r2 <= 0 || d > MaxDistance(r1, r2) || d <= Math.Abs(r1 - r2)) return null;

        // Where the circles overlap, the neck starts where they cross.
        double u1 = 0, u2 = 0;
        if (d < r1 + r2)
        {
            u1 = Math.Acos(Math.Clamp((r1 * r1 + d * d - r2 * r2) / (2 * r1 * d), -1, 1));
            u2 = Math.Acos(Math.Clamp((r2 * r2 + d * d - r1 * r1) / (2 * r2 * d), -1, 1));
        }

        double between = Math.Atan2(dy, dx);
        double maxSpread = Math.Acos(Math.Clamp((r1 - r2) / d, -1, 1));

        double a1 = between + u1 + (maxSpread - u1) * spread;
        double a2 = between - u1 - (maxSpread - u1) * spread;
        double a3 = between + Math.PI - u2 - (Math.PI - u2 - maxSpread) * spread;
        double a4 = between - Math.PI + u2 + (Math.PI - u2 - maxSpread) * spread;

        var p1 = On(x1, y1, a1, r1);
        var p2 = On(x1, y1, a2, r1);
        var p3 = On(x2, y2, a3, r2);
        var p4 = On(x2, y2, a4, r2);

        // Handles as long as the ends are apart, shorter while the circles still overlap.
        double total = r1 + r2;
        double reach = Math.Min(spread * handle, Distance(p1, p3) / total) * Math.Min(1, d * 2 / total);
        double h1Len = r1 * reach, h2Len = r2 * reach;

        return new Neck(
            p1, On(p1.X, p1.Y, a1 - Math.PI / 2, h1Len), On(p3.X, p3.Y, a3 + Math.PI / 2, h2Len), p3,
            p4, On(p4.X, p4.Y, a4 - Math.PI / 2, h2Len), On(p2.X, p2.Y, a2 + Math.PI / 2, h1Len), p2);
    }

    /// <summary>Further apart than this the circles no longer join.</summary>
    public static double MaxDistance(double r1, double r2) => r1 + r2 * 2.5;

    private static Point2 On(double x, double y, double angle, double radius)
        => new(x + radius * Math.Cos(angle), y + radius * Math.Sin(angle));

    private static double Distance(Point2 a, Point2 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
