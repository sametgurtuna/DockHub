using CustomDock.Core;
using CustomDock.Dock;
using CustomDock.Notch;
using CustomDock.Services;
using CustomDock.Shell;

namespace CustomDock.Tests;

public class AutoThemeTests
{
    private static readonly DateTime Day = new(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc);

    private static readonly SunDay[] Sun =
    {
        new(Day.AddHours(5), Day.AddHours(14.5)),
        new(Day.AddDays(1).AddHours(5), Day.AddDays(1).AddHours(14.5)),
    };

    [Theory]
    [InlineData(4.9, true)]
    [InlineData(5.1, false)]
    [InlineData(14.4, false)]
    [InlineData(14.6, true)]
    [InlineData(23, true)]
    [InlineData(29.5, false)]
    public void Dark_from_sunset_to_sunrise(double hoursAfterMidnightUtc, bool dark)
        => Assert.Equal(dark, AutoTheme.IsDark(Day.AddHours(hoursAfterMidnightUtc), TimeSpan.Zero, Sun, 0, 0));

    [Fact]
    public void Sun_times_that_no_longer_cover_now_give_way_to_the_set_times()
    {
        // Three days later: the forecast says nothing, the set times (7:00 to 19:00, local +3) decide.
        var now = Day.AddDays(3).AddHours(12); // 15:00 local
        Assert.False(AutoTheme.IsDark(now, TimeSpan.FromHours(3), Sun, 7 * 60, 19 * 60));
        Assert.True(AutoTheme.IsDark(now.AddHours(5), TimeSpan.FromHours(3), Sun, 7 * 60, 19 * 60));
    }

    [Theory]
    [InlineData(6, true)]
    [InlineData(7, false)]
    [InlineData(18.9, false)]
    [InlineData(19, true)]
    public void Set_times_in_local_time(double localHour, bool dark)
        => Assert.Equal(dark, AutoTheme.IsDark(Day.AddHours(localHour - 2), TimeSpan.FromHours(2), null, 7 * 60, 19 * 60));

    [Theory]
    [InlineData(23, false)]
    [InlineData(2, true)]
    [InlineData(10, false)]
    public void Set_times_can_wrap_past_midnight(double localHour, bool dark)
        => Assert.Equal(dark, AutoTheme.IsDark(Day.AddHours(localHour), TimeSpan.Zero, null, 3 * 60, 1 * 60));
}

public class RainForecastTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 12, 5, 0, DateTimeKind.Utc);

    private static List<RainSlot> Slots(params double[] mm)
        => mm.Select((amount, i) => new RainSlot(new DateTime(2026, 12, 11, 12, 15, 0, DateTimeKind.Utc).AddMinutes(15 * i), amount)).ToList();

    [Fact]
    public void Rain_within_half_an_hour_gives_its_start()
        => Assert.Equal(new DateTime(2026, 12, 11, 12, 30, 0, DateTimeKind.Utc), RainForecast.Upcoming(Now, Slots(0, 0, 1.2)));

    [Fact]
    public void Rain_further_out_says_nothing_yet()
        => Assert.Null(RainForecast.Upcoming(Now, Slots(0, 0, 0, 0, 2)));

    [Fact]
    public void Already_raining_says_nothing()
        => Assert.Null(RainForecast.Upcoming(Now, Slots(0.6, 0.8, 1)));

    [Fact]
    public void A_few_drops_are_not_rain()
        => Assert.Null(RainForecast.Upcoming(Now, Slots(0, 0.1, 0.1)));

    [Fact]
    public void An_old_forecast_says_nothing()
        => Assert.Null(RainForecast.Upcoming(Now.AddHours(5), Slots(0, 0, 1)));
}

