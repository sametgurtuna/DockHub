using DockHub.Core.Assistant;
using DockHub.Core.Settings;

namespace DockHub.Core.Tests;

public class AssistantLogicTests
{
    private static AssistantToolCall Call(string name, string args) => new("c1", name, args);

    [Fact]
    public void Tool_names_are_unique_and_schemas_are_objects()
    {
        var names = AssistantTools.All.Select(t => t.Name).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        foreach (var tool in AssistantTools.All)
            Assert.Equal("object", (string)System.Text.Json.Nodes.JsonNode.Parse(tool.Parameters)!["type"]!);
    }

    [Fact]
    public void Only_reading_and_opening_run_without_asking()
    {
        Assert.False(AssistantTools.NeedsConfirmation(AssistantTools.ListReminders));
        Assert.False(AssistantTools.NeedsConfirmation(AssistantTools.OpenApp));
        Assert.True(AssistantTools.NeedsConfirmation(AssistantTools.SetDockPosition));
        Assert.True(AssistantTools.NeedsConfirmation(AssistantTools.AddReminder));
    }

    [Fact]
    public void Supported_keeps_only_the_platforms_tools_in_order()
    {
        var tools = AssistantTools.Supported(new[] { AssistantTools.AddReminder, AssistantTools.SetDockPosition, "nope" });
        Assert.Equal(new[] { AssistantTools.SetDockPosition, AssistantTools.AddReminder }, tools.Select(t => t.Name));
    }

    [Theory]
    [InlineData("""{"on":true}""", true)]
    [InlineData("""{"on":"false"}""", false)]
    [InlineData("""{}""", null)]
    [InlineData("not json", null)]
    public void Booleans_are_read_leniently(string json, bool? expected)
        => Assert.Equal(expected, AssistantTools.Boolean(AssistantTools.Args(Call("x", json)), "on"));

    [Theory]
    [InlineData("""{"percent":40}""", 40)]
    [InlineData("""{"percent":39.6}""", 40)]
    [InlineData("""{"percent":"25"}""", 25)]
    public void Integers_are_read_leniently(string json, int expected)
        => Assert.Equal(expected, AssistantTools.Integer(AssistantTools.Args(Call("x", json)), "percent"));

    [Theory]
    [InlineData("2026-12-17T09:00", 9, 0)]
    [InlineData("2026-12-17T09:30:00", 9, 30)]
    [InlineData("2026-12-17 18:05", 18, 5)]
    public void Reminder_times_are_local(string text, int hour, int minute)
    {
        var at = AssistantTools.ParseTime(text)!.Value;
        Assert.Equal(new DateTime(2026, 12, 17, hour, minute, 0), at);
    }

    [Fact]
    public void Unreadable_times_and_edges_are_null()
    {
        Assert.Null(AssistantTools.ParseTime("tomorrow"));
        Assert.Null(AssistantTools.Edge("Middle"));
        Assert.Equal(DockEdge.Left, AssistantTools.Edge("left"));
    }

    [Fact]
    public void Calls_are_described_in_plain_words()
    {
        Assert.Equal("Move the dock to the left", AssistantTools.Describe(Call(AssistantTools.SetDockPosition, """{"edge":"Left"}""")));
        Assert.Equal("Set the volume to 100%", AssistantTools.Describe(Call(AssistantTools.SetVolume, """{"percent":140}""")));
        Assert.Equal("Start focus for 25 min", AssistantTools.Describe(Call(AssistantTools.Focus, """{"minutes":25}""")));
        Assert.Equal("End focus", AssistantTools.Describe(Call(AssistantTools.Focus, """{"minutes":0}""")));
        Assert.Equal("Pin Spotify to the dock", AssistantTools.Describe(Call(AssistantTools.PinApp, """{"name":"Spotify"}""")));
    }

    [Theory]
    [InlineData("8:5", "08:05")]
    [InlineData("07:30", "07:30")]
    [InlineData("25:00", "08:00")]
    [InlineData(null, "08:00")]
    public void Summary_times_are_normalized(string? text, string expected) => Assert.Equal(expected, AssistantLogic.NormalizeTime(text));

    [Fact]
    public void The_summary_comes_once_a_day_after_its_time()
    {
        var morning = new DateTime(2026, 12, 16, 7, 59, 0);
        Assert.False(AssistantLogic.SummaryDue(morning, "08:00", null));
        Assert.True(AssistantLogic.SummaryDue(morning.AddMinutes(1), "08:00", null));
        Assert.False(AssistantLogic.SummaryDue(morning.AddHours(3), "08:00", morning.AddMinutes(2)));
        Assert.True(AssistantLogic.SummaryDue(morning.AddHours(3), "08:00", morning.AddDays(-1)));
    }

    [Fact]
    public void The_system_prompt_names_the_language_time_and_the_users_lists()
    {
        string prompt = AssistantLogic.SystemPrompt(new DateTime(2026, 12, 16, 9, 5, 0), "tr", "Windows",
            new[] { "Work", "Games" }, new[] { "Focus" }, Array.Empty<string>());
        Assert.Contains("Turkish", prompt);
        Assert.Contains("2026-12-16 09:05", prompt);
        Assert.Contains("Dock profiles: Work, Games.", prompt);
        Assert.Contains("Saved scenes: Focus.", prompt);
        Assert.DoesNotContain("Apps pinned", prompt);
        Assert.DoesNotContain("—", prompt);
    }

    [Fact]
    public void The_summary_request_leaves_out_empty_parts()
    {
        string request = AssistantLogic.SummaryRequest(new DateTime(2026, 12, 16), "en", new[] { "10:00 Standup" }, Array.Empty<string>(), "4°C, rain", Array.Empty<string>(), Array.Empty<string>());
        Assert.Contains("Calendar today:\n- 10:00 Standup", request);
        Assert.Contains("Weather: 4°C, rain", request);
        Assert.DoesNotContain("To-dos", request);
        Assert.DoesNotContain("Headlines", request);
    }

    [Fact]
    public void The_history_window_starts_at_a_question()
    {
        var call = new AssistantToolCall("t", "x", "{}");
        var history = new List<AssistantMessage>();
        for (int i = 0; i < 10; i++)
        {
            history.Add(AssistantMessage.User("q" + i));
            history.Add(new AssistantMessage(ChatRole.Assistant, "") { ToolCalls = new[] { call } });
            history.Add(AssistantMessage.ToolResult(call, "ok"));
            history.Add(new AssistantMessage(ChatRole.Assistant, "a" + i));
        }
        var window = AssistantLogic.Window(history, 6);
        Assert.Equal(ChatRole.User, window[0].Role);
        Assert.Equal("q9", window[0].Text);
        Assert.Same(history, AssistantLogic.Window(history, 100));
    }

    [Fact]
    public void Titles_are_the_first_words()
    {
        Assert.Equal("Move the dock", AssistantLogic.Title("  Move   the dock "));
        Assert.Equal(10, AssistantLogic.Title("a very long question indeed", 10).Length);
    }

    [Theory]
    [InlineData("spotify", "Spotify")]
    [InlineData("Visual", "Visual Studio Code")]
    [InlineData("code", "Visual Studio Code")]
    [InlineData("the Spotify app", "Spotify")]
    [InlineData("Photoshop", null)]
    public void App_names_are_matched_forgivingly(string query, string? expected)
        => Assert.Equal(expected, AssistantTools.BestMatch(new[] { "Spotify", "Visual Studio Code", "Visual Studio Installer", "Notepad" }, query));
}
