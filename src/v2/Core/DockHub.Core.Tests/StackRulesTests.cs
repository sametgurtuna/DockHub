using DockHub.Core.Desktop;

namespace DockHub.Core.Tests;

public class StackRulesTests
{
    private static readonly DateTime MondayMorning = new(2026, 12, 14, 8, 30, 0);
    private static readonly DateTime MondayEvening = new(2026, 12, 14, 21, 0, 0);

    [Fact]
    public void CalendarLeadsOnAWorkdayMorning()
    {
        Assert.True(StackRules.TimeScore("calendar", MondayMorning) > StackRules.TimeScore("sky", MondayMorning));
        Assert.True(StackRules.TimeScore("sky", MondayEvening) > StackRules.TimeScore("calendar", MondayEvening));
    }

    [Fact]
    public void WeekendMorningIsNotForMeetings() =>
        Assert.True(StackRules.TimeScore("calendar", new DateTime(2026, 12, 13, 8, 30, 0)) < StackRules.TimeScore("weather", new DateTime(2026, 12, 13, 8, 30, 0)));

    [Fact]
    public void PicksTheOneThatMattersMost() => Assert.Equal(2, StackRules.PickFront(new[] { 10, 20, 60 }, 0, MondayMorning, null));

    [Fact]
    public void SmallLeadsDoNotFlip() => Assert.Equal(0, StackRules.PickFront(new[] { 30, 35 }, 0, MondayMorning, null));

    [Fact]
    public void HandTurnHoldsForAnHour()
    {
        Assert.Equal(0, StackRules.PickFront(new[] { 10, 90 }, 0, MondayMorning, MondayMorning.AddMinutes(-20)));
        Assert.Equal(1, StackRules.PickFront(new[] { 10, 90 }, 0, MondayMorning, MondayMorning.AddMinutes(-61)));
    }

    [Fact]
    public void OutOfRangeCurrentIsClamped() => Assert.Equal(1, StackRules.PickFront(new[] { 10, 50 }, 7, MondayMorning, null));

    [Theory]
    [InlineData(0, 3, 1, 1)]
    [InlineData(2, 3, 1, 0)]
    [InlineData(0, 3, -1, 2)]
    [InlineData(0, 0, 1, 0)]
    public void TurnWrapsAround(int current, int count, int direction, int expected) => Assert.Equal(expected, StackRules.Turn(current, count, direction));
}
