using System.Text;
using System.Text.Json.Nodes;
using CustomDock.Core;
using CustomDock.Services;

namespace CustomDock.Tests;

public class ActivityRequestTests
{
    [Fact]
    public void Command_line_start_with_every_option()
    {
        var r = ActivityRequest.FromArguments(new[]
        {
            "activity", "start", "--id", "build", "--title", "Build", "--detail", "Compiling", "--icon", "E7C3",
            "--progress", "40", "--seconds", "600", "--button", "Open=https://example.com/run",
        });
        Assert.Equal(ActivityRequest.Kind.Start, r.Action);
        Assert.Equal("build", r.Id);
        Assert.Equal(40, r.Progress);
        Assert.Equal(TimeSpan.FromMinutes(10), r.Lifetime);
        Assert.Equal("\uE7C3", r.Glyph());
        Assert.Equal(new ActivityRequest.Button("Open", "https://example.com/run"), Assert.Single(r.Buttons!));
        Assert.Null(r.Problem());
    }

    [Theory]
    [InlineData("activity")]
    [InlineData("activity", "jump")]
    [InlineData("activity", "start", "--title")]
    [InlineData("activity", "start", "--progress", "lots")]
    [InlineData("activity", "start", "--button", "nolabel")]
    [InlineData("activity", "start", "--color", "red")]
    public void Command_line_mistakes_say_what_is_wrong(params string[] args)
        => Assert.Throws<FormatException>(() => ActivityRequest.FromArguments(args));

    [Theory]
    [InlineData("""{"id":"x y","title":"T"}""")]
    [InlineData("""{"id":"x","title":""}""")]
    [InlineData("""{"id":"x","title":"T","progress":140}""")]
    [InlineData("""{"id":"x","title":"T","countdown":60,"stopwatch":true}""")]
    [InlineData("""{"id":"x","title":"T","icon":"not an icon"}""")]
    [InlineData("""{"id":"x","title":"T","buttons":[{"label":"Run","url":"file:///C:/Windows/System32/calc.exe"}]}""")]
    [InlineData("""{"id":"x","title":"T","buttons":[{"label":"Run","url":"cmd /c calc"}]}""")]
    public void Bad_requests_are_refused(string json)
        => Assert.NotNull(ActivityRequest.FromJson((JsonObject)JsonNode.Parse(json)!).Problem());

    [Fact]
    public void Update_changes_only_what_it_sets()
    {
        var start = ActivityRequest.FromJson((JsonObject)JsonNode.Parse("""{"id":"dl","title":"Download","detail":"file.zip","progress":10,"countdown":120}""")!);
        var update = ActivityRequest.FromJson((JsonObject)JsonNode.Parse("""{"id":"dl","progress":55}""")!, ActivityRequest.Kind.Update);
        var merged = update.MergedOnto(start);
        Assert.Equal("Download", merged.Title);
        Assert.Equal("file.zip", merged.Detail);
        Assert.Equal(55, merged.Progress);
        Assert.Equal(TimeSpan.FromMinutes(2), merged.Countdown);
    }

    [Fact]
    public void Json_round_trip()
    {
        var original = ActivityRequest.FromArguments(new[] { "activity", "alert", "--title", "Done", "--detail", "All tests passed", "--seconds", "5" });
        var back = ActivityRequest.FromJson(original.ToJson());
        Assert.Equal(ActivityRequest.Kind.Alert, back.Action);
        Assert.Equal("All tests passed", back.Detail);
        Assert.Equal(TimeSpan.FromSeconds(5), back.Lifetime);
    }
}

public class ActivityApiTests
{
    private const string Token = "0123456789abcdef0123456789abcdef0123";

    private static HttpRequestText Request(string method, string path, string? body = null, string? token = Token, string host = "127.0.0.1:47821")
    {
        var text = new StringBuilder($"{method} {path} HTTP/1.1\r\nHost: {host}\r\n");
        if (token is not null) text.Append($"Authorization: Bearer {token}\r\n");
        text.Append($"Content-Length: {Encoding.UTF8.GetByteCount(body ?? "")}\r\n\r\n{body}");
        return HttpRequestText.Parse(Encoding.UTF8.GetBytes(text.ToString()))!;
    }

    [Fact]
    public void Needs_the_token_and_localhost()
    {
        string? Never(ActivityRequest _) => throw new InvalidOperationException("must not be applied");
        Assert.Equal(401, ActivityApiServer.Handle(Request("POST", "/v1/activities", "{}", token: null), Token, Never).Status);
        Assert.Equal(401, ActivityApiServer.Handle(Request("POST", "/v1/activities", "{}", token: "wrong"), Token, Never).Status);
        Assert.Equal(403, ActivityApiServer.Handle(Request("POST", "/v1/activities", "{}", host: "evil.example:47821"), Token, Never).Status);
    }

    [Fact]
    public void Routes_to_start_update_end_and_alert()
    {
        var seen = new List<ActivityRequest>();
        string? Apply(ActivityRequest r) { seen.Add(r); return null; }
        Assert.Equal(200, ActivityApiServer.Handle(Request("POST", "/v1/activities", """{"id":"b","title":"Build"}"""), Token, Apply).Status);
        Assert.Equal(200, ActivityApiServer.Handle(Request("PATCH", "/v1/activities/b", """{"progress":50}"""), Token, Apply).Status);
        Assert.Equal(200, ActivityApiServer.Handle(Request("DELETE", "/v1/activities/b"), Token, Apply).Status);
        Assert.Equal(200, ActivityApiServer.Handle(Request("POST", "/v1/alerts", """{"title":"Hi"}"""), Token, Apply).Status);
        Assert.Equal(new[] { ActivityRequest.Kind.Start, ActivityRequest.Kind.Update, ActivityRequest.Kind.End, ActivityRequest.Kind.Alert },
            seen.Select(r => r.Action));
        Assert.Equal("b", seen[1].Id);
        Assert.Equal(400, ActivityApiServer.Handle(Request("POST", "/v1/activities", "not json"), Token, Apply).Status);
        Assert.Equal(404, ActivityApiServer.Handle(Request("GET", "/v2/whatever"), Token, Apply).Status);
    }

    [Fact]
    public void Problems_map_to_status_codes()
    {
        var off = ActivityApiServer.Handle(Request("POST", "/v1/alerts", """{"title":"Hi"}"""), Token, _ => "Activities from apps are turned off in DockHub's settings.");
        Assert.Equal(403, off.Status);
        Assert.False(off.Body["ok"]!.GetValue<bool>());
        Assert.Equal(404, ActivityApiServer.Handle(Request("PATCH", "/v1/activities/x", "{}"), Token, _ => "No activity with id x.").Status);
        Assert.Equal(400, ActivityApiServer.Handle(Request("POST", "/v1/activities", """{"title":"T"}"""), Token, _ => "progress must be between 0 and 100.").Status);
    }

    [Fact]
    public void Content_length_is_read_from_the_head()
    {
        Assert.Equal(12, HttpRequestText.ContentLength("POST / HTTP/1.1\r\nHost: x\r\ncontent-length: 12"));
        Assert.Equal(0, HttpRequestText.ContentLength("GET / HTTP/1.1\r\nHost: x"));
        Assert.Equal(-1, HttpRequestText.ContentLength("POST / HTTP/1.1\r\nContent-Length: lots"));
    }
}
