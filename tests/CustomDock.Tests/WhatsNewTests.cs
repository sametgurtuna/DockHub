using CustomDock.Services;

namespace CustomDock.Tests;

public class WhatsNewTests
{
    private static ReleaseVersion? V(string? text) => ReleaseVersion.TryParse(text);

    [Theory]
    // last seen, current, already shown, notch on, indicator on, due
    [InlineData("1.0.2", "1.1.0", false, false, false, true)]
    [InlineData("1.1.0-beta.6", "1.1.0-beta.7", false, false, false, true)]
    [InlineData("1.0.2", "1.1.0", true, false, false, false)]
    [InlineData("1.0.2", "1.1.0", false, true, false, false)]
    [InlineData("1.0.2", "1.1.0", false, false, true, false)]
    [InlineData(null, "1.1.0", false, false, false, false)]
    [InlineData("1.1.0-beta.7", "1.1.0", false, false, false, false)]
    [InlineData("1.0.1", "1.0.2", false, false, false, false)]
    public void The_notch_notice_shows_once_after_an_update(string? lastSeen, string current, bool shown, bool notch, bool indicator, bool expected)
        => Assert.Equal(expected, WhatsNew.NotchNoticeDue(V(lastSeen), V(current)!, shown, notch, indicator));

    [Theory]
    [InlineData("1.3.5", "1.4.0", false, false, true)]
    [InlineData("1.3.5", "1.4.1", false, false, true)]
    [InlineData("1.4.0", "1.4.1", false, false, false)]
    [InlineData("1.3.5", "1.4.0", false, true, false)]
    [InlineData(null, "1.4.0", true, false, false)]
    [InlineData("1.3.4", "1.3.5", false, false, false)]
    public void Tour_ShowsOnceWhenUpdatingTo14(string? last, string current, bool firstRun, bool seen, bool due) =>
        Assert.Equal(due, CustomDock.Dock.WhatsNewTour.Due(V(last), V(current)!, firstRun, seen));
}
