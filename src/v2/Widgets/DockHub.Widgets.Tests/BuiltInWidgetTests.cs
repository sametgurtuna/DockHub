using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Protocol;
using DockHub.Widgets.BuiltIn;
using DockHub.Widgets.Runtime;

namespace DockHub.Widgets.Tests;

/// <summary>Every built-in widget, in every variant and on a side edge, draws a valid view and panel and survives its actions.</summary>
public class BuiltInWidgetTests : IDisposable
{
    private readonly string _data = Path.Combine(Path.GetTempPath(), "dockhub-widgets-" + Guid.NewGuid().ToString("N"));
    private readonly ConcurrentQueue<JsonObject> _sent = new();
    private readonly WidgetRunner _runner;

    public BuiltInWidgetTests() => _runner = new WidgetRunner(_sent.Enqueue);

    public void Dispose()
    {
        _runner.Dispose();
        try { Directory.Delete(_data, recursive: true); } catch (IOException) { }
    }

    private void Run(string type, string variant, bool compact = false, JsonObject? settings = null, string language = "English")
    {
        var list = new JsonArray { new JsonObject { ["id"] = "w1", ["type"] = type, ["variant"] = variant, ["settings"] = settings?.DeepClone() ?? new JsonObject() } };
        _runner.Handle(WidgetProtocol.Message(WidgetProtocol.Run, m =>
        {
            m["instances"] = list;
            m["globals"] = new JsonObject { ["timeFormat"] = "System", ["language"] = language, ["compact"] = compact, ["data"] = _data };
        }));
        _runner.Drain();
    }

    private void Act(string action, string? text = null)
    {
        _runner.Handle(WidgetProtocol.Message(WidgetProtocol.Action, m =>
        {
            m["id"] = "w1";
            m["action"] = action;
            if (text is not null) m["text"] = text;
        }));
        _runner.Drain();
    }

    private JsonObject LastView() => _sent.Where(m => WidgetProtocol.TypeOf(m) == WidgetProtocol.View).Last();

    private List<JsonObject> Errors() => [.. _sent.Where(m => WidgetProtocol.TypeOf(m) == WidgetProtocol.Error)];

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

    private string PanelText() => string.Join(" | ", Texts(LastView()["panel"]));

    public static IEnumerable<object[]> Kinds() => WidgetCatalog.BuiltIn.SelectMany(k => k.Variants.Select(v => new object[] { k.Id, v }));

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Every_variant_draws_on_the_dock_and_on_a_side_edge(string type, string variant)
    {
        foreach (bool compact in new[] { false, true })
            foreach (string language in new[] { "English", "Turkish" })
            {
                _sent.Clear();
                Run(type, variant, compact, language: language);
                Assert.Empty(Errors());
                var view = LastView();
                Assert.NotNull(ViewTree.Validate(view["root"], out string? error));
                Assert.Null(error);
                if (view["panel"] is JsonObject panel) Assert.NotNull(ViewTree.Validate(panel, out _));
                if (compact) Assert.True(view["width"]!.GetValue<double>() <= 56, $"{type} {variant} is {view["width"]} wide on a side edge");
            }
    }

    [Fact]
    public void Countdown_reads_lengths_and_runs()
    {
        Assert.Equal(720, CountdownWidget.ParseLength("12"));
        Assert.Equal(90, CountdownWidget.ParseLength("1:30"));
        Assert.Equal(3600, CountdownWidget.ParseLength("1:00:00"));
        Assert.Null(CountdownWidget.ParseLength("abc"));
        Assert.Null(CountdownWidget.ParseLength("0"));

        Run("countdown", "default");
        Act("x", null);
        _runner.Handle(WidgetProtocol.Message(WidgetProtocol.Action, m => { m["id"] = "w1"; m["action"] = "length"; m["text"] = "2"; }));
        _runner.Drain();
        Assert.Contains("02:00", PanelText());
        Act("toggle");
        Assert.Contains("Pause", PanelText());
        var save = _sent.Last(m => WidgetProtocol.TypeOf(m) == WidgetProtocol.Save);
        Assert.Equal(120, save["settings"]!["seconds"]!.GetValue<int>());
    }

    [Fact]
    public void Stopwatch_counts_laps_and_resets()
    {
        Run("stopwatch", "default");
        Act("toggle");
        Thread.Sleep(30);
        Act("lap");
        Assert.Contains("Lap 1", PanelText());
        Act("reset");
        Assert.DoesNotContain("Lap 1", PanelText());
    }

