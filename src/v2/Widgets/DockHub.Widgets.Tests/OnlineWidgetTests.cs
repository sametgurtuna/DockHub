using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using DockHub.Core.Protocol;
using DockHub.Widgets.BuiltIn;
using DockHub.Widgets.Runtime;

namespace DockHub.Widgets.Tests;

/// <summary>Sample answers for every address the online widgets read, so no test touches the network.</summary>
internal static class Samples
{
    [ModuleInitializer]
    internal static void Install() => Net.Fake = Answer;

    public static byte[]? Answer(string url)
    {
        string? text = url switch
        {
            _ when url.StartsWith("https://api.open-meteo.com/", StringComparison.Ordinal) => Weather,
            _ when url.StartsWith("https://air-quality-api.open-meteo.com/", StringComparison.Ordinal) => """{"current":{"european_aqi":42,"us_aqi":61,"pm2_5":9.5,"pm10":18.1,"ozone":60}}""",
            _ when url.StartsWith("https://geocoding-api.open-meteo.com/", StringComparison.Ordinal) => """{"results":[{"name":"Ankara","latitude":39.92,"longitude":32.85,"country":"Türkiye","country_code":"TR"}]}""",
            _ when url.StartsWith("https://api.coingecko.com/", StringComparison.Ordinal) => Coins,
            _ when url.StartsWith("https://api.frankfurter.dev/", StringComparison.Ordinal) => """{"base":"USD","rates":{"2026-12-17":{"TRY":34.0,"EUR":0.95},"2026-12-18":{"TRY":34.34,"EUR":0.94}}}""",
            _ when url.StartsWith("https://stooq.com/", StringComparison.Ordinal) => "Date,Open,High,Low,Close,Volume\n2026-12-17,200,202,199,200,1000\n2026-12-18,201,205,200,204,1200\n",
            _ when url.StartsWith("https://date.nager.at/", StringComparison.Ordinal) => Holidays(url),
            _ when url.StartsWith("https://site.api.espn.com/", StringComparison.Ordinal) => Scoreboard(url),
            _ when url.StartsWith("https://api.jolpi.ca/", StringComparison.Ordinal) => FormulaOne(url),
            _ when url.StartsWith("https://design.test/", StringComparison.Ordinal) => """{"main":{"temp":14.25,"city":"Kadıköy"},"items":[{"v":3},{"v":5}],"at":1766246400,"ok":true}""",
            _ when url.EndsWith(".ics", StringComparison.Ordinal) => Ics,
            _ when url.StartsWith("http", StringComparison.Ordinal) => Rss,
            _ => null,
        };
        return text is null ? null : Encoding.UTF8.GetBytes(text);
    }

