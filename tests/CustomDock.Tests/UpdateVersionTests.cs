using CustomDock.Services;

namespace CustomDock.Tests;

public class UpdateVersionTests
{
    [Theory]
    [InlineData("1.1.0-beta.1", true)]
    [InlineData("1.1.0-beta.1+abc123", true)]
    [InlineData("1.1.0", false)]
    [InlineData("1.1.0+abc-123", false)]
    [InlineData(null, false)]
    public void A_label_before_the_build_metadata_marks_a_prerelease(string? informational, bool expected)
        => Assert.Equal(expected, UpdateService.IsPrereleaseLabel(informational));

    [Theory]
    // release, current, beta channel, offered
    [InlineData("1.0.3", "1.0.2", false, true)]
    [InlineData("1.0.2", "1.0.2", false, false)]
    [InlineData("1.0.1", "1.0.2", false, false)]
    // A beta moves to the final release of its number, and on the beta channel to the next beta.
    [InlineData("1.1.0", "1.1.0-beta.6", false, true)]
    [InlineData("1.1.0-beta.7", "1.1.0-beta.6", true, true)]
    [InlineData("1.1.0-beta.10", "1.1.0-beta.9", true, true)]
    [InlineData("1.1.0-beta.7", "1.1.0-beta.6", false, false)]
    [InlineData("1.1.0-beta.6", "1.1.0-beta.6", true, false)]
    [InlineData("1.1.0-beta.1", "1.0.2", true, true)]
    [InlineData("1.1.0-beta.1", "1.0.2", false, false)]
    // Never a downgrade: a stable user who turns the channel off keeps their version.
    [InlineData("1.0.2", "1.1.0-beta.6", true, false)]
    [InlineData("1.1.0-beta.6", "1.1.0", true, false)]
    public void Newer_releases_are_offered(string release, string current, bool beta, bool expected)
        => Assert.Equal(expected, UpdateService.IsNewer(ReleaseVersion.TryParse(release)!, ReleaseVersion.TryParse(current)!, beta));

    [Theory]
    [InlineData("v1.1.0-beta.7", "1.1.0-beta.7")]
    [InlineData("1.1.0-beta.7+abc123", "1.1.0-beta.7")]
    [InlineData("v1.0.2", "1.0.2")]
    [InlineData("1.0", "1.0.0")]
    public void Tags_parse_with_their_label(string tag, string expected)
        => Assert.Equal(expected, ReleaseVersion.TryParse(tag)!.ToString());

    [Fact]
    public void The_beta_channel_picks_the_highest_release_and_skips_drafts()
    {
        var releases = new[] { ("v1.0.2", false, false), ("v1.1.0-beta.10", true, false), ("v1.1.0-beta.9", true, false), ("v1.1.0-beta.11", true, true) };
        string? Pick(bool beta) => UpdateService.PickNewest(releases.Select(r => new Box(r)), b => ReleaseVersion.TryParse(b.R.Item1),
            b => b.R.Item3, b => b.R.Item2, beta)?.R.Item1;
        Assert.Equal("v1.1.0-beta.10", Pick(true));
        Assert.Equal("v1.0.2", Pick(false));
    }

    private sealed record Box((string, bool, bool) R);

    [Theory]
    [InlineData("1.7.1", 19045, true)]
    [InlineData("2.0.0", 19045, false)]
    [InlineData("2.0.0", 22000, true)]
    public void Windows_10_stays_on_1x(string version, int build, bool runs)
        => Assert.Equal(runs, UpdateService.RunsOn(ReleaseVersion.TryParse(version)!, build));
}