    [Fact]
    public void Todo_adds_ticks_and_brings_back_in_the_1x_file()
    {
        Run("todo", "list");
        Act("add", "Buy milk");
        Act("add", "Call mom");
        string file = Path.Combine(_data, "todo-w1.json");
        var data = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        var items = data["items"]!.AsArray();
        Assert.Equal(2, items.Count);
        Assert.Contains("Buy milk", PanelText());
        string id = items[0]!["id"]!.GetValue<string>();
        Act("done:" + id);
        Assert.DoesNotContain("| Buy milk", PanelText());
        Assert.Single(JsonNode.Parse(File.ReadAllText(file))!["items"]!.AsArray());
        Act("undo");
        Assert.Equal(2, JsonNode.Parse(File.ReadAllText(file))!["items"]!.AsArray().Count);
    }

    [Fact]
    public void Todo_reads_a_1x_file()
    {
        Directory.CreateDirectory(_data);
        File.WriteAllText(Path.Combine(_data, "todo-w1.json"), """
            { "Items": [ { "Id": "a1", "Text": "From 1.x", "CreatedAt": "2026-01-01T10:00:00", "Due": "2026-01-02T00:00:00" } ] }
            """);
        Run("todo", "list");
        Assert.Contains("From 1.x", PanelText());
        Assert.Contains("From 1.x", string.Join(" ", Texts(LastView()["root"])));
    }

    [Fact]
    public void Notes_add_and_remove_lines()
    {
        Run("notes", "sticky");
        Act("add", "first");
        Act("add", "second");
        Assert.Contains("first", PanelText());
        var note = JsonNode.Parse(File.ReadAllText(Path.Combine(_data, "notes-w1.json")))!;
        Assert.Equal("first\nsecond", note["text"]!.GetValue<string>());
        Act("del:0");
        Assert.DoesNotContain("first", PanelText());
        Act("clear");
        Assert.Contains("Nothing written yet.", PanelText());
    }

    [Fact]
    public void Habits_tick_today_and_count_streaks()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        Assert.Equal(3, HabitsWidget.Streak([today, today.AddDays(-1), today.AddDays(-2), today.AddDays(-4)], today));
        Assert.Equal(2, HabitsWidget.Streak([today.AddDays(-1), today.AddDays(-2)], today));
        Assert.Equal(0, HabitsWidget.Streak([today.AddDays(-2)], today));

        Run("habits", "rings");
        Act("add", "Read");
        var data = JsonNode.Parse(File.ReadAllText(Path.Combine(_data, "habits-w1.json")))!;
        string id = data["habits"]![0]!["id"]!.GetValue<string>();
        Act("tick:" + id);
        Assert.Contains("1 of 1 done today", PanelText());
        Act("tick:" + id);
        Assert.Contains("0 of 1 done today", PanelText());
    }

    [Fact]
    public void Event_countdown_reads_dates_and_counts_days()
    {
        Assert.Equal(("Holiday", new DateOnly(2027, 7, 1)), EventCountdownWidget.Parse("Holiday 2027-07-01", CultureInfo.InvariantCulture));
        Assert.Equal(("Tatil günü", new DateOnly(2027, 7, 1)), EventCountdownWidget.Parse("Tatil günü 1.7.2027", CultureInfo.InvariantCulture));
        Assert.Null(EventCountdownWidget.Parse("2027-07-01", CultureInfo.InvariantCulture));

        Run("event-countdown", "next");
        string day = DateTime.Today.AddDays(10).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Act("add", "Trip " + day);
        Assert.Contains("10 days", PanelText());
        Assert.Contains("10 days", string.Join(" ", Texts(LastView()["root"])));
    }

    [Fact]
    public void Hydration_counts_glasses_in_the_shared_file()
    {
        Run("hydration", "progress");
        Act("add");
        Act("add");
        var state = JsonNode.Parse(File.ReadAllText(Path.Combine(_data, "hydration.json")))!;
        Assert.Equal(2, state["count"]!.GetValue<int>());
        Assert.Contains("2 of 8 glasses", PanelText());
        Act("undo");
        Assert.Contains("1 of 8 glasses", PanelText());
    }

    [Fact]
    public void World_clock_adds_and_removes_cities()
    {
        Assert.Equal("Tokyo Standard Time", WorldClockWidget.Find("tokyo")!.Value.Zone);
        Assert.Equal("Istanbul", WorldClockWidget.Find("ist")!.Value.Label);
        Assert.Null(WorldClockWidget.Find(""));

        Run("world-clock", "multi");
        Assert.Contains("London", PanelText());
        Act("add", "Istanbul");
        Assert.Contains("Istanbul", PanelText());
        Act("remove:0");
        Assert.DoesNotContain("London", PanelText());
    }

    [Fact]
    public void Time_progress_measures_spans()
    {
        var noon = new DateTime(2026, 12, 16, 12, 0, 0);
        Assert.Equal(0.5, TimeProgressWidget.Progress("Day", noon).Share, 3);
        Assert.Equal(TimeSpan.FromHours(12), TimeProgressWidget.Progress("Day", noon).Left);
        // Wednesday noon: two and a half days of a week starting Monday.
        Assert.Equal(2.5 / 7, TimeProgressWidget.Progress("Week", noon).Share, 3);
        Run("time-progress", "bar");
        Act("mode:Year");
        Assert.Equal("Year", _sent.Last(m => WidgetProtocol.TypeOf(m) == WidgetProtocol.Save)["settings"]!["mode"]!.GetValue<string>());
    }

    [Fact]
    public void Chance_rolls_and_spins_the_choices_given()
    {
        Assert.Equal(["a", "b", "c"], ChanceWidget.Options("a, b ,c"));
        Assert.Equal(["a, b", "c"], ChanceWidget.Options("a, b\nc"));
        Run("chance", "text");
        Act("options", "Pizza, Sushi");
        Act("spin");
        string panel = PanelText();
        Assert.True(panel.Contains("🎯 Pizza") || panel.Contains("🎯 Sushi"), panel);
        Act("dice:3");
        Act("roll");
        Assert.Contains("+", string.Join(" ", Texts(LastView()["root"])));
    }

    [Fact]
    public void Focus_moves_to_a_break_and_back()
    {
        Run("focus", "default");
        Assert.Contains("Session 1 of 4", PanelText());
        Act("skip");
        Assert.StartsWith("Break", PanelText());
        Act("skip");
        Assert.Contains("Session 2 of 4", PanelText());
        Act("focus:45");
        Assert.Contains("45:00", PanelText());
    }
}