    private static string Weather
    {
        get
        {
            var now = DateTime.Now;
            string hours = string.Join(",", Enumerable.Range(0, 13).Select(i => "\"" + now.AddHours(i).ToString("yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture) + "\""));
            string days = string.Join(",", Enumerable.Range(0, 6).Select(i => "\"" + now.AddDays(i).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "\""));
            return $$$"""
                {"current":{"temperature_2m":12.4,"apparent_temperature":10.9,"weather_code":2,"is_day":1,"relative_humidity_2m":71,"wind_speed_10m":14.2},
                 "hourly":{"time":[{{{hours}}}],"temperature_2m":[12,12,13,13,12,11,10,9,9,8,8,7,7],"weather_code":[2,2,3,3,61,61,3,3,2,1,1,0,0],"is_day":[1,1,1,1,1,0,0,0,0,0,0,0,0]},
                 "daily":{"time":[{{{days}}}],"temperature_2m_max":[14,15,13,11,12,16],"temperature_2m_min":[6,7,5,4,6,8],"weather_code":[2,3,61,71,1,0],"precipitation_probability_max":[10,20,80,60,5,0]}}
                """;
        }
    }

    private const string Coins = """
        [{"symbol":"btc","current_price":97000.5,"price_change_percentage_24h":2.1,"sparkline_in_7d":{"price":[90000,92000,95000,97000]}},
         {"symbol":"eth","current_price":3400.25,"price_change_percentage_24h":-1.4,"sparkline_in_7d":{"price":[3500,3450,3400]}},
         {"symbol":"sol","current_price":0.5,"price_change_percentage_24h":null}]
        """;

    private static string Holidays(string url)
    {
        int year = int.Parse(url.Split('/')[^2], CultureInfo.InvariantCulture);
        var soon = DateTime.Today.AddDays(3);
        return $$"""
            [{"date":"{{year}}-01-01","localName":"Yılbaşı","name":"New Year's Day"},
             {"date":"{{year}}-01-01","localName":"Yılbaşı","name":"New Year's Day"},
             {"date":"{{(soon.Year == year ? soon : new DateTime(year, 6, 1)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}}","localName":"Test Bayramı","name":"Test Day"}]
            """;
    }

    /// <summary>ESPN's scoreboard for one day: today Galatasaray plays live, other days have nothing.</summary>
    private static string Scoreboard(string url)
    {
        if (!url.EndsWith("dates=" + DateTime.Today.ToString("yyyyMMdd", CultureInfo.InvariantCulture), StringComparison.Ordinal)) return """{"events":[]}""";
        string start = DateTime.UtcNow.AddMinutes(-30).ToString("yyyy-MM-dd'T'HH:mm'Z'", CultureInfo.InvariantCulture);
        return $$$"""
            {"events":[{"id":"m1","date":"{{{start}}}","status":{"type":{"state":"in","shortDetail":"34'"}},
              "competitions":[{"competitors":[
                {"homeAway":"home","score":"2","team":{"displayName":"Galatasaray","abbreviation":"GS","shortDisplayName":"Galatasaray"}},
                {"homeAway":"away","score":"1","team":{"displayName":"Fenerbahce","abbreviation":"FEN","shortDisplayName":"Fenerbahce"}}]}]}]}
            """;
    }

    private static string FormulaOne(string url)
    {
        string date = DateTime.UtcNow.AddDays(5).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (url.EndsWith("/current.json", StringComparison.Ordinal))
            return $$$$"""{"MRData":{"RaceTable":{"Races":[{"round":"1","raceName":"Istanbul Grand Prix","date":"{{{{date}}}}","time":"12:00:00Z","Circuit":{"circuitName":"Intercity Istanbul Park","Location":{"country":"Turkey"}}}]}}}""";
        if (url.Contains("driverStandings", StringComparison.Ordinal))
            return """{"MRData":{"StandingsTable":{"StandingsLists":[{"DriverStandings":[{"position":"1","points":"25","Driver":{"givenName":"Ada","familyName":"Lovelace"},"Constructors":[{"name":"Engine"}]}]}]}}}""";
        return """{"MRData":{"RaceTable":{"Races":[{"raceName":"Opening Grand Prix","Results":[{"Driver":{"givenName":"Ada","familyName":"Lovelace"}}]}]}}}""";
    }

    public static string Ics
    {
        get
        {
            string At(DateTime t) => t.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            var soon = DateTime.Now.AddMinutes(40);
            var now = DateTime.Now.AddMinutes(-10);
            return $"""
                BEGIN:VCALENDAR
                VERSION:2.0
                PRODID:-//Test//EN
                BEGIN:VEVENT
                UID:a@test
                DTSTART:{At(soon)}
                DTEND:{At(soon.AddMinutes(30))}
                SUMMARY:Design review
                LOCATION:https://meet.google.com/abc-defg-hij
                END:VEVENT
                BEGIN:VEVENT
                UID:b@test
                DTSTART:{At(now)}
                DTEND:{At(now.AddMinutes(25))}
                SUMMARY:Stand-up
                RRULE:FREQ=DAILY;COUNT=5
                END:VEVENT
                END:VCALENDAR
                """.Replace("\n", "\r\n");
        }
    }

    private const string Rss = """
        <?xml version="1.0" encoding="utf-8"?>
        <rss version="2.0"><channel><title>Sample</title>
        <item><title>First headline</title><link>https://example.com/a</link><pubDate>Fri, 18 Dec 2026 09:00:00 GMT</pubDate></item>
        <item><title>Second headline</title><link>file:///C:/Windows/System32/calc.exe</link></item>
        </channel></rss>
        """;
}

/// <summary>The online widgets read their sources (faked by <see cref="Samples"/>) and draw what they read.</summary>
public class OnlineWidgetTests : IDisposable
{
    private readonly string _data = Path.Combine(Path.GetTempPath(), "dockhub-online-" + Guid.NewGuid().ToString("N"));
    private readonly ConcurrentQueue<JsonObject> _sent = new();
    private readonly WidgetRunner _runner;

    public OnlineWidgetTests() => _runner = new WidgetRunner(_sent.Enqueue);

    public void Dispose()
    {
        _runner.Dispose();
        try { Directory.Delete(_data, recursive: true); } catch (IOException) { }
    }

