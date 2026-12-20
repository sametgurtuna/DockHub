using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Protocol;
using DockHub.Core.Designer;
using DockHub.Widgets.Runtime;

namespace DockHub.Widgets.Tests;

public class DesignTests : IDisposable
{
    private static readonly JsonNode Sample = JsonNode.Parse("""{"main":{"temp":14.25,"city":"Moda"},"items":[{"v":3},{"v":5}],"at":1766246400,"ok":true}""")!;
    private static readonly DateTime Noon = new(2026, 12, 20, 12, 5, 0);

    private readonly string _data = Path.Combine(Path.GetTempPath(), "dockhub-design-" + Guid.NewGuid().ToString("N"));
    private readonly ConcurrentQueue<JsonObject> _sent = new();
    private readonly WidgetRunner _runner;

    public DesignTests() => _runner = new WidgetRunner(_sent.Enqueue);

    public void Dispose()
    {
        _runner.Dispose();
        try { Directory.Delete(_data, recursive: true); } catch (IOException) { }
    }

    private static List<string> Texts(JsonNode? node)
    {
        var all = new List<string>();
        void Walk(JsonNode? n)
        {
            if (n is JsonObject o)
            {
                if (o["text"] is JsonValue v && v.TryGetValue(out string? s)) all.Add(s);
                foreach (var p in o) Walk(p.Value);
            }
            else if (n is JsonArray a)
                foreach (var c in a) Walk(c);
        }
        Walk(node);
        return all;
    }

