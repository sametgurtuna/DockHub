using System.Text.Json.Nodes;
using DockHub.Core.Settings;

namespace DockHub.Core.Tests;

public class SessionFileTests
{
    [Fact]
    public void A_taskbar_1x_left_hidden_is_seen_and_its_other_fields_survive()
    {
        using var home = new TempHome();
        // As 1.x writes it after a crash while the taskbar was hidden.
        File.WriteAllText(home.Paths.Session, """
            {
              "taskbarHidden": true,
              "originalTaskbarState": 2,
              "runningSince": "2026-12-17T21:04:11.123+03:00",
              "cleanExit": false,
              "recentCrashes": ["2026-12-17T21:10:00+03:00"],
              "autoRestartOff": false
            }
            """);
        var session = new SessionFile(home.Paths.Session);

        Assert.Equal(2, session.HiddenTaskbarState);
        Assert.True(session.LastEndedUnexpectedly);

        session.TaskbarRestored();
        Assert.Null(session.HiddenTaskbarState);
        var root = JsonNode.Parse(File.ReadAllText(home.Paths.Session))!.AsObject();
        Assert.False(root["taskbarHidden"]!.GetValue<bool>());
        Assert.Single(root["recentCrashes"]!.AsArray());
    }

    [Fact]
    public void A_clean_run_is_recorded_as_one()
    {
        using var home = new TempHome();
        var session = new SessionFile(home.Paths.Session);
        Assert.False(session.LastEndedUnexpectedly);

        session.Started(new DateTimeOffset(2026, 12, 18, 2, 0, 0, TimeSpan.Zero));
        session.TaskbarHidden(0);
        Assert.True(new SessionFile(home.Paths.Session).LastEndedUnexpectedly);
        Assert.Equal(0, session.HiddenTaskbarState);

        session.TaskbarRestored();
        session.Ended();
        Assert.False(session.LastEndedUnexpectedly);
        Assert.Null(session.HiddenTaskbarState);
    }

    [Fact]
    public void A_broken_file_reads_as_empty_and_is_replaced()
    {
        using var home = new TempHome();
        File.WriteAllText(home.Paths.Session, "{ not json");
        var session = new SessionFile(home.Paths.Session);
        Assert.Null(session.HiddenTaskbarState);
        session.TaskbarHidden(1);
        Assert.Equal(1, new SessionFile(home.Paths.Session).HiddenTaskbarState);
    }
}