    private static IEnumerable<string> Texts(JsonNode? node)
    {
        if (node is JsonObject o)
        {
            if (o["text"] is JsonValue v && v.TryGetValue(out string? s)) yield return s;
            foreach (var p in o)
                foreach (string t in Texts(p.Value)) yield return t;
        }
        else if (node is JsonArray a)
            foreach (var c in a)
                foreach (string t in Texts(c)) yield return t;
    }

    private JsonObject? Last() => _sent.LastOrDefault(m => WidgetProtocol.TypeOf(m) == WidgetProtocol.View);

    private string All() => Last() is { } v ? string.Join(" | ", Texts(v["root"]).Concat(Texts(v["panel"]))) : "";

    /// <summary>Lets the widget's background reads come back, until its view says <paramref name="what"/>.</summary>
    private string Until(string what)
    {
        for (int i = 0; i < 500 && !All().Contains(what, StringComparison.Ordinal); i++)
        {
            Thread.Sleep(20);
            _runner.Drain();
        }
        return All();
    }

    private void Run(string type, string variant, JsonObject? settings = null)
    {
        var list = new JsonArray { new JsonObject { ["id"] = "w1", ["type"] = type, ["variant"] = variant, ["settings"] = settings ?? new JsonObject() } };
        _runner.Handle(WidgetProtocol.Message(WidgetProtocol.Run, m =>
        {
            m["instances"] = list;
            m["globals"] = new JsonObject { ["timeFormat"] = "System", ["language"] = "English", ["data"] = _data };
        }));
        _runner.Drain();
    }

    private void Input(string action, string text)
    {
        _runner.Handle(WidgetProtocol.Message(WidgetProtocol.Action, m => { m["id"] = "w1"; m["action"] = action; m["text"] = text; }));
        _runner.Drain();
    }

    [Fact]
    public void Weather_shows_the_forecast_and_finds_a_city()
    {
        Run("weather", "hourly");
        Assert.Contains("12°", Until("12°"));
        Input("city", "Ankara");
        Assert.Contains("Ankara", Until("Ankara"));
        var save = _sent.Last(m => WidgetProtocol.TypeOf(m) == WidgetProtocol.Save);
        Assert.Equal(39.92, save["settings"]!["latitude"]!.GetValue<double>(), 2);
    }

    [Fact]
    public void Air_quality_reads_the_index()
    {
        Run("air-quality", "details");
        Assert.Contains("42", Until("42"));
        Assert.Equal(1, AirQualityWidget.Band(25, us: false));
    }

    [Fact]
    public void Crypto_lists_coins_in_order()
    {
        var quotes = CryptoWidget.Parse(JsonNode.Parse(Encoding.UTF8.GetString(Samples.Answer("https://api.coingecko.com/x")!)), ["ETH", "BTC", "DOGE"]);
        Assert.Equal(["ETH", "BTC"], quotes.Select(q => q.Symbol));
        Assert.Equal(-1.4, quotes[0].Change);
        Run("crypto", "list");
        Assert.Contains("BTC", Until("ETH"));
    }

    [Fact]
    public void Currency_takes_the_last_day_and_its_change()
    {
        var quotes = CurrencyWidget.Parse(JsonNode.Parse(Encoding.UTF8.GetString(Samples.Answer("https://api.frankfurter.dev/x")!)), "USD", ["TRY", "EUR", "GBP"]);
        Assert.Equal(2, quotes.Count);
        Assert.Equal("USD/TRY", quotes[0].Symbol);
        Assert.Equal(34.34, quotes[0].Price);
        Assert.Equal(1.0, quotes[0].Change!.Value, 2);
        Run("currency", "single");
        Assert.Contains("USD/TRY", Until("USD/TRY"));
    }

    [Fact]
    public void Stocks_read_stooq_csv()
    {
        Assert.Equal("aapl.us", StocksWidget.StooqSymbol("AAPL"));
        Assert.Equal("^spx", StocksWidget.StooqSymbol("^SPX"));
        Assert.Null(StocksWidget.StooqSymbol("a b"));
        Assert.Null(StocksWidget.Parse("X", "No data"));
        var quote = StocksWidget.Parse("aapl", "Date,Open,High,Low,Close,Volume\n2026-12-18,1,1,1,204,1\n2026-12-17,1,1,1,200,1")!;
        Assert.Equal(204, quote.Price);
        Assert.Equal(2.0, quote.Change!.Value, 2);
        Run("stocks", "list");
        Assert.Contains("MSFT", Until("MSFT"));
    }

