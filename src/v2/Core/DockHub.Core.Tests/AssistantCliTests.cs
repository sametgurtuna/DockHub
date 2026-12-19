using DockHub.Core.Assistant;
using DockHub.Core.Settings;

namespace DockHub.Core.Tests;

/// <summary>The Mac's AssistantCliTests.swift checks the same cases.</summary>
public class AssistantCliTests
{
    [Fact]
    public void Commands_turn_the_programs_own_tools_off()
    {
        var claude = AssistantCli.Command(AssistantProvider.ClaudeCode, "sonnet");
        Assert.True(claude.PromptOnStdin);
        Assert.Equal(new[]
        {
            "-p", AssistantCli.StdinInstruction, "--output-format", "text", "--tools", "", "--disallowedTools", "mcp__*",
            "--strict-mcp-config", "--permission-mode", "dontAsk", "--max-turns", "1", "--no-session-persistence", "--model", "sonnet",
        }, claude.Arguments);

        var codex = AssistantCli.Command(AssistantProvider.Codex, null);
        Assert.Equal(new[] { "exec", "--sandbox", "read-only", "--skip-git-repo-check", "--ephemeral", "-" }, codex.Arguments);

        var agy = AssistantCli.Command(AssistantProvider.Antigravity, "");
        Assert.False(agy.PromptOnStdin);
        Assert.Equal("-p", agy.Arguments[^1]);

        var gemini = AssistantCli.Command(AssistantProvider.GeminiCli, "flash");
        Assert.Equal(new[] { "-p", AssistantCli.StdinInstruction, "--output-format", "text", "--approval-mode", "default", "--model", "flash" }, gemini.Arguments);
    }