    [Fact]
    public void Templates_read_paths_formats_and_the_clock()
    {
        var c = CultureInfo.InvariantCulture;
        Assert.Equal("14.25 °C in Moda", DesignView.Fill("{main.temp} °C in {main.city}", Sample, Noon, c));
        Assert.Equal("14.3", DesignView.Fill("{main.temp|0.0}", Sample, Noon, c));
        Assert.Equal("MODA", DesignView.Fill("{ main.city | upper }", Sample, Noon, c));
        Assert.Equal("5 of 2", DesignView.Fill("{items.1.v} of {items.length}", Sample, Noon, c));
        Assert.Equal("true -", DesignView.Fill("{ok} {nope.x}", Sample, Noon, c));
        Assert.Equal("12:05", DesignView.Fill("{@time}", null, Noon, c));
        Assert.Equal("Sunday", DesignView.Fill("{@weekday}", null, Noon, c));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1766246400).LocalDateTime.ToString("d", c), DesignView.Fill("{at|date}", Sample, Noon, c));
        Assert.Equal("{open", DesignView.Fill("{open", Sample, Noon, c));
        // Only number patterns are formats; anything else shows the value as it is.
        Assert.Equal("14.25", DesignView.Fill("{main.temp|C99}", Sample, Noon, c));
        Assert.Equal(14.25, DesignView.Number("{main.temp|0}", Sample, Noon));
        Assert.Contains(("main.temp", "14.25"), DesignView.Paths(Sample));
        Assert.Contains(("items.0.v", "3"), DesignView.Paths(Sample));
    }

    [Fact]
    public void Designs_are_checked_and_travel_as_share_codes()
    {
        var design = new WidgetDesign("Weather", "https://design.test/w", 10, "row", "E706",
            [new("text", "{main.temp|0}°", "title", "accent", 100), new("bar", "{main.temp}", "body", "good", 40), new("spark", "{main.temp}", "body", "default", 100)]);
        string code = design.ShareCode();
        Assert.StartsWith(WidgetDesign.SharePrefix, code);
        Assert.DoesNotContain('/', code[WidgetDesign.SharePrefix.Length..]);
        var back = WidgetDesign.FromShareCode(code, out _)!;
        Assert.Equal(design.ToJson().ToJsonString(), back.ToJson().ToJsonString());
        Assert.NotNull(WidgetDesign.FromShareCode(design.ToJson().ToJsonString(), out _));

        Assert.Null(WidgetDesign.FromShareCode("hello", out _));
        Assert.Null(WidgetDesign.FromShareCode(WidgetDesign.SharePrefix + "!!!", out _));
        foreach (string bad in new[] { "file:///C:/Windows/win.ini", "http://localhost:8080/x", "http://127.0.0.1/", "http://192.168.1.1/admin", "http://10.0.0.2/",
            "http://[::1]/", "http://router/", "http://nas.local/api", "https://user:pass@example.com/", "ftp://example.com/a" })
            Assert.False(WidgetDesign.SafeUrl(bad, out _), bad);
        Assert.True(WidgetDesign.SafeUrl("https://api.github.com/repos/a/b", out _));
        Assert.True(WidgetDesign.SafeUrl("http://8.8.8.8/x", out _));

        // Cleaned up: too many lines, unknown kinds and tones, long names, odd refresh times.
        var lines = new JsonArray([.. Enumerable.Range(0, 9).Select(i => (JsonNode)new JsonObject { ["kind"] = "laser", ["text"] = "line " + i, ["tone"] = "neon" })]);
        var messy = WidgetDesign.From(new JsonObject { ["name"] = new string('x', 90), ["every"] = 1, ["lines"] = lines, ["glyph"] = "0041" }, out _)!;
        Assert.Equal(WidgetDesign.MaxLines, messy.Lines.Count);
        Assert.All(messy.Lines, l => Assert.Equal(("text", "default"), (l.Kind, l.Tone)));
        Assert.Equal(WidgetDesign.MaxName, messy.Name.Length);
        Assert.Equal(5, messy.Minutes);
        Assert.Null(messy.Glyph);
        Assert.Null(WidgetDesign.From(new JsonObject { ["name"] = "Empty", ["lines"] = new JsonArray() }, out string? why));
        Assert.Equal("no lines", why);
    }

    [Fact]
    public void A_designed_view_passes_the_dock_checks()
    {
        var design = new WidgetDesign("Weather", "https://design.test/w", 10, "row", "E706",
            [new("text", "{main.temp|0}°", "title", "accent", 100), new("bar", "{main.temp}", "body", "good", 40), new("spark", "{main.temp}", "body", "default", 100)]);
        var history = new Dictionary<int, IReadOnlyList<double>> { [2] = [10, 12, 14.25] };
        var (view, width, panel) = DesignView.Build(design, Sample, history, Noon, "Read at 12:05", "Refresh", CultureInfo.InvariantCulture);
        Assert.NotNull(ViewTree.Validate(view, out string? error));
        Assert.Null(error);
        Assert.NotNull(ViewTree.Validate(panel, out error));
        Assert.InRange(width, 40, 260);
        Assert.Contains("14°", Texts(view));
        Assert.Contains("refresh", panel.ToJsonString());
        var (small, smallWidth, _) = DesignView.Build(design, Sample, history, Noon, null, "Refresh", CultureInfo.InvariantCulture, compact: true);
        Assert.NotNull(ViewTree.Validate(small, out _));
        Assert.True(smallWidth <= 56);
    }

    [Fact]
    public void The_store_keeps_only_valid_designs()
    {
        var index = JsonNode.Parse("""
            {"widgets":[
              {"id":"iss","name":"ISS","author":"a","description":"Where the station is","design":{"name":"ISS","url":"https://api.wheretheiss.at/v1/satellites/25544","lines":[{"text":"{latitude|0.0}, {longitude|0.0}"}]}},
              {"id":"iss","name":"Twice","design":{"name":"x","lines":[{"text":"x"}]}},
              {"id":"router","name":"Router","design":{"name":"x","url":"http://192.168.1.1/","lines":[{"text":"x"}]}},
              {"id":"bad id!","name":"Bad","design":{"name":"x","lines":[{"text":"x"}]}},
              {"id":"clock","design":{"name":"Clock","lines":[{"text":"{@time}","style":"title"}]}}
            ]}
            """);
        var entries = DesignStore.Parse(index);
        Assert.Equal(["iss", "clock"], entries.Select(e => e.Id));
        Assert.Equal("Clock", entries[1].Name);
        // DockHub's own store file parses whole.
        string file = Path.Combine(AppContext.BaseDirectory, "store-widgets.json");
        var own = DesignStore.Parse(JsonNode.Parse(File.ReadAllText(file)));
        Assert.True(own.Count >= 5, $"{own.Count} entries");
        Assert.Equal(own.Count, JsonNode.Parse(File.ReadAllText(file))!["widgets"]!.AsArray().Count);
    }

    [Fact]
    public void A_designed_widget_reads_its_address_and_keeps_spark_points()
    {
        var design = new WidgetDesign("Weather", "https://design.test/w", 10, "column", null,
            [new("text", "{main.city}: {main.temp|0}", "body", "default", 100), new("spark", "{main.temp}", "body", "default", 100)]);
        var list = new JsonArray { new JsonObject { ["id"] = "d1", ["type"] = "designed", ["variant"] = "design", ["settings"] = new JsonObject { ["design"] = design.ToJson() } } };
        _runner.Handle(WidgetProtocol.Message(WidgetProtocol.Run, m =>
        {
            m["instances"] = list;
            m["globals"] = new JsonObject { ["timeFormat"] = "System", ["language"] = "English", ["data"] = _data };
        }));
        List<string> seen = [];
        for (int i = 0; i < 500 && !seen.Contains("Kadıköy: 14"); i++)
        {
            Thread.Sleep(20);
            _runner.Drain();
            seen = Texts(_sent.LastOrDefault(m => WidgetProtocol.TypeOf(m) == WidgetProtocol.View)?["root"]);
        }
        Assert.Contains("Kadıköy: 14", seen);
        string file = Path.Combine(_data, "designed-d1.json");
        for (int i = 0; i < 250 && !File.Exists(file); i++) Thread.Sleep(20);
        Assert.Contains("14.25", File.ReadAllText(file));
    }
}
