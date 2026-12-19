using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DockHub.Core.Assistant;

/// <summary>The command to start: the program's arguments and whether the prompt goes in on standard input.</summary>
public sealed record AssistantCliCommand(IReadOnlyList<string> Arguments, bool PromptOnStdin);

/// <summary>
/// The assistant through a command line the user is signed in to with their own subscription (1.6.1): Claude Code
/// (claude -p), Codex (codex exec), Antigravity (agy -p) or the Gemini CLI (gemini -p). DockHub starts the program
/// once per answer, in an empty folder, with its own tools turned off as far as its flags allow: it can't run commands
/// or edit files. The model asks for DockHub's actions in a ```dockhub-actions block of its reply, and DockHub runs
/// them as tool calls, after the user agrees, exactly like an API provider's. No networking or processes here, so
/// both platforms share the tested logic; the Mac's AssistantCli.swift mirrors this file.
/// </summary>
public static class AssistantCli
{
    /// <summary>The fence that opens the block of actions in a reply.</summary>
    public const string ActionsFence = "```dockhub-actions";

    /// <summary>The prompt given with -p when the real prompt goes in on standard input.</summary>
    public const string StdinInstruction = "Follow the instructions given on standard input.";

    /// <summary>The longest prompt sent: older turns are left out first.</summary>
    public const int MaxPromptLength = 24_000;

    public static bool IsCli(AssistantProvider provider)
        => provider is AssistantProvider.ClaudeCode or AssistantProvider.Codex or AssistantProvider.Antigravity or AssistantProvider.GeminiCli;

    /// <summary>The program's name on the command line.</summary>
    public static string Program(AssistantProvider provider) => provider switch
    {
        AssistantProvider.ClaudeCode => "claude",
        AssistantProvider.Codex => "codex",
        AssistantProvider.Antigravity => "agy",
        _ => "gemini",
    };

    public static string DisplayName(AssistantProvider provider) => provider switch
    {
        AssistantProvider.ClaudeCode => "Claude Code",
        AssistantProvider.Codex => "Codex",
        AssistantProvider.Antigravity => "Antigravity",
        _ => "Gemini CLI",
    };

    /// <summary>Where to get the program.</summary>
    public static string InstallPage(AssistantProvider provider) => provider switch
    {
        AssistantProvider.ClaudeCode => "https://code.claude.com/docs/en/quickstart",
        AssistantProvider.Codex => "https://developers.openai.com/codex/cli",
        AssistantProvider.Antigravity => "https://antigravity.google/docs/cli",
        _ => "https://github.com/google-gemini/gemini-cli",
    };

    private static readonly Regex SafeModelPattern = new("^[A-Za-z0-9][A-Za-z0-9._:/@-]{0,79}$", RegexOptions.CultureInvariant);

    /// <summary>The model as typed when it is a plain model name; null (the program's own default) otherwise.</summary>
    public static string? SafeModel(string? model)
    {
        string text = model?.Trim() ?? "";
        return SafeModelPattern.IsMatch(text) ? text : null;
    }

    /// <summary>
    /// The arguments for one answer. Claude Code, Codex and the Gemini CLI read the prompt on standard input; Antigravity
    /// takes it after -p. Only fixed words and a checked model name are put on the command line otherwise.
    /// </summary>
    public static AssistantCliCommand Command(AssistantProvider provider, string? model)
    {
        string? m = SafeModel(model);
        var args = new List<string>();
        switch (provider)
        {
            case AssistantProvider.ClaudeCode:
                // No built-in tools, no MCP servers (not even the user's own), nothing that could ask, one turn, no saved session.
                args.AddRange(new[]
                {
                    "-p", StdinInstruction, "--output-format", "text", "--tools", "", "--disallowedTools", "mcp__*",
                    "--strict-mcp-config", "--permission-mode", "dontAsk", "--max-turns", "1", "--no-session-persistence",
                });
                if (m is not null) args.AddRange(new[] { "--model", m });
                return new(args, true);
            case AssistantProvider.Codex:
                // Read-only sandbox, outside a repository, nothing kept; "-" reads the prompt on standard input.
                args.AddRange(new[] { "exec", "--sandbox", "read-only", "--skip-git-repo-check", "--ephemeral" });
                if (m is not null) args.AddRange(new[] { "--model", m });
                args.Add("-");
                return new(args, true);
            case AssistantProvider.Antigravity:
                // Its print mode denies risky actions by itself; the prompt follows -p as the program documents.
                if (m is not null) args.AddRange(new[] { "--model", m });
                args.AddRange(new[] { "--output-format", "text", "-p" });
                return new(args, false);
            default:
                // Headless mode denies every tool that would ask (writing files, running commands).
                args.AddRange(new[] { "-p", StdinInstruction, "--output-format", "text", "--approval-mode", "default" });
                if (m is not null) args.AddRange(new[] { "--model", m });
                return new(args, true);
        }
    }