    [Theory]
    [InlineData("claude-haiku-5-5", "claude-haiku-5-5")]
    [InlineData(" gpt-5-mini ", "gpt-5-mini")]
    [InlineData("models/gemini-2.5-flash", "models/gemini-2.5-flash")]
    [InlineData("haiku & calc", null)]
    [InlineData("--dangerously-skip-permissions", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Only_plain_model_names_reach_the_command_line(string? model, string? expected)
        => Assert.Equal(expected, AssistantCli.SafeModel(model));

    [Fact]
    public void Only_the_programs_count_as_command_lines()
    {
        Assert.True(AssistantCli.IsCli(AssistantProvider.GeminiCli));
        Assert.False(AssistantCli.IsCli(AssistantProvider.Anthropic));
        Assert.False(AssistantWire.NeedsKey(AssistantProvider.ClaudeCode));
        Assert.False(AssistantWire.IsLocal(AssistantProvider.Codex, ""));
        Assert.Equal(new[] { "agy.exe", "agy.cmd", "agy.bat" }, AssistantCli.FileNames(AssistantProvider.Antigravity, windows: true));
        Assert.Equal(new[] { "claude" }, AssistantCli.FileNames(AssistantProvider.ClaudeCode, windows: false));
    }

    private static readonly AssistantToolSpec Move = new("set_dock_position", "Moves the dock.",
        """{"type":"object","properties":{"edge":{"type":"string"}},"required":["edge"]}""");

    [Fact]
    public void The_prompt_holds_the_actions_and_the_whole_conversation()
    {
        var call = new AssistantToolCall("t1", "set_dock_position", """{"edge":"Left"}""");
        var messages = new[]
        {
            AssistantMessage.User("Move the dock left"),
            new AssistantMessage(ChatRole.Assistant, "Sure.") { ToolCalls = new[] { call } },
            AssistantMessage.ToolResult(call, "The dock is on the left."),
        };
        string prompt = AssistantCli.Prompt("You are DockHub's assistant.", messages, new[] { Move });
        Assert.StartsWith("You are DockHub's assistant.", prompt);
        Assert.Contains("- set_dock_position: Moves the dock. Arguments: {\"type\":\"object\"", prompt);
        Assert.Contains("User: Move the dock left\nAssistant: Sure.\n```dockhub-actions\n[{\"name\":\"set_dock_position\",\"arguments\":{\"edge\":\"Left\"}}]\n```\nResult of set_dock_position: The dock is on the left.",
            prompt.Replace("\r\n", "\n"));
        Assert.EndsWith("Write the assistant's next reply, in plain text.", prompt);
        Assert.DoesNotContain("## Actions", AssistantCli.Prompt("S", messages, Array.Empty<AssistantToolSpec>()));
    }

    [Fact]
    public void Long_conversations_keep_the_newest_turns()
    {
        var messages = Enumerable.Range(1, 200).Select(i => AssistantMessage.User($"question {i} " + new string('x', 100))).ToList();
        string prompt = AssistantCli.Prompt("S", messages, Array.Empty<AssistantToolSpec>(), maxLength: 2000);
        Assert.True(prompt.Length <= 2000);
        Assert.Contains("question 200 ", prompt);
        Assert.DoesNotContain("question 1 ", prompt);
    }

    [Fact]
    public void Actions_come_out_of_the_reply()
    {
        var (text, calls) = AssistantCli.ParseReply("I'll move it.\n```dockhub-actions\n[{\"name\":\"set_dock_position\",\"arguments\":{\"edge\":\"Left\"}},{\"name\":\"set_mute\",\"arguments\":{\"muted\":true}}]\n```\n");
        Assert.Equal("I'll move it.", text);
        Assert.Equal(new[] { "set_dock_position", "set_mute" }, calls.Select(c => c.Name));
        Assert.Equal("{\"edge\":\"Left\"}", calls[0].Arguments);
        Assert.NotEqual(calls[0].Id, calls[1].Id);
        Assert.StartsWith("cli_", calls[0].Id);
    }

    [Fact]
    public void One_object_and_a_missing_closing_fence_still_work()
    {
        var (text, calls) = AssistantCli.ParseReply("Done soon\r\n```dockhub-actions\n{\"name\":\"open_app\",\"arguments\":{\"name\":\"Spotify\"}}");
        Assert.Equal("Done soon", text);
        Assert.Single(calls);
        Assert.Equal("{\"name\":\"Spotify\"}", calls[0].Arguments);
        var (_, noArgs) = AssistantCli.ParseReply("```dockhub-actions\n[{\"name\":\"list_reminders\"}]\n```");
        Assert.Equal("{}", noArgs[0].Arguments);
    }

    [Fact]
    public void Plain_and_broken_replies_are_text()
    {
        Assert.Equal(("Hello!", 0), Pair(AssistantCli.ParseReply("  Hello!\n")));
        string broken = "Here:\n```dockhub-actions\n[{\"name\": oops]\n```";
        Assert.Equal((broken, 0), Pair(AssistantCli.ParseReply(broken)));
        Assert.Equal(("Here is code:\n```json\n{}\n```", 0), Pair(AssistantCli.ParseReply("Here is code:\n```json\n{}\n```")));
    }

    private static (string, int) Pair((string Text, IReadOnlyList<AssistantToolCall> Calls) reply) => (reply.Text, reply.Calls.Count);

    [Theory]
    [InlineData(0, "The dock is on the left.", "", AssistantCli.FailureKind.None)]
    [InlineData(0, "You can sign in to Spotify from its menu.", "", AssistantCli.FailureKind.None)]
    [InlineData(0, "Invalid API key · Please run /login", "", AssistantCli.FailureKind.SignedOut)]
    [InlineData(1, "", "Error: Not logged in. Run codex login.", AssistantCli.FailureKind.SignedOut)]
    [InlineData(1, "", "authentication required", AssistantCli.FailureKind.SignedOut)]
    [InlineData(1, "", "You've hit your usage limit. Try again at 5pm.", AssistantCli.FailureKind.Limit)]
    [InlineData(1, "", "Segmentation fault", AssistantCli.FailureKind.Other)]
    [InlineData(0, "", "", AssistantCli.FailureKind.Other)]
    public void Failures_are_told_apart(int exit, string stdout, string stderr, AssistantCli.FailureKind expected)
        => Assert.Equal(expected, AssistantCli.Classify(exit, stdout, stderr));

    [Fact]
    public void The_last_line_explains_a_failure()
    {
        Assert.Equal("boom", AssistantCli.LastLine("", "warning\nboom\n\n"));
        Assert.Equal(201, AssistantCli.LastLine(new string('a', 500), "").Length);
        Assert.Equal("", AssistantCli.LastLine(" ", "\n"));
    }

    [Fact]
    public void The_installers_folders_are_searched()
    {
        var mac = AssistantCli.ExtraFolders("/Users/me", windows: false);
        Assert.Contains("/Users/me/.local/bin", mac);
        Assert.Contains("/opt/homebrew/bin", mac);
        var win = AssistantCli.ExtraFolders(@"C:\Users\me", windows: true, @"C:\Users\me\AppData\Roaming", @"C:\Users\me\AppData\Local");
        Assert.Contains(@"C:\Users\me\.local\bin", win);
        Assert.Contains(@"C:\Users\me\AppData\Roaming\npm", win);
        Assert.DoesNotContain("/opt/homebrew/bin", win);
    }
}
