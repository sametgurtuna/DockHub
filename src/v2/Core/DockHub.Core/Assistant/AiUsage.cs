using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DockHub.Core.Assistant;

/// <summary>One AI coding assistant's limits: a short window (5-hour, today) and, for some, a weekly one.</summary>
public sealed record AiLimits(double? Primary, DateTime? PrimaryResets, string PrimaryLabel, double? Secondary, DateTime? SecondaryResets, string? SecondaryLabel, string? Detail = null)
{
    public bool Any => Primary is not null || Secondary is not null;
}

/// <summary>
/// 1.x's AI usage readers (src/CustomDock/Services/AIUsageService.cs, AICliUsageService.cs), the parts that read: the
/// Claude CLI's "/usage" text, Codex's session logs and Gemini CLI's chat recordings. Nothing leaves this PC.
/// </summary>
public static partial class AiUsage
{
    [GeneratedRegex(@"current\s+session[^\r\n%]*?(\d{1,3})%\s*used[^\r\n(]*?resets\s+([^\r\n(]+?)\s*(?:\(|$)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex SessionRx();

    [GeneratedRegex(@"current\s+week[^\r\n%]*?(\d{1,3})%\s*used[^\r\n(]*?resets\s+([^\r\n(]+?)\s*(?:\(|$)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex WeekRx();

    [GeneratedRegex(@"\b(log\s*in|login|sign\s*in|authenticat|/login|not\s+logged)\b", RegexOptions.IgnoreCase)]
    private static partial Regex LoginRx();

    /// <summary>The Claude CLI's "/usage" answer: the session and the week, each with when it resets (as the CLI says it).</summary>
    public static (double? Session, string? SessionResets, double? Week, string? WeekResets) ParseClaude(string text)
    {
        double? session = null, week = null;
        string? sessionResets = null, weekResets = null;
        var s = SessionRx().Match(text);
        if (s.Success && double.TryParse(s.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out double sv))
            (session, sessionResets) = (Math.Clamp(sv, 0, 100), s.Groups[2].Value.Trim());
        var w = WeekRx().Match(text);
        if (w.Success && double.TryParse(w.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out double wv))
            (week, weekResets) = (Math.Clamp(wv, 0, 100), w.Groups[2].Value.Trim());
        return (session, sessionResets, week, weekResets);
    }

    /// <summary>Whether a CLI's answer asks to sign in.</summary>
    public static bool AsksToSignIn(string text) => LoginRx().IsMatch(text);

    /// <summary>One Codex rollout line: {"type":"event_msg","payload":{"type":"token_count","rate_limits":{...}}}.</summary>
    public static AiLimits? ParseCodexLine(string line, DateTime now)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            var payload = root.TryGetProperty("payload", out var p) ? p : root;
            if (!payload.TryGetProperty("rate_limits", out var limits) || limits.ValueKind != JsonValueKind.Object) return null;
            DateTime loggedAt = root.TryGetProperty("timestamp", out var ts) && ts.ValueKind == JsonValueKind.String
                && DateTime.TryParse(ts.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed) ? parsed.ToLocalTime() : now;
            var primary = Window(limits, "primary", loggedAt, now);
            var secondary = Window(limits, "secondary", loggedAt, now);
            if (primary is null && secondary is null) return null;
            return new AiLimits(primary?.Percent, primary?.Resets, primary?.Label ?? "5h", secondary?.Percent, secondary?.Resets, secondary?.Label ?? "week");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Labels: "5h" style hours, or "week".</summary>
    private static (double Percent, DateTime? Resets, string Label)? Window(JsonElement limits, string name, DateTime loggedAt, DateTime now)
    {
        if (!limits.TryGetProperty(name, out var window) || window.ValueKind != JsonValueKind.Object) return null;
        if (!window.TryGetProperty("used_percent", out var used) || used.ValueKind != JsonValueKind.Number) return null;
        double percent = used.GetDouble();
        DateTime? resets = null;
        if (window.TryGetProperty("resets_at", out var at) && at.ValueKind == JsonValueKind.Number)
            resets = DateTimeOffset.FromUnixTimeSeconds(at.GetInt64()).LocalDateTime;
        else if (window.TryGetProperty("resets_in_seconds", out var seconds) && seconds.ValueKind == JsonValueKind.Number)
            resets = loggedAt.AddSeconds(seconds.GetInt64());
        // The log is only written while Codex runs; once the window has reset, nothing of it is used any more.
        if (resets is { } r && r <= now) (percent, resets) = (0, null);
        long minutes = window.TryGetProperty("window_minutes", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetInt64() : 0;
        string label = minutes switch
        {
            >= 10080 - 60 and <= 10080 + 60 => "week",
            > 0 and < 1440 when minutes % 60 == 0 => (minutes / 60).ToString(CultureInfo.InvariantCulture) + "h",
            _ => name == "primary" ? "5h" : "week",
        };
        return (percent, resets, label);
    }

    public static string CodexHome => Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } custom
        ? custom : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");

    public static string GeminiHome => Environment.GetEnvironmentVariable("GEMINI_CLI_HOME") is { Length: > 0 } custom
        ? Path.Combine(custom, ".gemini") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini");

    /// <summary>Codex's latest limits from its newest session logs; null when Codex isn't here or nothing was found.</summary>
    public static AiLimits? ReadCodex(string home, DateTime now)
    {
        string sessions = Path.Combine(home, "sessions");
        if (!Directory.Exists(sessions)) return null;
        var files = new List<FileInfo>();
        try
        {
            foreach (var year in Directory.EnumerateDirectories(sessions).OrderByDescending(d => d).Take(2))
                foreach (var month in Directory.EnumerateDirectories(year).OrderByDescending(d => d).Take(2))
                    foreach (var day in Directory.EnumerateDirectories(month).OrderByDescending(d => d).Take(14))
                        files.AddRange(new DirectoryInfo(day).EnumerateFiles("rollout-*.jsonl"));
            files.AddRange(new DirectoryInfo(sessions).EnumerateFiles("rollout-*.jsonl"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        foreach (var file in files.OrderByDescending(f => f.LastWriteTimeUtc).Take(5))
            foreach (var line in TailLines(file.FullName))
                if (line.Contains("\"rate_limits\"", StringComparison.Ordinal) && line.Contains("token_count", StringComparison.Ordinal)
                    && ParseCodexLine(line, now) is { } limits)
                    return limits;
        return null;
    }

    /// <summary>Gemini CLI's answers today (each id once, its largest token count) against a daily request limit.</summary>
    public static AiLimits? ReadGemini(string home, int dailyLimit, DateTime now)
    {
        if (!Directory.Exists(home)) return null;
        var answers = new Dictionary<string, long>();
        string temp = Path.Combine(home, "tmp");
        if (Directory.Exists(temp))
            foreach (var project in Directory.EnumerateDirectories(temp))
            {
                string chats = Path.Combine(project, "chats");
                if (!Directory.Exists(chats)) continue;
                foreach (var file in new DirectoryInfo(chats).EnumerateFiles("session-*.json*", SearchOption.AllDirectories))
                {
                    if (file.LastWriteTime.Date != now.Date) continue;
                    try { CountGemini(file.FullName, answers, now); }
                    catch (Exception e) when (e is IOException or JsonException) { }
                }
            }
        int limit = Math.Max(1, dailyLimit);
        long tokens = answers.Values.Sum();
        return new AiLimits(Math.Min(100, answers.Count * 100.0 / limit), now.Date.AddDays(1), "today", null, null, null,
            $"{answers.Count}/{limit} · {Tokens(tokens)}");
    }

    public static void CountGemini(string path, Dictionary<string, long> answers, DateTime now)
    {
        if (path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0 || !line.Contains("\"gemini\"", StringComparison.Ordinal)) continue;
                using var doc = JsonDocument.Parse(line);
                AddGemini(doc.RootElement, answers, now);
            }
        }
        else
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("messages", out var messages) && messages.ValueKind == JsonValueKind.Array)
                foreach (var message in messages.EnumerateArray()) AddGemini(message, answers, now);
        }
    }

    private static void AddGemini(JsonElement message, Dictionary<string, long> answers, DateTime now)
    {
        if (message.ValueKind != JsonValueKind.Object) return;
        if (!message.TryGetProperty("type", out var type) || type.GetString() != "gemini") return;
        if (!message.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String) return;
        if (!message.TryGetProperty("timestamp", out var ts) || !DateTime.TryParse(ts.GetString(), CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var at) || at.ToLocalTime().Date != now.Date) return;
        long total = message.TryGetProperty("tokens", out var tokens) && tokens.ValueKind == JsonValueKind.Object
                     && tokens.TryGetProperty("total", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt64() : 0;
        // A message is written again as it streams: keep its largest count.
        answers[id.GetString()!] = Math.Max(answers.GetValueOrDefault(id.GetString()!), total);
    }

    public static string Tokens(long tokens) => tokens switch
    {
        >= 1_000_000 => (tokens / 1_000_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "M",
        >= 1_000 => (tokens / 1_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "K",
        _ => tokens.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>The last lines of a (possibly large) log, newest first.</summary>
    public static IEnumerable<string> TailLines(string path, int maxBytes = 512 * 1024)
    {
        var lines = new List<string>();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long start = Math.Max(0, stream.Length - maxBytes);
            stream.Seek(start, SeekOrigin.Begin);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            if (start > 0) reader.ReadLine();
            while (reader.ReadLine() is { } line) lines.Add(line);
        }
        catch (IOException) { }
        lines.Reverse();
        return lines;
    }
}
