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
}