    [Fact]
    public void News_lists_headlines()
    {
        Run("news", "ticker", new JsonObject { ["feeds"] = "https://example.com/feed" });
        Assert.Contains("First headline", Until("First headline"));
        // An item whose link is not a web page is left out.
        Assert.DoesNotContain("Second headline", All());
        // A link that is not a web page is never opened.
        _runner.Handle(WidgetProtocol.Message(WidgetProtocol.Action, m => { m["id"] = "w1"; m["action"] = "open:9"; }));
        _runner.Drain();
        Assert.DoesNotContain(_sent, m => WidgetProtocol.TypeOf(m) == WidgetProtocol.Error);
    }

    [Fact]
    public void Holidays_are_listed_once_and_counted_down()
    {
        var days = HolidaysWidget.Parse(JsonNode.Parse(Encoding.UTF8.GetString(Samples.Answer("https://date.nager.at/api/v3/PublicHolidays/2027/TR")!)));
        Assert.Equal(2, days.Count);
        Run("holidays", "next", new JsonObject { ["country"] = "TR" });
        Assert.Contains("Test Bayramı", Until("Test Bayramı"));
    }

    [Fact]
    public void Prayer_times_need_no_network()
    {
        Run("prayer", "next", new JsonObject { ["method"] = "Turkey" });
        string text = All();
        foreach (string name in new[] { "Fajr", "Sunrise", "Dhuhr", "Asr", "Maghrib", "Isha" }) Assert.Contains(name, text);
        _runner.Handle(WidgetProtocol.Message(WidgetProtocol.Action, m => { m["id"] = "w1"; m["action"] = "school:Hanafi"; }));
        _runner.Drain();
        var save = _sent.Last(m => WidgetProtocol.TypeOf(m) == WidgetProtocol.Save);
        Assert.Equal("Hanafi", save["settings"]!["school"]!.GetValue<string>());
    }

    [Fact]
    public void Calendar_reads_ics_with_repeats_and_meeting_links()
    {
        var events = Calendars.Parse(Samples.Ics, DateTime.Today, DateTime.Today.AddDays(8));
        Assert.Contains(events, e => e.Title == "Design review" && e.JoinUrl == "https://meet.google.com/abc-defg-hij");
        Assert.True(events.Count(e => e.Title == "Stand-up") >= 4);
        Assert.Equal(["https://cal.example.com/a.ics"], Calendars.Links("webcal://cal.example.com/a.ics\nfile:///c:/x.ics\n"));
        Run("calendar", "next", new JsonObject { ["feeds"] = "https://cal.example.com/a.ics" });
        Assert.Contains("Design review", Until("Design review"));
    }

    [Fact]
    public void Meetings_follow_the_calendar_widgets_links()
    {
        Run("meetings", "ring", new JsonObject { ["feeds"] = "https://cal.example.com/a.ics" });
        string text = Until("Stand-up");
        Assert.Contains("Stand-up", text);
        Assert.Contains("left", text);
    }

    [Fact]
    public void Scores_follow_a_team_and_formula_one()
    {
        Run("sports", "score", new JsonObject { ["teams"] = "GS" });
        string all = Until("2 - 1");
        Assert.Contains("GS", all);
        Assert.Contains("34'", all);
        Input("teams", "Beşiktaş");
        Assert.Contains("No matches", All());
        _runner.Handle(WidgetProtocol.Message(WidgetProtocol.Action, m => { m["id"] = "w1"; m["action"] = "league:9"; }));
        _runner.Drain();
        Assert.Contains("Istanbul Grand Prix", Until("Istanbul Grand Prix"));
        Assert.Contains("Ada Lovelace", Until("Ada Lovelace"));
    }

    [Fact]
    public void Reminders_add_and_ring()
    {
        var (what, due) = RemindersWidget.Parse("Call mom 18:30", 30, new DateTime(2026, 12, 20, 19, 0, 0));
        Assert.Equal("Call mom", what);
        Assert.Equal(new DateTime(2026, 12, 21, 18, 30, 0), due);
        Assert.Equal(new DateTime(2026, 12, 20, 19, 30, 0), RemindersWidget.Parse("Tea", 30, new DateTime(2026, 12, 20, 19, 0, 0)).Due);

        Directory.CreateDirectory(_data);
        File.WriteAllText(Path.Combine(_data, "reminders.json"), """{"items":[{"id":"r1","text":"Take a break","due":"2020-01-01T10:00:00"}]}""");
        Run("reminders", "list");
        var notify = _sent.Last(m => WidgetProtocol.TypeOf(m) == WidgetProtocol.Notify);
        Assert.Contains("Take a break", notify["title"]!.GetValue<string>());
        Assert.DoesNotContain("Take a break", File.ReadAllText(Path.Combine(_data, "reminders.json")));
        Input("add", "Water the plants");
        Assert.Contains("Water the plants", File.ReadAllText(Path.Combine(_data, "reminders.json")));
    }

