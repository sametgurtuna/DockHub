using CustomDock.Core;

namespace CustomDock.Tests;

/// <summary>Mirrors macos/Tests/DockHubCoreTests/SystemHealthTests.swift.</summary>
public class SystemHealthTests
{
    [Fact]
    public void A_quiet_computer_scores_full()
    {
        var input = new HealthInput(20, 50, 40, 95, 1);
        Assert.Equal(100, SystemHealth.Score(input));
        Assert.Equal(HealthLevel.Good, SystemHealth.Level(100));
        Assert.Empty(SystemHealth.Issues(input));
    }

    [Fact]
    public void Each_part_takes_points_off_past_its_threshold()
    {
        Assert.Equal(90, SystemHealth.Score(new HealthInput(80, 0, 0, null, 0)));   // (80-60)/2
        Assert.Equal(80, SystemHealth.Score(new HealthInput(100, 0, 0, null, 0)));  // capped at 20
        Assert.Equal(85, SystemHealth.Score(new HealthInput(0, 85, 0, null, 0)));
        Assert.Equal(80, SystemHealth.Score(new HealthInput(0, 0, 90, null, 0)));
        Assert.Equal(60, SystemHealth.Score(new HealthInput(0, 0, 100, null, 0)));  // capped at 40
        Assert.Equal(85, SystemHealth.Score(new HealthInput(0, 0, 0, 70, 0)));
        Assert.Equal(95, SystemHealth.Score(new HealthInput(0, 0, 0, null, 8)));
        Assert.Equal(90, SystemHealth.Score(new HealthInput(0, 0, 0, null, 20)));
        Assert.Equal(0, SystemHealth.Score(new HealthInput(100, 100, 100, 10, 30)));
    }

    [Theory]
    [InlineData(80, HealthLevel.Good)]
    [InlineData(79, HealthLevel.Fair)]
    [InlineData(50, HealthLevel.Fair)]
    [InlineData(49, HealthLevel.Poor)]
    public void Levels(int score, HealthLevel level) => Assert.Equal(level, SystemHealth.Level(score));

    [Fact]
    public void Issues_come_worst_first()
    {
        var issues = SystemHealth.Issues(new HealthInput(90, 92, 98, 75, 9));
        Assert.Equal(HealthIssueKind.DiskFull, issues[0].Kind);
        Assert.Equal(HealthLevel.Poor, issues[0].Level);
        Assert.Equal(98, issues[0].Value);
        Assert.Equal(new[] { HealthIssueKind.DiskFull, HealthIssueKind.MemoryFull, HealthIssueKind.BusyProcessor, HealthIssueKind.WornBattery, HealthIssueKind.LongUptime },
            issues.Select(i => i.Kind));
        Assert.Equal(9, issues[^1].Value);
    }

    [Fact]
    public void The_processor_is_averaged_over_the_window()
    {
        var now = new DateTime(2026, 12, 16, 12, 0, 0);
        var samples = new[] { (now.AddSeconds(-90), 100.0), (now.AddSeconds(-30), 20.0), (now, 40.0) };
        Assert.Equal(30, SystemHealth.Average(samples, now, TimeSpan.FromMinutes(1)));
        Assert.Equal(0, SystemHealth.Average(Array.Empty<(DateTime, double)>(), now, TimeSpan.FromMinutes(1)));
    }
}