public class SystemWidgetTests
{
    [Fact]
    public void Health_scores_like_1x()
    {
        Assert.Equal(100, HealthWidget.Score(10, 40, 50, 1));
        Assert.Equal(90, HealthWidget.Score(10, 40, 50, 14));
        Assert.Equal(60, HealthWidget.Score(10, 40, 100, 0));
        Assert.Equal(0, HealthWidget.Score(100, 100, 100, 30));
    }

    [Fact]
    public void Sizes_and_rates_read_well()
    {
        Assert.Equal("500 GB", Machine.Size(500L * 1024 * 1024 * 1024));
        Assert.Equal("1.5 TB", Machine.Size(1536L * 1024 * 1024 * 1024));
        Assert.Equal("12 KB/s", Machine.Rate(12 * 1024));
        Assert.Equal("1.5 MB/s", Machine.Rate(1.5 * 1024 * 1024));
    }
}

public class PetAndPixelsTests
{
    [Fact]
    public void Pet_sprites_pass_the_view_rules_in_every_color_and_pose()
    {
        foreach (bool dog in new[] { false, true })
            foreach (string color in PetWidget.Colors.Keys)
                foreach (bool sit in new[] { false, true })
                {
                    var (rows, palette) = PetWidget.Sprite(dog, color, sit, eyesClosed: sit);
                    Assert.NotNull(ViewTree.Validate(View.Pixels(rows, palette), out string? error));
                    Assert.Null(error);
                }
        Assert.True(PetWidget.Asleep(new DateTime(2026, 12, 20, 2, 0, 0)));
        Assert.False(PetWidget.Asleep(new DateTime(2026, 12, 20, 14, 0, 0)));
    }

    [Theory]
    [InlineData("""{"k":"pixels","rows":["ab","a"],"palette":{}}""", "differ")]
    [InlineData("""{"k":"pixels","rows":[],"palette":{}}""", "rows")]
    [InlineData("""{"k":"pixels","rows":["a<"],"palette":{}}""", "letters")]
    [InlineData("""{"k":"pixels","rows":["ab"],"palette":{"a":"red"}}""", "color")]
    public void Bad_pixels_are_refused(string json, string reason)
    {
        Assert.Null(ViewTree.Validate(System.Text.Json.Nodes.JsonNode.Parse(json), out string? error));
        Assert.Contains(reason, error);
    }

    [Fact]
    public void Pixels_are_cleaned_and_scaled_within_range()
    {
        var clean = ViewTree.Validate(System.Text.Json.Nodes.JsonNode.Parse("""{"k":"pixels","rows":["a.",".a"],"palette":{"a":"#ff00aa"},"scale":9}"""), out _)!;
        Assert.Equal(4, clean["scale"]!.GetValue<double>());
        Assert.Equal("#FF00AA", clean["palette"]!["a"]!.GetValue<string>());
        Assert.Equal(ViewTree.Shape(clean), ViewTree.Shape(ViewTree.Validate(System.Text.Json.Nodes.JsonNode.Parse("""{"k":"pixels","rows":["aa","aa"],"palette":{},"scale":4}"""), out _)!));
    }
}
