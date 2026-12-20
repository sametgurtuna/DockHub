using System.Globalization;
using DockHub.Core.Assistant;

namespace DockHub.Core.Tests;

/// <summary>1.x's AIUsageParseTests and AICliUsageTests, on the same fixtures.</summary>
public class AiUsageTests
{
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "ai-usage", name));

    [Fact]
    public void Claude_session_and_week_with_reset_times()
    {
        var data = AiUsage.ParseClaude(Fixture("both.txt"));
        Assert.Equal((38.0, "5pm", 48.0, "Oct 2, 10am"), (data.Session, data.SessionResets, data.Week, data.WeekResets));
        var session = AiUsage.ParseClaude(Fixture("session-only.txt"));
        Assert.Equal(7, session.Session);
        Assert.Equal("in 3 hr 12 min", session.SessionResets);
        Assert.Null(session.Week);
    }

    [Theory]
    [InlineData("model-answer.txt")]
    [InlineData("login.txt")]
    public void Claude_unrecognized_output_has_no_values(string fixture)
    {
        var data = AiUsage.ParseClaude(Fixture(fixture));
        Assert.Null(data.Session);
        Assert.Null(data.Week);
    }

    [Fact]
    public void Claude_login_is_recognized_and_parsing_ignores_the_culture()
    {
        Assert.True(AiUsage.AsksToSignIn(Fixture("login.txt")));
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            Assert.Equal(38, AiUsage.ParseClaude("Current session: 38% used · resets 5pm").Session);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Codex_limits_from_a_token_count_event()
    {
        long reset = DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds();
        long weekReset = DateTimeOffset.UtcNow.AddDays(3).ToUnixTimeSeconds();
        string line = "{\"timestamp\":\"2026-09-26T10:00:00.000Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":null,"
                      + "\"rate_limits\":{\"primary\":{\"used_percent\":42.5,\"window_minutes\":300,\"resets_at\":" + reset + "},"
                      + "\"secondary\":{\"used_percent\":12,\"window_minutes\":10080,\"resets_at\":" + weekReset + "}}}}";
        var data = AiUsage.ParseCodexLine(line, DateTime.Now)!;
        Assert.Equal((42.5, 12.0, "5h", "week"), (data.Primary, data.Secondary, data.PrimaryLabel, data.SecondaryLabel));
        Assert.NotNull(data.PrimaryResets);

        long past = DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds();
        var reset0 = AiUsage.ParseCodexLine("{\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"rate_limits\":{\"primary\":{\"used_percent\":90,\"window_minutes\":300,\"resets_at\":" + past + "}}}}", DateTime.Now)!;
        Assert.Equal(0, reset0.Primary);
        Assert.Null(reset0.PrimaryResets);
        Assert.Null(AiUsage.ParseCodexLine("{\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"rate_limits\":null}}", DateTime.Now));
        Assert.Null(AiUsage.ParseCodexLine("not json", DateTime.Now));
    }

    [Fact]
    public void Gemini_counts_todays_answers_once_each()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dockhub-gemini-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string today = DateTime.UtcNow.ToString("o"), old = DateTime.UtcNow.AddDays(-2).ToString("o");
            string file = Path.Combine(dir, "session-1.jsonl");
            File.WriteAllText(file, string.Join("\n",
                "{\"sessionId\":\"s\",\"projectHash\":\"p\"}",
                "{\"id\":\"a\",\"timestamp\":\"" + today + "\",\"type\":\"user\",\"content\":\"hi\"}",
                "{\"id\":\"b\",\"timestamp\":\"" + today + "\",\"type\":\"gemini\",\"content\":\"hello\"}",
                "{\"id\":\"b\",\"timestamp\":\"" + today + "\",\"type\":\"gemini\",\"content\":\"hello\",\"tokens\":{\"total\":15}}",
                "{\"id\":\"c\",\"timestamp\":\"" + old + "\",\"type\":\"gemini\",\"content\":\"old\"}"));
            var answers = new Dictionary<string, long>();
            AiUsage.CountGemini(file, answers, DateTime.Now);
            Assert.Equal(15, Assert.Single(answers).Value);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