    // ---------------------------------------------------------------- The prompt

    /// <summary>
    /// The whole conversation as one prompt: DockHub's instructions, the actions the model may ask for, and the turns
    /// so far (an assistant's actions and their results included), newest last.
    /// </summary>
    public static string Prompt(string system, IReadOnlyList<AssistantMessage> messages, IReadOnlyList<AssistantToolSpec> tools,
        int maxLength = MaxPromptLength)
    {
        var head = new StringBuilder();
        head.AppendLine(system.Trim());
        head.AppendLine();
        head.AppendLine("You are answering inside DockHub through a command line. Don't use any tools of your own: don't run commands, read or edit files, or browse.");
        if (tools.Count > 0)
        {
            head.AppendLine();
            head.AppendLine("## Actions");
            head.AppendLine("To change something in DockHub, end your reply with one block like this and nothing after it:");
            head.AppendLine(ActionsFence);
            head.AppendLine("[{\"name\": \"set_dock_position\", \"arguments\": {\"edge\": \"Left\"}}]");
            head.AppendLine("```");
            head.AppendLine("DockHub asks the user first and runs only what they allow; the results come back to you. Ask for an action only when the user wants it. Only these actions exist (arguments as JSON Schema):");
            foreach (var tool in tools)
                head.AppendLine($"- {tool.Name}: {tool.Description} Arguments: {tool.Parameters}");
        }
        head.AppendLine();
        head.AppendLine("## Conversation");

        const string tail = "\nWrite the assistant's next reply, in plain text.";
        var turns = messages.Select(Turn).Where(t => t.Length > 0).ToList();
        int budget = maxLength - head.Length - tail.Length;
        int start = turns.Count;
        int used = 0;
        // The newest turns that fit; the last one always goes, cut if it must.
        while (start > 0 && (start == turns.Count || used + turns[start - 1].Length + 1 <= budget))
        {
            used += turns[start - 1].Length + 1;
            start--;
        }
        var body = new StringBuilder();
        for (int i = start; i < turns.Count; i++) body.AppendLine(turns[i]);
        string text = body.ToString();
        if (text.Length > Math.Max(budget, 0)) text = text[^Math.Max(budget, 0)..];
        return (head + text + tail).Replace("\r\n", "\n");
    }

    private static string Turn(AssistantMessage message)
    {
        switch (message.Role)
        {
            case ChatRole.User:
                return "User: " + message.Text.Trim();
            case ChatRole.Tool:
                return $"Result of {message.ToolName ?? "action"}{(message.IsError ? " (failed)" : "")}: {message.Text.Trim()}";
            default:
                var line = new StringBuilder("Assistant: ").Append(message.Text.Trim());
                if (message.ToolCalls.Count > 0)
                {
                    var calls = new JsonArray();
                    foreach (var call in message.ToolCalls)
                        calls.Add(new JsonObject { ["name"] = call.Name, ["arguments"] = AssistantTools.Args(call).DeepClone() });
                    line.Append('\n').Append(ActionsFence).Append('\n').Append(calls.ToJsonString()).Append("\n```");
                }
                return line.ToString().TrimEnd();
        }
    }

    // ---------------------------------------------------------------- The reply

