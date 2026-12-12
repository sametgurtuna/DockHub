using CustomDock.Core;

namespace CustomDock.Tests;

public class AstronomyTests
{
    private static readonly TimeZoneInfo Istanbul = TimeZoneInfo.CreateCustomTimeZone("tr", TimeSpan.FromHours(3), "TR", "TR");
    private static readonly TimeZoneInfo London = TimeZoneInfo.CreateCustomTimeZone("gmt", TimeSpan.Zero, "GMT", "GMT");

    private static void Near(DateTime expected, DateTime? actual, double minutes)
    {
        Assert.NotNull(actual);
        Assert.True(Math.Abs((actual!.Value - expected).TotalMinutes) <= minutes, $"Expected about {expected:g}, got {actual:g}");
    }

    [Fact]
    public void Sunrise_and_sunset_match_the_almanac()
    {
        var summer = Astronomy.SunDay(new DateOnly(2026, 6, 21), 41.0138, 28.9497, Istanbul);
        Near(new DateTime(2026, 6, 21, 5, 32, 0), summer.Sunrise, 4);
        Near(new DateTime(2026, 6, 21, 20, 39, 0), summer.Sunset, 4);
        Assert.InRange(summer.DayLength.TotalHours, 15, 15.3);

        var winter = Astronomy.SunDay(new DateOnly(2026, 12, 21), 51.5074, -0.1278, London);
        Near(new DateTime(2026, 12, 21, 8, 4, 0), winter.Sunrise, 4);
        Near(new DateTime(2026, 12, 21, 15, 53, 0), winter.Sunset, 4);
        Assert.True(winter.Dawn < winter.Sunrise && winter.Sunrise < winter.GoldenMorningEnd && winter.GoldenMorningEnd < winter.Noon);
        Assert.True(winter.Noon < winter.GoldenEveningStart && winter.GoldenEveningStart < winter.Sunset && winter.Sunset < winter.Dusk);
    }

    [Fact]
    public void Polar_night_has_no_sunrise()
    {
        var night = Astronomy.SunDay(new DateOnly(2026, 12, 21), 69.65, 18.96, TimeZoneInfo.CreateCustomTimeZone("cet", TimeSpan.FromHours(1), "CET", "CET"));
        Assert.Null(night.Sunrise);
        Assert.Null(night.Sunset);
        Assert.Equal(TimeSpan.Zero, night.DayLength);
    }

