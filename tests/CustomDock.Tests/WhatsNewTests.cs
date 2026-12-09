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
}
