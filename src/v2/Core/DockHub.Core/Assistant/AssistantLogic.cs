using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DockHub.Core.Settings;

namespace DockHub.Core.Assistant;

/// <summary>
/// The assistant's DockHub tools: the same names and schemas on Windows and the Mac (AssistantLogic.swift), so a
/// conversation means the same on both. Each platform runs the tools it supports; the rest are left out of the request.
/// </summary>
public static class AssistantTools
{
    public const string SetDockPosition = "set_dock_position";
    public const string SetAutoHide = "set_auto_hide";
    public const string SetDarkMode = "set_dark_mode";
    public const string SetVolume = "set_volume";
    public const string SetMute = "set_mute";
    public const string Focus = "focus";
    public const string OpenApp = "open_app";
    public const string PinApp = "pin_app";
    public const string UnpinApp = "unpin_app";
    public const string OpenScene = "open_scene";
    public const string SwitchProfile = "switch_profile";
    public const string AddReminder = "add_reminder";
    public const string ListReminders = "list_reminders";

    /// <summary>Tools that only read or open something: they run without asking.</summary>
    public static bool NeedsConfirmation(string name) => name is not (ListReminders or OpenApp);

    private const string Bool = """{"type":"boolean"}""";

    public static IReadOnlyList<AssistantToolSpec> All { get; } = new[]
    {
        new AssistantToolSpec(SetDockPosition, "Moves the dock to an edge of the screen.",
            """{"type":"object","properties":{"edge":{"type":"string","enum":["Bottom","Left","Right","Top"]}},"required":["edge"],"additionalProperties":false}"""),
        new AssistantToolSpec(SetAutoHide, "Turns the dock's auto-hide on or off.",
            $$"""{"type":"object","properties":{"on":{{Bool}}},"required":["on"],"additionalProperties":false}"""),
        new AssistantToolSpec(SetDarkMode, "Switches the system between dark and light mode.",
            $$"""{"type":"object","properties":{"dark":{{Bool}}},"required":["dark"],"additionalProperties":false}"""),
        new AssistantToolSpec(SetVolume, "Sets the speaker volume, 0 to 100.",
            """{"type":"object","properties":{"percent":{"type":"integer","minimum":0,"maximum":100}},"required":["percent"],"additionalProperties":false}"""),
        new AssistantToolSpec(SetMute, "Mutes or unmutes the sound.",
            $$"""{"type":"object","properties":{"on":{{Bool}}},"required":["on"],"additionalProperties":false}"""),
        new AssistantToolSpec(Focus, "Starts focus mode (notifications held) for some minutes; -1 until turned off, 0 ends it.",
            """{"type":"object","properties":{"minutes":{"type":"integer","minimum":-1,"maximum":600}},"required":["minutes"],"additionalProperties":false}"""),
        new AssistantToolSpec(OpenApp, "Opens an installed app by its name.",
            """{"type":"object","properties":{"name":{"type":"string"}},"required":["name"],"additionalProperties":false}"""),
        new AssistantToolSpec(PinApp, "Pins an installed app to the dock.",
            """{"type":"object","properties":{"name":{"type":"string"}},"required":["name"],"additionalProperties":false}"""),
        new AssistantToolSpec(UnpinApp, "Removes a pinned app from the dock.",
            """{"type":"object","properties":{"name":{"type":"string"}},"required":["name"],"additionalProperties":false}"""),
        new AssistantToolSpec(OpenScene, "Opens one of the user's saved scenes (a set of apps and window places). Use a name from the context.",
            """{"type":"object","properties":{"name":{"type":"string"}},"required":["name"],"additionalProperties":false}"""),
        new AssistantToolSpec(SwitchProfile, "Switches to one of the user's dock profiles. Use a name from the context.",
            """{"type":"object","properties":{"name":{"type":"string"}},"required":["name"],"additionalProperties":false}"""),
        new AssistantToolSpec(AddReminder, "Adds a reminder that pops up at a local date and time (yyyy-MM-ddTHH:mm).",
            """{"type":"object","properties":{"text":{"type":"string"},"at":{"type":"string","description":"Local time, yyyy-MM-ddTHH:mm"}},"required":["text","at"],"additionalProperties":false}"""),
        new AssistantToolSpec(ListReminders, "Lists the upcoming reminders.",
            """{"type":"object","properties":{},"additionalProperties":false}"""),
    };

    public static IReadOnlyList<AssistantToolSpec> Supported(IEnumerable<string> names)
    {
        var set = names.ToHashSet();
        return All.Where(t => set.Contains(t.Name)).ToList();
    }

    /// <summary>The arguments of a call as an object; an empty one when the model sent nothing usable.</summary>
    public static JsonObject Args(AssistantToolCall call)
    {
        try
        {
            return JsonNode.Parse(string.IsNullOrWhiteSpace(call.Arguments) ? "{}" : call.Arguments) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            return new JsonObject();
        }
    }

