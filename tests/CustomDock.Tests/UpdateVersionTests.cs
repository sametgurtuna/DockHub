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
    // release, release is prerelease, current, current is prerelease, offered
    [InlineData("1.0.3", false, "1.0.2", false, true)]
    [InlineData("1.0.2", false, "1.0.2", false, false)]
    [InlineData("1.0.1", false, "1.0.2", false, false)]
    // A beta moves to the final release of its number, but not to another build of the same number.
    [InlineData("1.1.0", false, "1.1.0", true, true)]
    [InlineData("1.1.0", true, "1.1.0", true, false)]
    [InlineData("1.1.0", true, "1.0.2", false, true)]
    public void Newer_releases_are_offered(string release, bool releasePre, string current, bool currentPre, bool expected)
        => Assert.Equal(expected, UpdateService.IsNewer(Version.Parse(release), releasePre, Version.Parse(current), currentPre));
}
