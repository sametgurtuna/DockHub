using DockHub.Core.Windowing;

namespace DockHub.Core.Tests;

public class WindowLayoutTests
{
    // A 1920 by 1080 display with a 48 px dock reserved at the bottom.
    private static readonly ScreenBox Work = new(0, 0, 1920, 1032);

    [Fact]
    public void Left_and_right_step_from_a_half_to_a_third_to_two_thirds()
    {
        Assert.Equal(new ScreenBox(0, 0, 960, 1032), WindowLayout.Target(SnapAction.Left, Work));
        Assert.Equal(new ScreenBox(0, 0, 640, 1032), WindowLayout.Target(SnapAction.Left, Work, 1));
        Assert.Equal(new ScreenBox(0, 0, 1280, 1032), WindowLayout.Target(SnapAction.Left, Work, 2));
        Assert.Equal(new ScreenBox(0, 0, 960, 1032), WindowLayout.Target(SnapAction.Left, Work, 3));
        Assert.Equal(new ScreenBox(960, 0, 960, 1032), WindowLayout.Target(SnapAction.Right, Work));
        Assert.Equal(new ScreenBox(1280, 0, 640, 1032), WindowLayout.Target(SnapAction.Right, Work, 1));
    }

    [Fact]
    public void Corners_cover_the_work_area_without_gaps()
    {
        var odd = new ScreenBox(-1921, 10, 1921, 1033);
        var corners = new[] { SnapAction.TopLeft, SnapAction.TopRight, SnapAction.BottomLeft, SnapAction.BottomRight }
            .Select(a => WindowLayout.Target(a, odd)).ToList();
        Assert.Equal(odd.Width * odd.Height, corners.Sum(c => c.Width * c.Height));
        Assert.Equal(corners[0].Right, corners[1].X);
        Assert.Equal(corners[0].Bottom, corners[2].Y);
        Assert.Equal(odd.Right, corners[3].Right);
        Assert.Equal(odd.Bottom, corners[3].Bottom);
    }

    [Fact]
    public void Center_is_in_the_middle_and_maximize_is_the_work_area()
    {
        var center = WindowLayout.Target(SnapAction.Center, Work);
        Assert.Equal(1152, center.Width);
        Assert.Equal(774, center.Height);
        Assert.Equal(Work.Width - center.Right, center.X);
        Assert.Equal(Work, WindowLayout.Target(SnapAction.Maximize, Work));
    }

    [Fact]
    public void The_invisible_border_is_added_back()
    {
        // Windows 11: 7 px of resize border left, right and below the visible frame, none above.
        var window = new ScreenBox(93, 100, 814, 607);
        var frame = new ScreenBox(100, 100, 800, 600);
        var placed = WindowLayout.CompensateFrame(new ScreenBox(0, 0, 960, 1032), window, frame);
        Assert.Equal(new ScreenBox(-7, 0, 974, 1039), placed);
        Assert.Equal(new ScreenBox(5, 5, 10, 10), WindowLayout.CompensateFrame(new ScreenBox(5, 5, 10, 10), window, default));
    }

    [Fact]
    public void Another_display_keeps_the_share_of_the_work_area()
    {
        var from = new ScreenBox(0, 0, 1920, 1080);
        var to = new ScreenBox(1920, 0, 2560, 1440);
        var left = WindowLayout.MoveToWork(new ScreenBox(0, 0, 960, 1080), from, to);
        Assert.Equal(new ScreenBox(1920, 0, 1280, 1440), left);
        // Never larger than the other screen, never outside it.
        var big = WindowLayout.MoveToWork(new ScreenBox(-50, -50, 4000, 3000), from, new ScreenBox(0, 0, 1280, 720));
        Assert.True(big.X >= 0 && big.Y >= 0 && big.Right <= 1280 && big.Bottom <= 720);
    }

    [Theory]
    [InlineData(ZoneLayout.Halves, 2)]
    [InlineData(ZoneLayout.Thirds, 3)]
    [InlineData(ZoneLayout.Quarters, 4)]
    [InlineData(ZoneLayout.Wide, 3)]
    public void Zones_tile_the_work_area(ZoneLayout layout, int count)
    {
        var zones = WindowLayout.Zones(layout, Work);
        Assert.Equal(count, zones.Count);
        Assert.Equal(Work.Width * Work.Height, zones.Sum(z => z.Width * z.Height));
        Assert.All(zones, z => Assert.True(z.X >= Work.X && z.Right <= Work.Right && z.Y >= Work.Y && z.Bottom <= Work.Bottom));
    }

    [Fact]
    public void The_wide_layout_has_a_center_twice_as_wide()
    {
        var zones = WindowLayout.Zones(ZoneLayout.Wide, new ScreenBox(0, 0, 3440, 1400));
        Assert.Equal(860, zones[0].Width);
        Assert.Equal(1720, zones[1].Width);
        Assert.Equal(860, zones[2].Width);
    }

    [Fact]
    public void The_zone_under_the_pointer_is_found()
    {
        var zones = WindowLayout.Zones(ZoneLayout.Thirds, Work);
        Assert.Equal(0, WindowLayout.HitZone(zones, 10, 10));
        Assert.Equal(1, WindowLayout.HitZone(zones, 960, 500));
        Assert.Equal(2, WindowLayout.HitZone(zones, 1919, 1031));
        Assert.Equal(-1, WindowLayout.HitZone(zones, 1920, 500));
    }

    [Fact]
    public void Wide_screens_start_with_the_wide_layout()
    {
        Assert.Equal(ZoneLayout.Wide, WindowLayout.DefaultLayout(new ScreenBox(0, 0, 3440, 1440)));
        Assert.Equal(ZoneLayout.Halves, WindowLayout.DefaultLayout(new ScreenBox(0, 0, 2560, 1440)));
        Assert.Equal(ZoneLayout.Halves, WindowLayout.DefaultLayout(default));
    }

    [Fact]
    public void Near_allows_the_rounding_apps_do()
    {
        Assert.True(new ScreenBox(0, 0, 960, 1032).Near(new ScreenBox(3, 0, 955, 1030)));
        Assert.False(new ScreenBox(0, 0, 960, 1032).Near(new ScreenBox(0, 0, 640, 1032)));
    }
}