    [Fact]
    public void Alarm_rings_next_at_its_time()
    {
        var now = new DateTime(2026, 12, 20, 8, 0, 0);
        Assert.Equal(new DateTime(2026, 12, 21, 7, 30, 0), AlarmWidget.Next(true, TimeSpan.FromHours(7.5), now));
        Assert.Equal(new DateTime(2026, 12, 20, 9, 0, 0), AlarmWidget.Next(true, TimeSpan.FromHours(9), now));
        Assert.Null(AlarmWidget.Next(false, TimeSpan.FromHours(9), now));
        Run("alarm", "default", new JsonObject { ["enabled"] = false, ["time"] = "07:30" });
        Input("time", "6.45");
        var save = _sent.Last(m => WidgetProtocol.TypeOf(m) == WidgetProtocol.Save);
        Assert.Equal("06:45", save["settings"]!["time"]!.GetValue<string>());
        Assert.True(save["settings"]!["enabled"]!.GetValue<bool>());
    }

    [Fact]
    public void Stack_lists_a_folder_newest_first_without_partial_downloads()
    {
        string folder = Path.Combine(_data, "stack");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "old.txt"), "a");
        File.SetLastWriteTime(Path.Combine(folder, "old.txt"), DateTime.Now.AddDays(-2));
        File.WriteAllText(Path.Combine(folder, "new.pdf"), "b");
        File.WriteAllText(Path.Combine(folder, "film.mp4.crdownload"), "c");
        Assert.Equal(["new.pdf", "old.txt"], StackWidget.List(folder, byName: false).Select(f => f.Name));
        Assert.Equal(["new.pdf", "old.txt"], StackWidget.List(folder, byName: true).Select(f => f.Name));
        Run("stack", "details", new JsonObject { ["folder"] = folder });
        Assert.Contains("new.pdf", All());
        Assert.Contains("2 items", All());
    }

    [Fact]
    public void Speed_test_math_and_history()
    {
        Assert.Equal(80, SpeedMath.Mbps(10_000_000, 1), 3);
        Assert.Equal(3, SpeedMath.Median([5, 1, 3]));
        Assert.Equal(2, SpeedMath.Jitter([10, 12, 10]));
        Assert.Equal(800_000, SpeedMath.NextSize(100_000, 0.05, 50_000_000));
        Assert.Equal(50_000_000, SpeedMath.NextSize(40_000_000, 0.5, 50_000_000));
        Directory.CreateDirectory(_data);
        File.WriteAllText(Path.Combine(_data, "speedtest-history.json"), """{"results":[{"at":"2026-12-19T10:00:00","download":245.3,"upload":40.1,"ping":12,"jitter":1.5}]}""");
        Run("speed-test", "details");
        Assert.Contains("↓ 245", All());
    }

    [Fact]
    public void Gpu_load_is_the_busiest_engine_summed_over_processes()
    {
        Assert.Equal(70, GpuWidget.Load([
            ("pid_1_luid_0x0_0xD1B5_phys_0_eng_0_engtype_3D", 40),
            ("pid_2_luid_0x0_0xD1B5_phys_0_eng_0_engtype_3D", 30),
            ("pid_2_luid_0x0_0xD1B5_phys_0_eng_3_engtype_VideoDecode", 10),
        ]));
        Assert.Equal(0, GpuWidget.Load([]));
    }

    [Fact]
    public void Nvidia_smi_lines_are_read()
    {
        var list = TemperatureWidget.ParseSmi("NVIDIA GeForce RTX 4070, 52, 30\nbroken line\nNVIDIA T400, [N/A], [N/A]\n");
        var only = Assert.Single(list);
        Assert.Equal("NVIDIA GeForce RTX 4070", only.Name);
        Assert.Equal(30, only.FanPercent);
        Assert.False(TemperatureWidget.Plausible(0 - 273.15));
    }
}
