using DockHub.Core.Start;

namespace DockHub.Core.Tests;

public class StartSuggestTests
{
    private static readonly TimeSpan Offset = TimeSpan.FromHours(3);
    private static StartApp App(string id) => new(id, id, StartCategory.Other);

    [Fact]
    public void Suggests_apps_used_at_this_time_of_day()
    {
        // Wednesday 09:15; mail was opened at about nine on the days before, the game at night.
        var now = new DateTimeOffset(2026, 12, 16, 9, 15, 0, Offset);
        var opens = new List<StartOpen>();
        for (int d = 1; d <= 4; d++)
        {
            StartSuggest.Record(opens, "mail", now.AddDays(-d).AddMinutes(-20));
            StartSuggest.Record(opens, "game", now.AddDays(-d).AddHours(12));
        }
        var apps = new[] { App("mail"), App("game"), App("notes") };
        Assert.Equal(["mail"], StartSuggest.ForNow(opens, apps, now, 4, []).Select(a => a.Id));
        Assert.Empty(StartSuggest.ForNow(opens, apps, now, 4, ["mail"]));
    }

    [Fact]
    public void Too_little_history_suggests_nothing_and_old_openings_fade()
    {
        var now = new DateTimeOffset(2026, 12, 16, 9, 0, 0, Offset);
        var opens = new List<StartOpen> { new("mail", now.AddDays(-1)), new("mail", now.AddDays(-2)) };
        Assert.Empty(StartSuggest.ForNow(opens, [App("mail")], now, 4, []));
        var old = Enumerable.Range(1, 6).Select(d => new StartOpen("mail", now.AddDays(-90 - d))).ToList();
        Assert.Empty(StartSuggest.ForNow(old, [App("mail")], now, 4, []));
    }

    [Fact]
    public void Around_midnight_counts_both_sides()
    {
        var now = new DateTimeOffset(2026, 12, 16, 23, 50, 0, Offset);
        var opens = Enumerable.Range(1, 4).Select(d => new StartOpen("player", now.AddDays(-d).AddMinutes(30))).ToList();
        Assert.Single(StartSuggest.ForNow(opens, [App("player")], now, 4, []));
    }

    [Fact]
    public void Keeps_the_latest_openings_only()
    {
        var opens = new List<StartOpen>();
        var at = DateTimeOffset.UnixEpoch;
        for (int i = 0; i < StartSuggest.Keep + 10; i++) StartSuggest.Record(opens, "a" + i, at.AddMinutes(i));
        Assert.Equal(StartSuggest.Keep, opens.Count);
        Assert.Equal("a10", opens[0].Id);
    }

    [Fact]
    public void Recent_items_newest_first_by_their_names()
    {
        var day = new DateTime(2026, 12, 1);
        var items = RecentItems.From(
        [
            (@"C:\R\report.docx.lnk", day.AddHours(1)),
            (@"C:\R\Photos.lnk", day.AddHours(3)),
            (@"C:\R\desktop.ini", day.AddHours(5)),
            (@"C:\R\REPORT.docx.lnk", day.AddHours(2)),
            (@"C:\R\old.txt.lnk", day),
        ], 2);
        Assert.Equal(["Photos", "REPORT.docx"], items.Select(i => i.Name));
    }
}