    [Fact]
    public void Full_and_new_moons_fall_on_the_right_days()
    {
        // The total lunar eclipse of 3 March 2026 (full moon 11:38 UTC) and the solar eclipse of 12 August 2026 (new moon 17:37 UTC).
        Near(new DateTime(2026, 3, 3, 11, 38, 0), Astronomy.NextMoonPhase(new DateTime(2026, 2, 25, 0, 0, 0, DateTimeKind.Utc), 180), 180);
        Near(new DateTime(2026, 8, 12, 17, 37, 0), Astronomy.NextMoonPhase(new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc), 0), 180);
        Assert.InRange(Astronomy.Moon(new DateTime(2026, 3, 3, 11, 38, 0, DateTimeKind.Utc)).Illumination, 0.99, 1.0);
        Assert.Equal(MoonPhaseName.Full, Astronomy.Moon(new DateTime(2026, 3, 3, 11, 38, 0, DateTimeKind.Utc)).Name);
        Assert.Equal(MoonPhaseName.New, Astronomy.Moon(new DateTime(2026, 8, 12, 17, 37, 0, DateTimeKind.Utc)).Name);
        var waxing = Astronomy.Moon(new DateTime(2026, 8, 16, 0, 0, 0, DateTimeKind.Utc));
        Assert.True(waxing.Waxing);
        Assert.Equal(MoonPhaseName.WaxingCrescent, waxing.Name);
    }

    [Fact]
    public void Outer_planets_are_opposite_the_sun_at_opposition()
    {
        Assert.True(Astronomy.Elongation(Planet.Jupiter, new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc)) > 175);
        Assert.True(Astronomy.Elongation(Planet.Saturn, new DateTime(2025, 9, 21, 0, 0, 0, DateTimeKind.Utc)) > 175);
        Assert.True(Astronomy.Elongation(Planet.Mars, new DateTime(2025, 1, 16, 0, 0, 0, DateTimeKind.Utc)) > 172);
        // Venus and Mercury never stray far from the sun.
        for (int day = 0; day < 365; day += 15)
        {
            var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(day);
            Assert.True(Astronomy.Elongation(Planet.Venus, t) < 48);
            Assert.True(Astronomy.Elongation(Planet.Mercury, t) < 29);
        }
    }

    [Fact]
    public void A_planet_at_opposition_is_up_tonight()
    {
        var planets = Astronomy.VisiblePlanets(new DateTime(2026, 1, 10, 18, 0, 0), 41.0138, 28.9497, Istanbul);
        var jupiter = Assert.Single(planets, p => p.Planet == Planet.Jupiter);
        Assert.True(jupiter.Position.Altitude > 40);
    }

    [Fact]
    public void Directions_and_sky_events()
    {
        Assert.Equal("N", Astronomy.Direction(359));
        Assert.Equal("E", Astronomy.Direction(91));
        Assert.Equal("SW", Astronomy.Direction(225));
        var events = Astronomy.UpcomingEvents(new DateOnly(2026, 12, 12), 3);
        Assert.Equal(new DateTime(2026, 12, 14), events[0].Date);
        Assert.Equal("Geminids", events[0].Name);
        Assert.All(events.Zip(events.Skip(1)), pair => Assert.True(pair.First.Date <= pair.Second.Date));
    }
}

public class FeedParserTests
{
    [Fact]
    public void Reads_rss_newest_first()
    {
        const string xml = """
            <?xml version="1.0"?>
            <rss version="2.0"><channel><title>Tech &amp; more</title>
              <item><title>Old</title><link>https://example.com/old</link><pubDate>Fri, 11 Dec 2026 08:00:00 GMT</pubDate></item>
              <item><title><![CDATA[New <b>story</b>]]></title><link>https://example.com/new</link><pubDate>Sat, 12 Dec 2026 15:04:05 +0300</pubDate>
                <description>&lt;p&gt;Hello&lt;/p&gt;</description></item>
              <item><title>No link</title></item>
              <item><title>Bad link</title><link>javascript:alert(1)</link></item>
            </channel></rss>
            """;
        var (title, items) = FeedParser.Parse(xml)!.Value;
        Assert.Equal("Tech & more", title);
        Assert.Equal(new[] { "New story", "Old" }, items.Select(i => i.Title));
        Assert.Equal(new DateTime(2026, 12, 12, 12, 4, 5, DateTimeKind.Utc), items[0].Published);
        Assert.Equal("Hello", items[0].Summary);
        Assert.Equal("Tech & more", items[0].Source);
    }

    [Fact]
    public void Reads_atom_and_rdf()
    {
        const string atom = """
            <feed xmlns="http://www.w3.org/2005/Atom"><title>Blog</title>
              <entry><title>Post</title><link rel="alternate" href="https://blog.example/post"/><updated>2026-12-10T10:00:00Z</updated></entry>
            </feed>
            """;
        var parsed = FeedParser.Parse(atom)!.Value;
        Assert.Equal("Post", Assert.Single(parsed.Items).Title);
        Assert.Equal("https://blog.example/post", parsed.Items[0].Link);

        const string rdf = """
            <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#" xmlns="http://purl.org/rss/1.0/" xmlns:dc="http://purl.org/dc/elements/1.1/">
              <channel><title>Old school</title></channel>
              <item><title>Item</title><link>https://old.example/1</link><dc:date>2026-12-01T00:00:00Z</dc:date></item>
            </rdf:RDF>
            """;
        Assert.Equal("Old school", FeedParser.Parse(rdf)!.Value.Title);
        Assert.Null(FeedParser.Parse("<html><body>not a feed</body></html>"));
        Assert.Null(FeedParser.Parse("not xml at all"));
    }

