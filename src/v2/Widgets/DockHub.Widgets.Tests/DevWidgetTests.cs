using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using DockHub.Core.Protocol;
using DockHub.Widgets.BuiltIn;
using DockHub.Widgets.Runtime;

namespace DockHub.Widgets.Tests;

/// <summary>GitHub and Home Assistant read with a token (faked by <see cref="Web.Fake"/>) kept in <see cref="Secrets"/>.</summary>
public class DevWidgetTests : IDisposable
{
    private readonly string _data = Path.Combine(Path.GetTempPath(), "dockhub-dev-" + Guid.NewGuid().ToString("N"));
    private readonly ConcurrentQueue<JsonObject> _sent = new();
    private readonly ConcurrentQueue<(HttpMethod Method, string Url, string? Body)> _asked = new();
    private readonly WidgetRunner _runner;

    public DevWidgetTests()
    {
        Secrets.InMemory = true;
        Web.Fake = Answer;
        _runner = new WidgetRunner(_sent.Enqueue);
    }

    public void Dispose()
    {
        _runner.Dispose();
        Web.Fake = null;
        Secrets.Set("github", null);
        Secrets.Set("homeassistant", null);
        try { Directory.Delete(_data, recursive: true); } catch (IOException) { }
    }

    private (int, string) Answer(HttpMethod method, string url, string? body)
    {
        _asked.Enqueue((method, url, body));
        return url switch
        {
            _ when url.Contains("/notifications", StringComparison.Ordinal) => (200, """
                [{"id":"1","reason":"mention","updated_at":"2026-12-16T10:00:00Z",
                  "subject":{"title":"Docs for the dock","url":"https://api.github.com/repos/acme/dock/issues/7","type":"Issue"},
                  "repository":{"full_name":"acme/dock"}}]
                """),
            _ when url.Contains("review-requested", StringComparison.Ordinal) => (200, """{"items":[]}"""),
            _ when url.Contains("/search/issues", StringComparison.Ordinal) => (200, """
                {"items":[{"number":12,"title":"Fix the dock","html_url":"https://github.com/acme/dock/pull/12",
                  "repository_url":"https://api.github.com/repos/acme/dock","draft":false,"updated_at":"2026-12-16T09:00:00Z"}]}
                """),
            _ when url.EndsWith("/pulls/12", StringComparison.Ordinal) => (200, """{"head":{"sha":"abc"}}"""),
            _ when url.Contains("/check-runs", StringComparison.Ordinal) => (200, """{"check_runs":[{"status":"completed","conclusion":"failure"}]}"""),
            _ when url.EndsWith("/api/states", StringComparison.Ordinal) => (200, """
                [{"entity_id":"light.kitchen","state":"off","attributes":{"friendly_name":"Kitchen"}},
                 {"entity_id":"sensor.outside","state":"7.5","attributes":{"friendly_name":"Outside","unit_of_measurement":"°C"}}]
                """),
            _ when url.Contains("/api/services/", StringComparison.Ordinal) => (200, "[]"),
            _ => (404, ""),
        };
    }

    private static IEnumerable<string> Strings(JsonNode? node, string key)
    {
        if (node is JsonObject o)
        {
            if (o[key] is JsonValue v && v.TryGetValue(out string? s)) yield return s;
            foreach (var p in o)
                foreach (string t in Strings(p.Value, key)) yield return t;
        }
        else if (node is JsonArray a)
            foreach (var c in a)
                foreach (string t in Strings(c, key)) yield return t;
    }

    private JsonObject? Last() => _sent.LastOrDefault(m => WidgetProtocol.TypeOf(m) == WidgetProtocol.View);

    private string All() => Last() is { } v ? string.Join(" | ", Strings(v["root"], "text").Concat(Strings(v["panel"], "text"))) : "";

    private string[] Actions() => Last() is { } v ? [.. Strings(v["root"], "action").Concat(Strings(v["panel"], "action"))] : [];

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

    private void Press(string action, string? text = null)
    {
        _runner.Handle(WidgetProtocol.Message(WidgetProtocol.Action, m =>
        {
            m["id"] = "w1";
            m["action"] = action;
            if (text is not null) m["text"] = text;
        }));
        _runner.Drain();
    }