    /// <summary>
    /// The reply's text without the actions block, and the actions it asked for as tool calls (new ids). A block that
    /// isn't valid JSON is left in the text, so the user sees what came.
    /// </summary>
    public static (string Text, IReadOnlyList<AssistantToolCall> Calls) ParseReply(string output)
    {
        string text = (output ?? "").Replace("\r\n", "\n").Trim();
        int open = text.LastIndexOf(ActionsFence, StringComparison.Ordinal);
        if (open < 0) return (text, Array.Empty<AssistantToolCall>());
        int bodyStart = open + ActionsFence.Length;
        int close = text.IndexOf("```", bodyStart, StringComparison.Ordinal);
        string json = (close < 0 ? text[bodyStart..] : text[bodyStart..close]).Trim();
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return (text, Array.Empty<AssistantToolCall>());
        }
        var items = node switch
        {
            JsonArray array => array.ToList(),
            JsonObject single => new List<JsonNode?> { single },
            _ => new List<JsonNode?>(),
        };
        var calls = new List<AssistantToolCall>();
        foreach (var item in items)
        {
            if (item is not JsonObject obj || obj["name"]?.GetValueKind() != JsonValueKind.String) continue;
            string name = obj["name"]!.GetValue<string>();
            string args = obj["arguments"] is JsonObject a ? a.ToJsonString() : "{}";
            calls.Add(new AssistantToolCall("cli_" + Guid.NewGuid().ToString("N")[..16], name, args));
        }
        string rest = (text[..open] + (close < 0 ? "" : text[(close + 3)..])).Trim();
        return (rest, calls);
    }

    // ---------------------------------------------------------------- Failures

    public enum FailureKind { None, SignedOut, Limit, Other }

    /// <summary>Words that mean "not signed in" even in a run that seemed to work (Claude Code prints them as its result).</summary>
    private static readonly string[] SignedOutSure =
    {
        "not logged in", "please run /login", "invalid api key", "authentication required", "not authenticated", "login required",
    };

    /// <summary>Words that mean "not signed in" in a run that failed.</summary>
    private static readonly string[] SignedOutLikely = { "/login", "log in", "sign in", "unauthorized", "auth login", "codex login", "401" };

    private static readonly string[] LimitWords =
    {
        "usage limit", "rate limit", "limit reached", "limit exceeded", "quota", "too many requests", "out of credits", "429",
    };

    /// <summary>
    /// What kind of failure a run was: a nonzero exit or nothing written, or a short answer that is really an error
    /// (Claude Code prints "Please run /login" as its result and may exit with 0).
    /// </summary>
    public static FailureKind Classify(int exitCode, string stdout, string stderr)
    {
        string output = stdout.Trim();
        bool failed = exitCode != 0 || output.Length == 0;
        if (!failed)
        {
            string shortAnswer = output.Length <= 200 ? output.ToLowerInvariant() : "";
            return shortAnswer.Length > 0 && SignedOutSure.Any(shortAnswer.Contains) ? FailureKind.SignedOut : FailureKind.None;
        }
        string probe = (output + "\n" + stderr).ToLowerInvariant();
        if (SignedOutSure.Any(probe.Contains) || SignedOutLikely.Any(probe.Contains)) return FailureKind.SignedOut;
        if (LimitWords.Any(probe.Contains)) return FailureKind.Limit;
        return FailureKind.Other;
    }

    /// <summary>The last meaningful line a failed run wrote, for the message (at most 200 characters).</summary>
    public static string LastLine(string stdout, string stderr)
    {
        string? line = (stderr + "\n" + stdout).Replace("\r", "").Split('\n')
            .Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);
        if (line is null) return "";
        return line.Length > 200 ? line[..200] + "…" : line;
    }

    // ---------------------------------------------------------------- Finding the program

    /// <summary>
    /// Folders the installers put these programs in, besides PATH: the native installers' ~/.local/bin, npm, pnpm,
    /// Bun, Volta, Homebrew (Mac), Scoop and WinGet (Windows).
    /// </summary>
    public static IReadOnlyList<string> ExtraFolders(string home, bool windows, string? appData = null, string? localAppData = null)
    {
        string J(params string[] parts) => string.Join(windows ? "\\" : "/", parts);
        var folders = new List<string> { J(home, ".local", "bin"), J(home, ".bun", "bin") };
        if (windows)
        {
            if (!string.IsNullOrEmpty(appData)) folders.Add(J(appData, "npm"));
            if (!string.IsNullOrEmpty(localAppData))
            {
                folders.Add(J(localAppData, "pnpm"));
                folders.Add(J(localAppData, "Volta", "bin"));
                folders.Add(J(localAppData, "Microsoft", "WinGet", "Links"));
                folders.Add(J(localAppData, "Programs", "agy"));
            }
            folders.Add(J(home, "scoop", "shims"));
        }
        else
        {
            folders.AddRange(new[]
            {
                "/opt/homebrew/bin", "/usr/local/bin", J(home, ".npm-global", "bin"), J(home, ".volta", "bin"),
                J(home, "Library", "pnpm"), J(home, ".antigravity", "bin"),
            });
        }
        return folders;
    }

    /// <summary>The file names to look for: on Windows the program with each of its usual extensions.</summary>
    public static IReadOnlyList<string> FileNames(AssistantProvider provider, bool windows)
    {
        string name = Program(provider);
        return windows ? new[] { name + ".exe", name + ".cmd", name + ".bat" } : new[] { name };
    }
}