public class WindowCycleTests
{
    [Theory]
    [InlineData(0, 3, -120, 1)]
    [InlineData(2, 3, -120, 0)]
    [InlineData(0, 3, 120, 2)]
    [InlineData(-1, 3, -120, 0)]
    [InlineData(-1, 3, 120, 2)]
    [InlineData(0, 1, -120, 0)]
    public void The_wheel_steps_through_windows(int active, int count, int delta, int expected)
        => Assert.Equal(expected, WindowCycle.Next(active, count, delta));
}

public class DeviceBatteryNoticeTests
{
    [Theory]
    [InlineData(16, 15, true, 15)]
    [InlineData(6, 5, true, 5)]
    [InlineData(20, 4, true, 5)]
    [InlineData(15, 14, true, null)]
    [InlineData(16, 15, false, null)]
    public void Wireless_devices_get_a_notice_at_15_and_5(int before, int now, bool onBattery, int? expected)
        => Assert.Equal(expected, BatteryNotices.LowCrossed(before, now, onBattery, BatteryNotices.DeviceLowLevels));
}

public class IconDiskCacheTests
{
    [Fact]
    public void Keys_ignore_path_case_but_not_arguments_or_size()
    {
        string key = IconDiskCache.KeyFor(@"C:\Apps\Tool.exe", null, 96);
        Assert.Equal(key, IconDiskCache.KeyFor(@"c:\apps\tool.EXE", null, 96));
        Assert.NotEqual(key, IconDiskCache.KeyFor(@"C:\Apps\Tool.exe", "--profile 2", 96));
        Assert.NotEqual(key, IconDiskCache.KeyFor(@"C:\Apps\Tool.exe", null, 128));
        Assert.EndsWith(".png", key);
    }
}

public class DesktopLayoutTests
{
    private static readonly List<(double, double, double, double)> One = new() { (100, 100, 200, 100) };

    [Fact]
    public void A_card_lines_up_with_a_near_edge()
    {
        // Left edge 4 DIP from the other card's left edge: onto it; top far from everything: as dragged.
        var a = DesktopLayout.Align(104, 400, 160, 80, 1600, 900, One);
        Assert.Equal(100, a.X);
        Assert.Equal(100, a.GuideX);
        Assert.Equal(400, a.Y);
        Assert.Null(a.GuideY);
    }

    [Fact]
    public void A_card_lines_up_its_right_edge_and_its_middle()
    {
        // Right edge (95 + 200 = 295) next to the other's right edge (300).
        Assert.Equal(100, DesktopLayout.Align(95, 600, 200, 80, 1600, 900, One).X);
        // Middle of the area: a 200 wide card at 698 has its middle at 798, two from 800.
        var middle = DesktopLayout.Align(698, 600, 200, 80, 1600, 900, Array.Empty<(double, double, double, double)>());
        Assert.Equal(700, middle.X);
        Assert.Equal(800, middle.GuideX);
    }

    [Fact]
    public void Nothing_lines_up_out_of_reach()
    {
        var a = DesktopLayout.Align(130, 260, 160, 80, 1600, 900, One);
        Assert.Equal((130.0, 260.0), (a.X, a.Y));
        Assert.Null(a.GuideX);
        Assert.Null(a.GuideY);
    }

    [Fact]
    public void Arrow_keys_move_one_or_ten()
    {
        Assert.Equal((51.0, 40.0), DesktopLayout.Nudge(50, 40, 1, 0, false, 100, 100, 1000, 800));
        Assert.Equal((50.0, 30.0), DesktopLayout.Nudge(50, 40, 0, -1, true, 100, 100, 1000, 800));
        Assert.Equal((0.0, 40.0), DesktopLayout.Nudge(5, 40, -1, 0, true, 100, 100, 1000, 800));
    }

    [Fact]
    public void Positions_are_free_and_stay_inside()
    {
        Assert.Equal((37.0, 41.0), DesktopLayout.Clamp(37, 41, 100, 100, 1000, 800));
        Assert.Equal((900.0, 700.0), DesktopLayout.Clamp(990, 790, 100, 100, 1000, 800));
        Assert.Equal((0.0, 0.0), DesktopLayout.Clamp(-50, -50, 100, 100, 1000, 800));
    }