    [Fact]
    public void GitHub_asks_for_a_token_then_lists_pulls_and_notifications()
    {
        Secrets.Set("github", null);
        Run("github", "status");
        Assert.Contains("personal access token", All());
        Assert.Empty(_asked);

        Press("token", "ghp_" + new string('x', 36));
        Assert.Equal("ghp_" + new string('x', 36), Secrets.Get("github"));
        string all = Until("Docs for the dock");
        Assert.Contains("Fix the dock", all);
        // Every action is a short word, never an address.
        Assert.All(Actions(), a => Assert.True(a.Length <= 40 && !a.Contains('/'), a));
        Assert.Contains("open:0", Actions());
        // The token never reaches the settings.
        Assert.DoesNotContain(_sent, m => m.ToJsonString().Contains("xxxxxxxxxx", StringComparison.Ordinal));

        Press("sign-out");
        Assert.Null(Secrets.Get("github"));
    }

    [Fact]
    public void Home_assistant_shows_the_favorite_and_taps_it()
    {
        Secrets.Set("homeassistant", "t" + new string('k', 40));
        Run("home-assistant", "favorite", new JsonObject { ["url"] = "http://ha.local:8123", ["favorite"] = "light.kitchen", ["entities"] = "light.kitchen, sensor.outside" });
        string all = Until("Kitchen");
        Assert.Contains("Outside", all);
        Assert.All(Actions(), a => Assert.True(a.Length <= 40 && !a.Contains('.'), a));

        Press("favorite-tap");
        for (int i = 0; i < 250 && !_asked.Any(r => r.Method == HttpMethod.Post); i++) { Thread.Sleep(20); _runner.Drain(); }
        var post = Assert.Single(_asked, r => r.Method == HttpMethod.Post);
        Assert.Equal("http://ha.local:8123/api/services/light/toggle", post.Url);
        Assert.Contains("light.kitchen", post.Body);

        // Dropping the sensor by its number keeps only the light.
        string drop = Actions().First(a => a.StartsWith("drop:", StringComparison.Ordinal) && a != Actions().First(b => b.StartsWith("drop:", StringComparison.Ordinal)));
        Press(drop);
        var save = _sent.Last(m => WidgetProtocol.TypeOf(m) == WidgetProtocol.Save);
        Assert.Equal("light.kitchen", save["settings"]!["entities"]!.GetValue<string>());
    }
}

public class AiUsageWidgetTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "dockhub-ai-" + Guid.NewGuid().ToString("N"));
    private readonly ConcurrentQueue<JsonObject> _sent = new();
    private readonly WidgetRunner _runner;

    public AiUsageWidgetTests() => _runner = new WidgetRunner(_sent.Enqueue);

    public void Dispose()
    {
        _runner.Dispose();
        Environment.SetEnvironmentVariable("GEMINI_CLI_HOME", null);
        try { Directory.Delete(_home, true); } catch (IOException) { }
    }

    [Fact]
    public void Gemini_requests_today_are_counted_against_the_daily_limit()
    {
        string chats = Path.Combine(_home, ".gemini", "tmp", "project", "chats");
        Directory.CreateDirectory(chats);
        string now = DateTime.UtcNow.ToString("o");
        File.WriteAllText(Path.Combine(chats, "session-1.jsonl"), string.Join("\n",
            "{\"id\":\"a\",\"timestamp\":\"" + now + "\",\"type\":\"gemini\",\"tokens\":{\"total\":1500}}",
            "{\"id\":\"b\",\"timestamp\":\"" + now + "\",\"type\":\"gemini\",\"tokens\":{\"total\":500}}"));
        Environment.SetEnvironmentVariable("GEMINI_CLI_HOME", _home);
        var list = new JsonArray { new JsonObject { ["id"] = "w1", ["type"] = "ai-usage", ["variant"] = "numbers", ["settings"] = new JsonObject { ["provider"] = "Gemini", ["geminiDailyLimit"] = 10 } } };
        _runner.Handle(WidgetProtocol.Message(WidgetProtocol.Run, m =>
        {
            m["instances"] = list;
            m["globals"] = new JsonObject { ["timeFormat"] = "System", ["language"] = "English", ["data"] = _home };
        }));
        string all = "";
        for (int i = 0; i < 500 && !all.Contains("20%", StringComparison.Ordinal); i++)
        {
            Thread.Sleep(20);
            _runner.Drain();
            all = _sent.LastOrDefault(m => WidgetProtocol.TypeOf(m) == WidgetProtocol.View)?.ToJsonString() ?? "";
        }
        Assert.Contains("20%", all);
        Assert.Contains("2/10", all);
        Assert.Contains("2K", all);
    }
}
