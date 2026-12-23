using DockHub.Core.Automations;
using DockHub.Core.Focus;
using DockHub.Core.Scenes;
using DockHub.Core.Settings;
using DockHub.Core.Windowing;

namespace DockHub.Core.Tests;

public class FocusStatsTests
{
    // A Wednesday.
    private static readonly DateTime Now = new(2026, 12, 16, 15, 0, 0);

    private static FocusSession S(int daysAgo, double minutes, int hour = 10)
        => new(Now.Date.AddDays(-daysAgo).AddHours(hour), minutes);

    [Fact]
    public void The_week_starts_on_the_cultures_first_day()
    {
        Assert.Equal(new DateTime(2026, 12, 14), FocusStatsMath.WeekStart(Now, DayOfWeek.Monday));
        Assert.Equal(new DateTime(2026, 12, 13), FocusStatsMath.WeekStart(Now, DayOfWeek.Sunday));
        Assert.Equal(new DateTime(2026, 12, 14), FocusStatsMath.WeekStart(new DateTime(2026, 12, 14, 0, 5, 0), DayOfWeek.Monday));
    }

    [Fact]
    public void This_week_adds_up_its_sessions_only()
    {
        var sessions = new[] { S(0, 30), S(1, 45), S(2, 25), S(3, 60) };
        // Monday to today: 25 + 45 + 30; Sunday the 13th belongs to the week before.
        Assert.Equal(100, FocusStatsMath.WeekMinutes(sessions, Now, DayOfWeek.Monday));
    }

    [Fact]
    public void The_streak_counts_days_in_a_row_and_survives_until_the_day_is_over()
    {
        var sessions = new[] { S(1, 20), S(2, 15), S(3, 12), S(5, 30) };
        Assert.Equal(3, FocusStatsMath.Streak(sessions, Now));
        Assert.Equal(4, FocusStatsMath.Streak(sessions.Append(S(0, 10)), Now));
        // A day under ten minutes breaks it.
        Assert.Equal(1, FocusStatsMath.Streak(new[] { S(1, 20), S(2, 5), S(3, 30) }, Now));
        Assert.Equal(0, FocusStatsMath.Streak(new[] { S(2, 30) }, Now));
        // Two short sessions on one day add up.
        Assert.Equal(1, FocusStatsMath.Streak(new[] { S(0, 6), S(0, 6, hour: 14) }, Now));
    }

    [Fact]
    public void The_longest_streak_is_found_anywhere()
    {
        var sessions = new[] { S(20, 30), S(19, 30), S(18, 30), S(17, 30), S(10, 30), S(1, 30) };
        Assert.Equal(4, FocusStatsMath.LongestStreak(sessions));
        Assert.Equal(0, FocusStatsMath.LongestStreak(Array.Empty<FocusSession>()));
    }

    [Fact]
    public void Eight_weeks_end_with_this_one()
    {
        var weeks = FocusStatsMath.Weeks(new[] { S(0, 30), S(7, 50), S(60, 99) }, Now, DayOfWeek.Monday);
        Assert.Equal(8, weeks.Count);
        Assert.Equal(new DateTime(2026, 12, 14), weeks[^1].Start);
        Assert.Equal(30, weeks[^1].Minutes);
        Assert.Equal(50, weeks[^2].Minutes);
        Assert.Equal(80, weeks.Sum(w => w.Minutes));
    }

    [Fact]
    public void A_session_is_spread_over_the_hours_it_ran_in()
    {
        var hours = FocusStatsMath.Hours(new[] { new FocusSession(new DateTime(2026, 12, 16, 9, 40, 0), 50) });
        Assert.Equal(20, hours[9], 3);
        Assert.Equal(30, hours[10], 3);
        Assert.Equal(50, hours.Sum(), 3);
        var late = FocusStatsMath.Hours(new[] { new FocusSession(new DateTime(2026, 12, 16, 23, 30, 0), 60) });
        Assert.Equal(30, late[23], 3);
        Assert.Equal(30, late[0], 3);
    }

    [Theory]
    [InlineData(290, 301, 300, true)]
    [InlineData(300, 310, 300, false)]
    [InlineData(100, 200, 300, false)]
    [InlineData(0, 10, 0, false)]
    public void The_goal_is_celebrated_when_crossed(double before, double after, double goal, bool expected)
        => Assert.Equal(expected, FocusStatsMath.GoalReached(before, after, goal));

    [Theory]
    [InlineData(0, 7, true)]
    [InlineData(7, 7, false)]
    [InlineData(7, 8, false)]
    [InlineData(7, 14, true)]
    [InlineData(0, 6, false)]
    public void Streaks_are_celebrated_every_seven_days(int before, int after, bool expected)
        => Assert.Equal(expected, FocusStatsMath.StreakMilestone(before, after));

    [Fact]
    public void Old_and_tiny_sessions_are_dropped()
    {
        var kept = FocusStatsMath.Prune(new[] { S(200, 30), S(3, 0.5), S(2, 25), S(1, 40) }, Now);
        Assert.Equal(new[] { 25.0, 40.0 }, kept.Select(s => s.Minutes));
    }

    [Theory]
    [InlineData(45, 0, 45)]
    [InlineData(135, 2, 15)]
    [InlineData(59.6, 1, 0)]
    public void Minutes_split_into_hours(double minutes, int h, int m) => Assert.Equal((h, m), FocusStatsMath.Split(minutes));
}
