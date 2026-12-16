using CustomDock.Core;
using CustomDock.Services;

namespace CustomDock.Tests;

public class UpdateFlowTests
{
    private static ReleaseVersion V(string text) => ReleaseVersion.TryParse(text)!;

    [Fact]
    public void The_installer_runs_without_any_window()
    {
        string args = UpdateService.InstallerArguments(@"C:\Temp\DockHub-update.log");
        foreach (string flag in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-", "/NOCANCEL" })
            Assert.Contains(flag, args.Split(' '));
        Assert.Contains("/LOG=\"C:\\Temp\\DockHub-update.log\"", args);
        Assert.DoesNotContain("/SILENT ", args + " ");
    }

    [Theory]
    [InlineData("1.3.5", "1.3.4", true)]
    [InlineData("1.3.5", "1.3.5", false)]
    [InlineData("1.4.0-beta.1", "1.3.5", true)]
    [InlineData("1.4.0-beta.1", "1.4.0-beta.1", false)]
    public void An_update_that_left_the_old_version_failed(string pending, string current, bool failed)
        => Assert.Equal(failed, UpdateService.InstallFailed(V(pending), V(current)));

    [Fact]
    public void No_pending_update_is_no_failure() => Assert.False(UpdateService.InstallFailed(null, V("1.3.4")));

    [Theory]
    [InlineData("1.3.3", "1.3.4", false, true)]
    [InlineData("1.3.4", "1.3.4", false, false)]
    [InlineData("1.3.5", "1.3.4", false, false)]
    [InlineData(null, "1.3.4", true, false)]
    [InlineData("1.3.5", "1.4.0-beta.1", false, true)]
    public void Whats_new_opens_once_after_an_update(string? lastSeen, string current, bool firstRun, bool expected)
        => Assert.Equal(expected, WhatsNew.UpdatedSince(lastSeen is null ? null : V(lastSeen), V(current), firstRun));

    [Fact]
    public void This_versions_notes_come_with_the_app()
    {
        var version = typeof(UpdateService).Assembly.GetName().Version!;
        Assert.NotNull(ReleaseNotes.Embedded($"{version.Major}.{version.Minor}.{version.Build}"));
        Assert.Null(ReleaseNotes.Embedded("0.0.1"));
    }

    [Fact]
    public void The_installer_starts_dockhub_again_after_a_silent_update()
    {
        string script = File.ReadAllText(Path.Combine(TestEnvironment.RepositoryRoot, "installer", "DockHub.iss"));
        Assert.Contains("skipifnotsilent runasoriginaluser", script);
        Assert.Contains("--startup " + App.UpdatedArgument, script);
    }

    [Fact]
    public void Updates_are_checked_every_hour() => Assert.Equal(TimeSpan.FromHours(1), UpdateService.CheckInterval);

    [Theory]
    [InlineData(null, true)]
    [InlineData(-30, false)]
    [InlineData(-60, true)]
    [InlineData(-600, true)]
    [InlineData(5, true)] // the clock went back: check rather than wait
    public void A_check_after_waking_runs_only_when_one_is_due(int? minutesAgo, bool due)
    {
        var now = new DateTime(2026, 12, 16, 9, 0, 0);
        DateTime? last = minutesAgo is { } m ? now.AddMinutes(m) : null;
        Assert.Equal(due, UpdateService.IsCheckDue(last, now, TimeSpan.FromHours(1)));
    }
}