    public static string? String(JsonObject args, string name)
        => args[name] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    public static bool? Boolean(JsonObject args, string name)
    {
        if (args[name] is not JsonValue v) return null;
        if (v.TryGetValue<bool>(out var b)) return b;
        if (v.TryGetValue<string>(out var s) && bool.TryParse(s, out b)) return b;
        return null;
    }

    public static int? Integer(JsonObject args, string name)
    {
        if (args[name] is not JsonValue v) return null;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<double>(out var d)) return (int)Math.Round(d);
        if (v.TryGetValue<string>(out var s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out i)) return i;
        return null;
    }

    /// <summary>A reminder time the model wrote ("2026-12-17T09:00", with or without seconds or a zone).</summary>
    public static DateTime? ParseTime(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string[] formats = { "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss" };
        if (DateTime.TryParseExact(text.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) return local;
        if (DateTimeOffset.TryParse(text.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var withZone)) return withZone.LocalDateTime;
        return null;
    }

    /// <summary>
    /// The name that best matches what the model wrote: the same name, then one that starts with it, then one that
    /// contains it (shortest first, so "Code" finds "Visual Studio Code" only when nothing closer exists).
    /// </summary>
    public static string? BestMatch(IEnumerable<string> names, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        string q = query.Trim();
        var list = names.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList();
        return list.FirstOrDefault(n => n.Equals(q, StringComparison.CurrentCultureIgnoreCase))
            ?? list.Where(n => n.StartsWith(q, StringComparison.CurrentCultureIgnoreCase)).MinBy(n => n.Length)
            ?? list.Where(n => n.Contains(q, StringComparison.CurrentCultureIgnoreCase)).MinBy(n => n.Length)
            ?? list.Where(n => q.Contains(n, StringComparison.CurrentCultureIgnoreCase) && n.Length >= 3).MaxBy(n => n.Length);
    }

    public static DockEdge? Edge(string? text) => Enum.TryParse<DockEdge>(text, ignoreCase: true, out var edge) && Enum.IsDefined(edge) ? edge : null;

    private static string EdgeName(DockEdge edge) => edge switch
    {
        DockEdge.Left => AssistantText.T("left"),
        DockEdge.Right => AssistantText.T("right"),
        DockEdge.Top => AssistantText.T("top"),
        _ => AssistantText.T("bottom"),
    };

    /// <summary>What a call will do, in plain words, for the confirmation card.</summary>
    public static string Describe(AssistantToolCall call)
    {
        var args = Args(call);
        string name = String(args, "name") ?? "";
        switch (call.Name)
        {
            case SetDockPosition:
                return Edge(String(args, "edge")) is { } edge ? AssistantText.T("Move the dock to the {0}", EdgeName(edge)) : AssistantText.T("Move the dock");
            case SetAutoHide:
                return Boolean(args, "on") == false ? AssistantText.T("Turn auto-hide off") : AssistantText.T("Turn auto-hide on");
            case SetDarkMode:
                return Boolean(args, "dark") == false ? AssistantText.T("Switch to light mode") : AssistantText.T("Switch to dark mode");
            case SetVolume:
                return AssistantText.T("Set the volume to {0}%", Math.Clamp(Integer(args, "percent") ?? 0, 0, 100));
            case SetMute:
                return Boolean(args, "on") == false ? AssistantText.T("Unmute the sound") : AssistantText.T("Mute the sound");
            case Focus:
                int minutes = Integer(args, "minutes") ?? -1;
                return minutes switch
                {
                    0 => AssistantText.T("End focus"),
                    < 0 => AssistantText.T("Start focus until you end it"),
                    _ => AssistantText.T("Start focus for {0} min", minutes),
                };
            case OpenApp:
                return AssistantText.T("Open {0}", name);
            case PinApp:
                return AssistantText.T("Pin {0} to the dock", name);
            case UnpinApp:
                return AssistantText.T("Remove {0} from the dock", name);
            case OpenScene:
                return AssistantText.T("Open the scene {0}", name);
            case SwitchProfile:
                return AssistantText.T("Switch to the profile {0}", name);
            case AddReminder:
                string text = String(args, "text") ?? "";
                return ParseTime(String(args, "at")) is { } at
                    ? AssistantText.T("Remind you \"{0}\" at {1}", text, at.ToString("g", CultureInfo.CurrentCulture))
                    : AssistantText.T("Remind you \"{0}\"", text);
            case ListReminders:
                return AssistantText.T("Read your reminders");
            default:
                return call.Name;
        }
    }
}

