using DockHub.Core.Language;
using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Protocol;

namespace DockHub.Widgets.BuiltIn;

/// <summary>Pieces the built-in widgets share: Segoe Fluent Icons code points, panel parts and time text.</summary>
internal static class Ui
{
    public const int Play = 0xE768, Pause = 0xE769, Reset = 0xE72C, Add = 0xE710, Close = 0xE711, Delete = 0xE74D,
        Box = 0xE739, Checked = 0xE73A, Flag = 0xE7C1, Next = 0xE893, Globe = 0xE909, Dice = 0xE8B1, Undo = 0xE7A7,
        Timer = 0xE916, ClockIcon = 0xE917, Edit = 0xE70F, Calendar = 0xE787;

    /// <summary>A panel's column: its children start at the left edge.</summary>
    public static JsonObject Panel(double gap, params JsonObject?[] children) => View.Stack("v", gap, children, "start");

    public static JsonObject Panel(double gap, IEnumerable<JsonObject?> children) => View.Stack("v", gap, children, "start");

    public static JsonObject Header(string title, string? detail = null)
        => Panel(7, View.Text(title, "title"), detail is null ? null : View.Text(detail, "caption", "dim"));

    /// <summary>A number with its name under it, marked by a dot of its color (1.x's "numbers" look).</summary>
    public static JsonObject Stat(string value, string name, string tone)
        => View.Lines(View.Text(value, "title"), View.Row(5, View.Text("\u25CF", "caption", tone), View.Text(name, "caption", "dim")));

    /// <summary>A ring with a number or an icon in it and its name under it.</summary>
    public static JsonObject Gauge(double value, string tone, JsonObject inside, string name, double size = 28)
        => View.Column(1, View.Ring(value, size, tone, inside), View.Text(name, "caption", "dim"));

    /// <summary>A named bar with its number at the end.</summary>
    public static JsonObject Meter(string name, double value, string tone, string number)
        => View.Row(8, View.Text(name, "caption", "dim"), View.Bar(value, tone), View.Text(number, "body"));

    /// <summary>A share as whole points without the sign, for inside a ring.</summary>
    public static string Points(double value) => Math.Round(Math.Clamp(value, 0, 1) * 100).ToString(CultureInfo.InvariantCulture);

    /// <summary>A button with an icon and a word.</summary>
    public static JsonObject Action(string action, int glyph, string? text = null, string tone = "default")
        => View.Button(action, View.Row(6, View.Glyph(glyph, 14, tone), text is null ? null : View.Text(text, "body", tone)));

    /// <summary>A choice among a few (lengths, modes): the chosen one in the accent color.</summary>
    public static JsonObject Chip(string action, string text, bool on)
        => View.Button(action, View.Text(text, "body", on ? "accent" : "dim"));

    public static JsonObject Chips(IEnumerable<JsonObject> chips) => View.Stack("h", 2, chips.Take(ViewTree.MaxChildren));

    /// <summary>A row whose parts sit at the left, centered on one line.</summary>
    public static JsonObject Line(double gap, params JsonObject?[] children) => View.Row(gap, children);

    /// <summary>12:05 or 1:02:05.</summary>
    public static string Clock(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1
            ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{t.Minutes:00}:{t.Seconds:00}";
    }

    /// <summary>"3 d 4 h", "4 h 12 min", "12 min": the two largest parts.</summary>
    public static string Span(TimeSpan t, string code)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        string d = Phrases.Pick(code, "d", "g"), h = Phrases.Pick(code, "h", "sa"), m = Phrases.Pick(code, "min", "dk");
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays} {d} {t.Hours} {h}";
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours} {h} {t.Minutes} {m}";
        return $"{Math.Max(0, t.Minutes)} {m}";
    }

    public static string Percent(double value) => Math.Round(Math.Clamp(value, 0, 1) * 100).ToString(CultureInfo.InvariantCulture) + "%";

    public static string Short(string text, int max) => text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";

    // ---------------------------------------------------------------- Data

    public static string? Str(JsonObject o, string key)
        => o.TryGetPropertyValue(key, out var v) && v is JsonValue j && j.TryGetValue(out string? s) ? s
            : Find(o, key) is JsonValue k && k.TryGetValue(out string? t) ? t : null;

    public static int Int(JsonObject o, string key, int fallback)
    {
        var v = o.TryGetPropertyValue(key, out var n) ? n : Find(o, key);
        if (v is not JsonValue j) return fallback;
        if (j.TryGetValue(out int i)) return i;
        if (j.TryGetValue(out double d)) return (int)d;
        if (j.TryGetValue(out string? s) && int.TryParse(s, CultureInfo.InvariantCulture, out int p)) return p;
        return fallback;
    }

    public static bool Bool(JsonObject o, string key, bool fallback)
        => (o.TryGetPropertyValue(key, out var n) ? n : Find(o, key)) is JsonValue j && j.TryGetValue(out bool b) ? b : fallback;

    public static JsonArray Array(JsonObject o, string key)
    {
        if ((o.TryGetPropertyValue(key, out var n) ? n : Find(o, key)) is JsonArray a) return a;
        var made = new JsonArray();
        o[key] = made;
        return made;
    }

    /// <summary>1.x writes camelCase but reads any case: a hand-edited "Text" is found too.</summary>
    private static JsonNode? Find(JsonObject o, string key)
        => o.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)).Value;

    public static string Today => DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateOnly? Day(string? text)
        => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    public static string NewId(int length = 8) => Guid.NewGuid().ToString("N")[..length];
}
