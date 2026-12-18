using DockHub.Core.Motion;
using DockHub.Core.Settings;

namespace DockHub.Core.Tests;

public class GeometryTests
{
    private static readonly Box Display = new(0, 0, 1920, 1080);

    [Theory]
    [InlineData(DockEdge.Bottom, 860, 1080 - 6 - 64, 200, 64)]
    [InlineData(DockEdge.Top, 860, 6, 200, 64)]
    [InlineData(DockEdge.Left, 6, 440, 64, 200)]
    [InlineData(DockEdge.Right, 1920 - 6 - 64, 440, 64, 200)]
    public void The_window_sits_on_its_edge_centered(DockEdge edge, double x, double y, double w, double h)
    {
        var window = DockGeometry.Window(edge, Display, DockGeometry.EdgeLine(edge, Display), 6, 200, 64);
        Assert.Equal(new Box(x, y, w, h), window);
    }

    [Fact]
    public void A_window_is_never_longer_than_the_display()
    {
        var window = DockGeometry.Window(DockEdge.Left, Display, 0, 0, 5000, 64);
        Assert.Equal(1080, window.Height);
        Assert.Equal(0, window.Y);
    }

    [Theory]
    [InlineData(DockEdge.Bottom)]
    [InlineData(DockEdge.Top)]
    [InlineData(DockEdge.Left)]
    [InlineData(DockEdge.Right)]
    public void Places_go_out_from_the_edge_and_along_the_bar(DockEdge edge)
    {
        // An item 10 along and 4 out from the edge, in a 300 x 80 window.
        var box = DockGeometry.Place(edge, 10, 40, 4, 30);
        var (ax, ay) = DockGeometry.Anchor(edge, edge is DockEdge.Left or DockEdge.Right ? 80 : 300, edge is DockEdge.Left or DockEdge.Right ? 300 : 80);
        var inWindow = box.Offset(ax, ay);
        bool vertical = DockGeometry.IsVertical(edge);
        Assert.Equal(vertical ? 30 : 40, box.Width);
        Assert.Equal(vertical ? 40 : 30, box.Height);
        // Its distance from the window's edge side is the cross offset.
        double fromEdge = edge switch
        {
            DockEdge.Bottom => 80 - inWindow.Bottom,
            DockEdge.Top => inWindow.Y,
            DockEdge.Left => inWindow.X,
            _ => 80 - inWindow.Right,
        };
        Assert.Equal(4, fromEdge);
        double along = vertical ? inWindow.Y - 150 : inWindow.X - 150;
        Assert.Equal(10, along);
        Assert.Equal(10 + 5, DockGeometry.MainOf(edge, vertical ? 0 : inWindow.X + 5, vertical ? inWindow.Y + 5 : 0, vertical ? 80 : 300, vertical ? 300 : 80));
    }

    [Theory]
    [InlineData(0.16)]
    [InlineData(0.4)]
    [InlineData(1.0)]
    public void Max_growth_bounds_the_real_growth(double amount)
    {
        const double icon = 48, gap = 0;
        var centers = Enumerable.Range(0, 20).Select(i => i * (icon + gap) + icon / 2).ToArray();
        double worst = 0;
        for (double pointer = 0; pointer < centers[^1]; pointer += 3)
            worst = Math.Max(worst, centers.Sum(c => (DockMath.Magnify(pointer - c, icon, amount) - 1) * icon));
        Assert.True(worst <= DockGeometry.MaxGrowth(icon, amount), $"{worst} > {DockGeometry.MaxGrowth(icon, amount)}");
        Assert.True(worst > DockGeometry.MaxGrowth(icon, amount) * 0.8);
    }

    [Fact]
    public void Edge_lines_follow_the_area()
    {
        var work = new Box(0, 0, 1920, 1032);
        Assert.Equal(1032, DockGeometry.EdgeLine(DockEdge.Bottom, work));
        Assert.Equal(1920, DockGeometry.EdgeLine(DockEdge.Right, work));
        Assert.Equal(0, DockGeometry.EdgeLine(DockEdge.Top, work));
    }

    [Fact]
    public void A_dock_on_a_side_stands_beside_the_top_bar_and_one_on_the_same_axis_does_not()
    {
        var display = new Box(0, 0, 1024, 768);
        var top = new Box(0, 0, 1024, 56);
        Assert.Equal(new Box(0, 56, 1024, 712), DockGeometry.Beside(display, DockEdge.Left, DockEdge.Top, top));
        Assert.Equal(new Box(0, 56, 1024, 712), DockGeometry.Beside(display, DockEdge.Right, DockEdge.Top, top));
        Assert.Equal(new Box(0, 0, 1024, 720), DockGeometry.Beside(display, DockEdge.Left, DockEdge.Bottom, new Box(0, 720, 1024, 48)));
        // The same axis (a dock at the bottom, the bar at the top), or no strip: the whole display.
        Assert.Equal(display, DockGeometry.Beside(display, DockEdge.Bottom, DockEdge.Top, top));
        Assert.Equal(display, DockGeometry.Beside(display, DockEdge.Left, DockEdge.Top, new Box(0, 0, 0, 0)));
        // A strip pushed past a taskbar on that edge: the dock starts below all of it.
        Assert.Equal(new Box(0, 104, 1024, 664), DockGeometry.Beside(display, DockEdge.Left, DockEdge.Top, new Box(0, 48, 1024, 56)));
        // A second display to the right: its own coordinates.
        Assert.Equal(new Box(1024, 40, 800, 560), DockGeometry.Beside(new Box(1024, 0, 800, 600), DockEdge.Left, DockEdge.Top, new Box(1024, 0, 800, 40)));
    }
}