/// <summary>The assistant's prompts and timing, shared by both platforms.</summary>
public static class AssistantLogic
{
    /// <summary>"8:5" → "08:05"; anything unreadable becomes 08:00.</summary>
    public static string NormalizeTime(string? text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            var parts = text.Trim().Split(':');
            if (parts.Length == 2 && int.TryParse(parts[0], out int h) && int.TryParse(parts[1], out int m) && h is >= 0 and < 24 && m is >= 0 and < 60)
                return $"{h:00}:{m:00}";
        }
        return "08:00";
    }

    public static TimeSpan TimeOfDay(string text)
    {
        var parts = NormalizeTime(text).Split(':');
        return new TimeSpan(int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture), 0);
    }

    /// <summary>
    /// The daily summary is due when today's time has come and none was shown today. A PC that was off at that time
    /// shows it when it starts later the same day, not on another day.
    /// </summary>
    public static bool SummaryDue(DateTime now, string time, DateTime? lastShown)
    {
        if (lastShown is { } last && last.Date == now.Date) return false;
        return now.TimeOfDay >= TimeOfDay(time);
    }

    /// <summary>The language name the model should answer in, for the interface language code.</summary>
    public static string LanguageName(string code) => code switch
    {
        "tr" => "Turkish",
        "de" => "German",
        "es" => "Spanish",
        _ => "English",
    };

    /// <summary>
    /// The assistant's instructions: who it is, what it may do, and the facts it needs (time, language, the user's
    /// profiles and scenes). Kept short: it is sent with every message.
    /// </summary>
    public static string SystemPrompt(DateTime now, string languageCode, string platform, IEnumerable<string> profiles, IEnumerable<string> scenes, IEnumerable<string> pinnedApps)
    {
        var text = new StringBuilder();
        text.Append("You are DockHub's assistant, built into a dock app on ").Append(platform).Append(". ");
        text.Append("Answer briefly and plainly, in ").Append(LanguageName(languageCode)).Append(" unless the user writes in another language. ");
        text.Append("You can change DockHub and the computer only with the tools you are given; DockHub asks the user before a change and can undo it. ");
        text.Append("If no tool fits, say so in one sentence instead of guessing. Do not use long dashes.\n");
        text.Append("Now: ").Append(now.ToString("yyyy-MM-dd HH:mm, dddd", CultureInfo.InvariantCulture)).Append(" (local time).\n");
        AppendList(text, "Dock profiles", profiles);
        AppendList(text, "Saved scenes", scenes);
        AppendList(text, "Apps pinned to the dock", pinnedApps);
        return text.ToString();
    }

    private static void AppendList(StringBuilder text, string title, IEnumerable<string> names)
    {
        var list = names.Where(n => !string.IsNullOrWhiteSpace(n)).Take(40).ToList();
        if (list.Count > 0) text.Append(title).Append(": ").Append(string.Join(", ", list)).Append(".\n");
    }

    /// <summary>The facts the daily summary is written from, as plain lines the model turns into a few sentences.</summary>
    public static string SummaryRequest(DateTime now, string languageCode, IEnumerable<string> events, IEnumerable<string> todos,
        string? weather, IEnumerable<string> reminders, IEnumerable<string> headlines)
    {
        var text = new StringBuilder();
        text.Append("Write my morning summary for ").Append(now.ToString("dddd, d MMMM", CultureInfo.InvariantCulture))
            .Append(" in ").Append(LanguageName(languageCode)).Append(": at most four short sentences, friendly, no lists, no greeting longer than two words. ")
            .Append("Mention only what is below; if a part is empty, leave it out.\n");
        Section(text, "Calendar today", events);
        Section(text, "To-dos", todos);
        if (!string.IsNullOrWhiteSpace(weather)) text.Append("Weather: ").Append(weather).Append('\n');
        Section(text, "Reminders today", reminders);
        Section(text, "Headlines", headlines);
        return text.ToString();
    }

    private static void Section(StringBuilder text, string title, IEnumerable<string> lines)
    {
        var list = lines.Where(l => !string.IsNullOrWhiteSpace(l)).Take(12).ToList();
        if (list.Count == 0) return;
        text.Append(title).Append(":\n");
        foreach (var line in list) text.Append("- ").Append(line).Append('\n');
    }

    /// <summary>A chat title: the first words of the first question.</summary>
    public static string Title(string firstQuestion, int maxLength = 40)
    {
        string text = string.Join(' ', firstQuestion.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length <= maxLength ? text : text[..(maxLength - 1)].TrimEnd() + "…";
    }

    /// <summary>The most tool rounds one question may take before the assistant stops (a loop guard).</summary>
    public const int MaxToolRounds = 6;

    /// <summary>The most past messages sent with a question; older ones stay in the history but aren't sent.</summary>
    public const int MaxHistory = 30;

    /// <summary>
    /// The messages to send: the last <see cref="MaxHistory"/>, starting at a user question (never at a tool answer
    /// whose call was cut off, which every provider rejects).
    /// </summary>
    public static IReadOnlyList<AssistantMessage> Window(IReadOnlyList<AssistantMessage> history, int max = MaxHistory)
    {
        if (history.Count <= max) return history;
        int start = history.Count - max;
        while (start < history.Count && !(history[start].Role == ChatRole.User)) start++;
        return start >= history.Count ? history.Skip(history.Count - 1).ToList() : history.Skip(start).ToList();
    }
}
