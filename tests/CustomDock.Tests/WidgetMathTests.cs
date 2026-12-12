using CustomDock.Core;

namespace CustomDock.Tests;

public class WidgetMathTests
{
    [Theory]
    [InlineData(1000, 100, 90)]
    [InlineData(1000, 1000, 0)]
    [InlineData(0, 0, 0)]
    [InlineData(1000, -5, 100)]
    public void Disk_UsedPercent(long total, long free, double used) => Assert.Equal(used, DiskMath.UsedPercent(total, free), 3);

    [Theory]
    [InlineData(50, "AccentGreenBrush")]
    [InlineData(75, "AccentOrangeBrush")]
    [InlineData(90, "AccentRedBrush")]
    public void Disk_Brush(double used, string brush) => Assert.Equal(brush, DiskMath.BrushFor(used));

    [Theory]
    [InlineData(512L * 1024 * 1024 * 1024, 512, "GB")]
    [InlineData(1_979_120_929_996L, 1.8, "TB")]
    [InlineData(740L * 1024 * 1024, 740, "MB")]
    [InlineData(500, 500, "B")]
    public void Disk_Size(long bytes, double value, string unit) => Assert.Equal((value, unit), DiskMath.Size(bytes));

    private sealed record Drive(string Name, double Used);

    [Fact]
    public void Disk_PicksChosenElseFullest()
    {
        var drives = new[] { new Drive("C:", 60), new Drive("D:", 95) };
        Assert.Equal("D:", DiskMath.Pick(drives, d => d.Name, d => d.Used, null)!.Name);
        Assert.Equal("C:", DiskMath.Pick(drives, d => d.Name, d => d.Used, "c:")!.Name);
        Assert.Equal("D:", DiskMath.Pick(drives, d => d.Name, d => d.Used, "E:")!.Name);
    }

    [Fact]
    public void Temperature_FromKelvin()
    {
        Assert.Equal(46.85, TemperatureMath.KelvinToCelsius(320), 2);
        Assert.False(TemperatureMath.Plausible(TemperatureMath.KelvinToCelsius(0)));
        Assert.True(TemperatureMath.Plausible(55));
        Assert.Equal("AccentRedBrush", TemperatureMath.BrushFor(85));
        Assert.Equal(212, TemperatureMath.ToFahrenheit(100), 3);
    }

    [Fact]
    public void Uptime_Parts()
    {
        Assert.Equal((3, 4, 5), UptimeMath.Parts(new TimeSpan(3, 4, 5, 6)));
        Assert.True(UptimeMath.Long(TimeSpan.FromDays(8)));
        Assert.False(UptimeMath.Long(TimeSpan.FromHours(30)));
    }

    [Fact]
    public void SpeedTest_Numbers()
    {
        Assert.Equal(80, SpeedTestMath.Mbps(10_000_000, 1), 3);
        Assert.Equal(15, SpeedTestMath.Median(new double[] { 30, 10, 15 }));
        Assert.Equal(12.5, SpeedTestMath.Median(new double[] { 10, 15, 30, 5 }));
        Assert.Equal(10, SpeedTestMath.Jitter(new double[] { 10, 20, 10 }));
        Assert.Equal(0, SpeedTestMath.Jitter(new double[] { 10 }));
    }

    [Fact]
    public void SpeedTest_SpeedIgnoresShortTransfers()
    {
        // A tiny transfer that looks slow (set-up time) doesn't drag the result down.
        var transfers = new List<(long, double)> { (100_000, 0.1), (10_000_000, 0.8), (25_000_000, 2.0) };
        Assert.Equal(100, SpeedTestMath.Speed(transfers), 3);
        Assert.Equal(8, SpeedTestMath.Speed(new List<(long, double)> { (100_000, 0.1) }), 3);
        Assert.Equal(0, SpeedTestMath.Speed(new List<(long, double)>()));
    }

    [Fact]
    public void SpeedTest_NextSizeGrowsTowardsOneSecond()
    {
        Assert.Equal(800_000, SpeedTestMath.NextSize(100_000, 0.01, 50_000_000));
        Assert.Equal(200_000, SpeedTestMath.NextSize(100_000, 0.5, 50_000_000));
        Assert.Equal(100_000, SpeedTestMath.NextSize(100_000, 2, 50_000_000));
        Assert.Equal(50_000_000, SpeedTestMath.NextSize(40_000_000, 0.1, 50_000_000));
    }

    private static readonly DateOnly Today = new(2026, 12, 12);

    [Fact]
    public void Habit_Streak()
    {
        var done = new HashSet<DateOnly> { Today.AddDays(-1), Today.AddDays(-2), Today.AddDays(-4) };
        Assert.Equal(2, HabitMath.Streak(done, Today));
        done.Add(Today);
        Assert.Equal(3, HabitMath.Streak(done, Today));
        Assert.Equal(0, HabitMath.Streak(new HashSet<DateOnly> { Today.AddDays(-3) }, Today));
        Assert.Equal(3, HabitMath.Longest(done));
    }

    [Fact]
    public void Habit_GridStartsOnMonday()
    {
        // 12 December 2026 is a Saturday: its week starts on Monday the 7th.
        Assert.Equal(new DateOnly(2026, 12, 7), HabitMath.GridStart(Today, 1));
        Assert.Equal(new DateOnly(2026, 11, 30), HabitMath.GridStart(Today, 2));
        Assert.Equal(DayOfWeek.Monday, HabitMath.GridStart(Today, 53).DayOfWeek);
    }

    [Theory]
    [InlineData(0, 3, 0)]
    [InlineData(1, 3, 1)]
    [InlineData(2, 3, 2)]
    [InlineData(3, 3, 4)]
    [InlineData(1, 5, 1)]
    [InlineData(4, 5, 3)]
    [InlineData(1, 0, 0)]
    public void Habit_Level(int done, int total, int level) => Assert.Equal(level, HabitMath.Level(done, total));

    private sealed record Ev(string Name, DateTime Start, DateTime End, bool AllDay = false);

    [Fact]
    public void Meeting_RunningFirstThenNext()
    {
        var now = new DateTime(2026, 12, 12, 10, 0, 0);
        var events = new[]
        {
            new Ev("all day", now.Date, now.Date.AddDays(1), true),
            new Ev("later", now.AddHours(2), now.AddHours(3)),
            new Ev("soon", now.AddMinutes(20), now.AddMinutes(50)),
            new Ev("over", now.AddHours(-2), now.AddHours(-1)),
        };
        Assert.Equal("soon", MeetingMath.Current(events, now, e => e.Start, e => e.End, e => e.AllDay)!.Name);
        var running = events.Append(new Ev("now", now.AddMinutes(-10), now.AddMinutes(20)));
        Assert.Equal("now", MeetingMath.Current(running, now, e => e.Start, e => e.End, e => e.AllDay)!.Name);
        Assert.Null(MeetingMath.Current(new[] { events[0] }, now, e => e.Start, e => e.End, e => e.AllDay));
    }

    [Fact]
    public void Meeting_Progress()
    {
        var start = new DateTime(2026, 12, 12, 10, 0, 0);
        Assert.Equal(0.5, MeetingMath.Progress(start, start.AddHours(1), start.AddMinutes(30)), 3);
        Assert.Equal(0.75, MeetingMath.Progress(start, start.AddHours(1), start.AddMinutes(-15)), 3);
        Assert.Equal(0, MeetingMath.Progress(start, start.AddHours(1), start.AddHours(-3)), 3);
        Assert.Equal(1, MeetingMath.Progress(start, start, start), 3);
    }
}
