using DockHub.Core.Sports;

namespace DockHub.Core.Tests;

public class SportsTests
{
    /// <summary>A real ESPN Süper Lig scoreboard for one day (13 December 2026), cut down to two matches.</summary>
    [Fact]
    public void Reads_a_real_super_lig_day()
    {
        var matches = SportsParser.Scoreboard(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "espn-tur1-2026-12-13.json")), "soccer/tur.1");
        Assert.Equal(2, matches.Count);
        var derby = matches.Single(m => m.Id == "401888223");
        Assert.Equal(("Fenerbahce", "Trabzonspor"), (derby.Home, derby.Away));
        Assert.Equal((3, 1), (derby.HomeScore, derby.AwayScore));
        Assert.Equal(MatchState.Finished, derby.State);
        Assert.Equal(("FEN", "TRAB"), (derby.HomeShort, derby.AwayShort));
        Assert.Equal(new DateTime(2026, 12, 13, 16, 0, 0, DateTimeKind.Utc), derby.Start);

        // ESPN writes Turkish names without their letters, and shortens some.
        Assert.True(derby.Involves(new[] { "Fenerbahçe" }));
        Assert.True(derby.Involves(new[] { "FB" }));
        Assert.True(derby.Involves(new[] { "ts" }));
        var early = matches.Single(m => m.Id == "401888222");
        Assert.Equal("Genclerbirli", early.AwayNick);
        Assert.True(early.Involves(new[] { "Gençlerbirliği" }));
        Assert.False(early.Involves(new[] { "Galatasaray", "Beşiktaş" }));
    }

    [Theory]
    [InlineData("Beşiktaş", "Besiktas")]
    [InlineData("Başakşehir", "Istanbul Basaksehir")]
    [InlineData("Kasımpaşa", "Kasimpasa")]
    [InlineData("Çorum FK", "Çorum FK")]
    [InlineData("GS", "Galatasaray")]
    [InlineData("Man Utd", "Manchester United")]
    [InlineData("Man City", "Manchester City")]
    [InlineData("Köln", "FC Cologne")]
    [InlineData("Bayern München", "Bayern Munich")]
    [InlineData("PSG", "Paris Saint-Germain")]
    [InlineData("Atlético", "Atlético Madrid")]
    [InlineData("Barça", "Barcelona")]
    public void Team_names_match_the_way_people_type_them(string typed, string espn) => Assert.True(SportsParser.Same(typed, espn));

    [Theory]
    [InlineData("Galatasaray", "Fenerbahce")]
    [InlineData("Man Utd", "Manchester City")]
    [InlineData("FB", "Besiktas")]
    public void Different_teams_do_not_match(string typed, string espn) => Assert.False(SportsParser.Same(typed, espn));

    [Fact]
    public void Days_of_the_week_are_refreshed_as_often_as_they_change()
    {
        var today = new DateTime(2026, 12, 13);
        var now = new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
        var keep = TimeSpan.FromMinutes(10);
        Assert.Equal(keep, SportsParser.DayKeep(today, today, null, now, keep));
        Assert.Equal(TimeSpan.FromHours(12), SportsParser.DayKeep(today.AddDays(-2), today, new List<MatchInfo>(), now, keep));
        Assert.Equal(TimeSpan.FromHours(3), SportsParser.DayKeep(today.AddDays(4), today, new List<MatchInfo>(), now, keep));

        // A match still on from last night, or one about to start tomorrow just after midnight, keeps its day fresh.
        var live = new MatchInfo("1", "soccer/tur.1", now.AddHours(-1), MatchState.Live, "80'", "A", "B", 1, 0, null, null);
        Assert.Equal(keep, SportsParser.DayKeep(today.AddDays(-1), today, new[] { live }, now, keep));
        var soon = live with { State = MatchState.Scheduled, Start = now.AddHours(2) };
        Assert.Equal(keep, SportsParser.DayKeep(today.AddDays(1), today, new[] { soon }, now, keep));
    }
}