    [Fact]
    public void Finds_the_feed_of_a_page()
    {
        const string html = """
            <html><head><link rel="stylesheet" href="/a.css">
            <link rel="alternate" type="application/rss+xml" title="RSS" href="/feed.xml">
            <link type='application/atom+xml' rel='alternate' href='https://cdn.example/atom'>
            </head></html>
            """;
        var feeds = FeedParser.Discover(html, new Uri("https://news.example/section/"));
        Assert.Equal(new[] { "https://news.example/feed.xml", "https://cdn.example/atom" }, feeds);
        Assert.True(FeedParser.LooksLikeFeed("<?xml version=\"1.0\"?><rss>"));
        Assert.False(FeedParser.LooksLikeFeed("<!doctype html><html>"));
    }

    [Fact]
    public void Merges_feeds_without_duplicates()
    {
        var a = new[] { new FeedItem("A", "https://x/1", new DateTime(2026, 1, 2), "X", null), new FeedItem("B", "https://x/2", new DateTime(2026, 1, 1), "X", null) };
        var b = new[] { new FeedItem("A again", "https://X/1", new DateTime(2026, 1, 3), "Y", null), new FeedItem("C", "https://y/3", null, "Y", null) };
        var merged = FeedParser.Merge(new[] { a, b }, 10);
        Assert.Equal(3, merged.Count);
        Assert.Equal("C", merged[^1].Title);
        Assert.Contains(FeedParser.SuggestionsFor("tr"), s => s.Language == "tr");
        Assert.Contains(FeedParser.SuggestionsFor("tr"), s => s.Language == "en");
    }
}

public class InfoMathTests
{
    [Fact]
    public void Air_quality_bands()
    {
        Assert.Equal(0, AirMath.EuropeanBand(12));
        Assert.Equal(2, AirMath.EuropeanBand(45));
        Assert.Equal(5, AirMath.EuropeanBand(130));
        Assert.Equal(0, AirMath.UsBand(50));
        Assert.Equal(2, AirMath.UsBand(120));
        Assert.Equal(3, AirMath.PollenBand(150));
        Assert.Equal("Moderate", AirMath.EuropeanName(2));
    }

    [Fact]
    public void Price_alarm_rings_once_when_crossed()
    {
        Assert.False(PriceAlarm.Crossed(null, 110, 100, above: true));
        Assert.True(PriceAlarm.Crossed(99, 101, 100, above: true));
        Assert.False(PriceAlarm.Crossed(101, 105, 100, above: true));
        Assert.True(PriceAlarm.Crossed(101, 99, 100, above: false));
        Assert.False(PriceAlarm.Crossed(99, 98, 100, above: false));
    }

    [Fact]
    public void Yearly_days_and_countdowns()
    {
        var today = new DateOnly(2026, 12, 12);
        Assert.Equal(new DateOnly(2026, 12, 12), DayMath.NextYearly(today, 12, 12));
        Assert.Equal(new DateOnly(2027, 3, 1), DayMath.NextYearly(today, 3, 1));
        Assert.Equal(new DateOnly(2027, 2, 28), DayMath.NextYearly(today, 2, 29));
        Assert.Equal(19, DayMath.DaysUntil(today, new DateOnly(2026, 12, 31)));
        Assert.Equal(30, DayMath.Turns(1997, new DateOnly(2027, 3, 1)));
        Assert.Null(DayMath.Turns(null, new DateOnly(2027, 3, 1)));
    }

    [Fact]
    public void Dice_and_wheel()
    {
        var random = new Random(1);
        var dice = Chance.Dice(random, 3);
        Assert.Equal(3, dice.Length);
        Assert.All(dice, d => Assert.InRange(d, 1, 6));
        Assert.Equal(new[] { "Pizza", "Sushi", "Kebab" }, Chance.Options("Pizza, Sushi\n\nKebab"));
        for (int count = 2; count <= 8; count++)
            for (int index = 0; index < count; index++)
                Assert.Equal(index, Chance.SliceAt(Chance.WheelAngle(index, count, 5, 0.3), count));
    }