    [Fact]
    public void New_widgets_line_up_from_the_top_right()
    {
        var first = DesktopLayout.FirstFree(200, 100, 1600, 900, Array.Empty<(double, double, double, double)>());
        Assert.Equal((1376.0, 24.0), first);
        var second = DesktopLayout.FirstFree(200, 100, 1600, 900, new[] { (first.X, first.Y, 200.0, 100.0) });
        Assert.Equal(first.X, second.X);
        Assert.True(second.Y >= first.Y + 100 + DesktopLayout.Grid / 2);
    }

    [Fact]
    public void Desktop_widgets_show_on_no_dock()
    {
        Assert.False(WidgetPlacement.ShowsOn(DockItemKind.Widget, DockItem.DesktopSurface, null, DockRole.Main, null, Array.Empty<string>(), true));
        Assert.False(WidgetPlacement.ShowsOn(DockItemKind.Widget, DockItem.DesktopSurface, null, DockRole.Bar, null, Array.Empty<string>(), true));
    }
}

public class StageOrderTests
{
    [Fact]
    public void The_app_sent_away_last_comes_first_once()
    {
        var strip = new List<string>();
        StageOrder.Park(strip, "a");
        StageOrder.Park(strip, "b");
        StageOrder.Park(strip, "a");
        Assert.Equal(new[] { "a", "b" }, strip);
    }

    [Fact]
    public void An_app_back_on_stage_leaves_the_strip()
    {
        var strip = new List<string> { "a", "b", "c" };
        Assert.True(StageOrder.Take(strip, "b"));
        Assert.False(StageOrder.Take(strip, "x"));
        Assert.Equal(new[] { "a", "c" }, strip);
    }

    [Fact]
    public void Closed_apps_drop_out_and_the_strip_has_limited_room()
    {
        var strip = new List<string> { "a", "b", "c", "d" };
        StageOrder.Prune(strip, key => key != "b");
        Assert.Equal(new[] { "a", "c", "d" }, strip);
        Assert.Equal(new[] { "a", "c" }, StageOrder.Shown(strip, 2));
        Assert.Empty(StageOrder.Shown(strip, 0));
    }
}

public class PerfMathTests
{
    private static readonly DateTime T0 = new(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);

    private static PerfSample At(int seconds, int cpuMs, bool idle = false)
        => new(T0.AddSeconds(seconds), TimeSpan.FromMilliseconds(cpuMs), 100L << 20, 80L << 20, idle);

    [Fact]
    public void Cpu_share_counts_every_core()
    {
        // 1 s of processor time in 10 s on 4 cores: 2.5% of the machine.
        Assert.Equal(2.5, PerfMath.CpuPercent(At(0, 0), At(10, 1000), 4), 3);
        Assert.Equal(0, PerfMath.CpuPercent(At(10, 0), At(10, 500), 4));
    }

    [Fact]
    public void Idle_average_only_uses_stretches_where_the_user_was_away()
    {
        var samples = new[] { At(0, 0, idle: false), At(30, 3000, idle: true), At(60, 3300, idle: true), At(90, 3600, idle: true) };
        Assert.Equal(1.0, PerfMath.AverageCpu(samples, 4)!.Value, 3);
        Assert.Equal(0.25, PerfMath.AverageCpu(samples, 4, idleOnly: true)!.Value, 3);
        Assert.Null(PerfMath.AverageCpu(new[] { At(0, 0) }, 4));
    }

    [Fact]
    public void Budget_and_megabytes()
    {
        Assert.True(PerfMath.OverBudget(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(4)));
        Assert.False(PerfMath.OverBudget(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(4)));
        Assert.Equal(1.5, PerfMath.Megabytes(3L << 19));
    }
}
