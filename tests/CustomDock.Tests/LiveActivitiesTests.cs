using CustomDock.Notch;
using CustomDock.Services;

namespace CustomDock.Tests;

public class LiveActivitiesTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 14, 0, 0);

    private static LiveTimer Countdown(string id, int minutesLeft, int total = 30)
        => new(id, "", id, Now.AddMinutes(minutesLeft), null, TimeSpan.FromMinutes(total));

    private static LiveTimer Stopwatch(string id, int minutesAgo)
        => new(id, "", id, null, Now.AddMinutes(-minutesAgo), TimeSpan.Zero);

    [Fact]
    public void The_countdown_that_ends_first_wins()
    {
        var picked = LiveActivities.Pick(new[] { Countdown("long", 20), Stopwatch("sw", 5), Countdown("short", 3) });
        Assert.Equal("short", picked?.Id);
    }

    [Fact]
    public void Without_a_countdown_the_latest_stopwatch_wins()
    {
        var picked = LiveActivities.Pick(new[] { Stopwatch("old", 30), Stopwatch("new", 2) });
        Assert.Equal("new", picked?.Id);
    }

    [Fact]
    public void Nothing_running_shows_nothing() => Assert.Null(LiveActivities.Pick(Array.Empty<LiveTimer>()));

    [Fact]
    public void A_countdown_shows_the_time_left_and_how_far_it_came()
    {
        var timer = Countdown("c", 10, total: 40);
        Assert.Equal(TimeSpan.FromMinutes(10), timer.Shown(Now));
        Assert.Equal(0.75, timer.Progress(Now)!.Value, 3);
        Assert.Equal("10:00", timer.Text(Now));
        Assert.Equal(TimeSpan.Zero, timer.Shown(Now.AddHours(1)));
    }

    [Fact]
    public void A_stopwatch_counts_up_without_progress()
    {
        var timer = Stopwatch("s", 75);
        Assert.Equal("1:15:00", timer.Text(Now));
        Assert.Null(timer.Progress(Now));
    }

    [Fact]
    public void Setting_the_same_timer_again_raises_nothing()
    {
        int changes = 0;
        void OnChanged() => changes++;
        LiveActivities.TimersChanged += OnChanged;
        try
        {
            var timer = Countdown("test-same", 5);
            LiveActivities.SetTimer(timer);
            LiveActivities.SetTimer(timer with { });
            LiveActivities.Report("test-same", null);
            LiveActivities.ClearTimer("test-same");
            Assert.Equal(2, changes);
        }
        finally
        {
            LiveActivities.TimersChanged -= OnChanged;
            LiveActivities.ClearTimer("test-same");
        }
    }
}

public class BatteryNoticeTests
{
    [Theory]
    [InlineData(21, 20, true, 20)]
    [InlineData(25, 18, true, 20)]
    [InlineData(11, 10, true, 10)]
    [InlineData(22, 9, true, 10)]
    [InlineData(20, 19, true, null)]
    [InlineData(21, 20, false, null)]
    [InlineData(19, 21, true, null)]
    [InlineData(null, 15, true, null)]
    [InlineData(50, 40, true, null)]
    public void Low_battery_notices_come_once_on_the_way_down(int? before, int now, bool onBattery, int? expected)
        => Assert.Equal(expected, BatteryNotices.LowCrossed(before, now, onBattery));
}