    [Fact]
    public void Reads_an_espn_scoreboard()
    {
        const string json = """
            {"events":[
              {"id":"1","date":"2026-12-12T17:00Z","status":{"type":{"state":"in","shortDetail":"63'"}},
               "competitions":[{"competitors":[
                 {"homeAway":"home","score":"2","team":{"displayName":"Galatasaray","abbreviation":"GAL"}},
                 {"homeAway":"away","score":"1","team":{"displayName":"Fenerbahçe","abbreviation":"FEN"}}]}]},
              {"id":"2","date":"2026-12-13T19:45Z","status":{"type":{"state":"pre","shortDetail":"Sun 7:45 PM"}},
               "competitions":[{"competitors":[
                 {"homeAway":"away","score":"0","team":{"displayName":"Beşiktaş","abbreviation":"BJK"}},
                 {"homeAway":"home","score":"0","team":{"displayName":"Trabzonspor","abbreviation":"TS"}}]}]}
            ]}
            """;
        var matches = SportsParser.Scoreboard(json, "tur.1");
        Assert.Equal(2, matches.Count);
        Assert.Equal(MatchState.Live, matches[0].State);
        Assert.Equal((2, 1), (matches[0].HomeScore, matches[0].AwayScore));
        Assert.Null(matches[1].HomeScore);
        Assert.Equal("Trabzonspor", matches[1].Home);
        Assert.True(matches[0].Involves(new[] { "fenerbahce" }));
        Assert.True(matches[1].Involves(new[] { "BJK" }));
        Assert.False(matches[1].Involves(new[] { "Galatasaray" }));
        Assert.True(SportsParser.Scored(matches[0] with { HomeScore = 1 }, matches[0]));
        Assert.False(SportsParser.Scored(null, matches[0]));
    }

    [Fact]
    public void Reads_formula_one_data()
    {
        const string schedule = """
            {"MRData":{"RaceTable":{"Races":[
              {"round":"2","raceName":"Saudi Arabian Grand Prix","date":"2027-03-14","time":"17:00:00Z","Circuit":{"circuitName":"Jeddah","Location":{"country":"Saudi Arabia"}}},
              {"round":"1","raceName":"Australian Grand Prix","date":"2027-03-07","time":"04:00:00Z","Circuit":{"circuitName":"Albert Park","Location":{"country":"Australia"}}}]}}}
            """;
        var races = SportsParser.Schedule(schedule);
        Assert.Equal("Australian Grand Prix", races[0].Name);
        Assert.Equal(new DateTime(2027, 3, 7, 4, 0, 0, DateTimeKind.Utc), races[0].Start);

        const string results = """
            {"MRData":{"RaceTable":{"Races":[{"raceName":"Abu Dhabi Grand Prix","Results":[
              {"Driver":{"givenName":"Lando","familyName":"Norris"}},{"Driver":{"givenName":"Max","familyName":"Verstappen"}},
              {"Driver":{"givenName":"Oscar","familyName":"Piastri"}},{"Driver":{"givenName":"Charles","familyName":"Leclerc"}}]}]}}}
            """;
        var last = SportsParser.LastResult(results)!;
        Assert.Equal(new[] { "Lando Norris", "Max Verstappen", "Oscar Piastri" }, last.Podium);

        const string standings = """
            {"MRData":{"StandingsTable":{"StandingsLists":[{"DriverStandings":[
              {"position":"1","points":"423","Driver":{"givenName":"Lando","familyName":"Norris"},"Constructors":[{"name":"McLaren"}]}]}]}}}
            """;
        var leader = Assert.Single(SportsParser.Standings(standings));
        Assert.Equal((1, "Lando Norris", "McLaren", 423.0), (leader.Position, leader.Driver, leader.Team, leader.Points));
    }
}
