using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using DockHub.Core.Protocol;

namespace DockHub.Core.Designer;

/// <summary>
/// Fills a design's templates and draws it. A template is plain text with values in braces:
/// <c>{main.temp}</c> reads a path in the answer (dots between names, numbers for list items, as in
/// <c>{features.0.properties.mag}</c>), <c>{@time}</c>, <c>{@date}</c> and <c>{@weekday}</c> are this computer's clock.
/// After a bar comes a format: a number pattern (<c>|0.0</c>, <c>|#,0</c>, <c>|0%</c>), <c>|upper</c>, <c>|lower</c>,
/// <c>|time</c> or <c>|date</c> (for Unix seconds, milliseconds or an ISO date). A path that isn't there shows "-".
/// </summary>
public static class DesignView
{
    public const string Missing = "-";

    public static string Fill(string template, JsonNode? data, DateTime now, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var sb = new StringBuilder();
        int i = 0;
        while (i < template.Length)
        {
            int open = template.IndexOf('{', i);
            if (open < 0)
            {
                sb.Append(template, i, template.Length - i);
                break;
            }
            int close = template.IndexOf('}', open + 1);
            if (close < 0)
            {
                sb.Append(template, i, template.Length - i);
                break;
            }
            sb.Append(template, i, open - i);
            sb.Append(Value(template[(open + 1)..close].Trim(), data, now, culture));
            i = close + 1;
        }
        return sb.ToString();
    }

    /// <summary>The first number a template gives ("{main.temp}" gives the temperature), or null.</summary>
    public static double? Number(string template, JsonNode? data, DateTime now)
    {
        int open = template.IndexOf('{'), close = open < 0 ? -1 : template.IndexOf('}', open + 1);
        if (close < 0) return double.TryParse(template.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double plain) ? plain : null;
        string expr = template[(open + 1)..close].Trim();
        string path = expr.Split('|')[0].Trim();
        return Num(path.StartsWith('@') ? null : Find(data, path));
    }

    /// <summary>The node at a path ("a.b.0.c"), or null.</summary>
    public static JsonNode? Find(JsonNode? node, string path)
    {
        if (path.Length == 0) return node;
        foreach (string part in path.Split('.'))
        {
            node = node switch
            {
                JsonObject o => o[part],
                JsonArray a when int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int n) => n < a.Count ? a[n] : null,
                JsonArray a when part is "length" or "count" => JsonValue.Create((double)a.Count),
                _ => null,
            };
            if (node is null) return null;
        }
        return node;
    }

    /// <summary>
    /// The paths an answer has, for the designer's list ("main.temp = 14.2"): leaves first found, lists by their
    /// first item, at most <paramref name="max"/>.
    /// </summary>
    public static List<(string Path, string Sample)> Paths(JsonNode? root, int max = 60)
    {
        var found = new List<(string, string)>();
        void Walk(JsonNode? node, string path, int depth)
        {
            if (found.Count >= max || depth > 6) return;
            switch (node)
            {
                case JsonObject o:
                    foreach (var (key, child) in o)
                        if (key.Length is > 0 and <= 40 && !key.Contains('.') && !key.Contains('{') && !key.Contains('}') && !key.Contains('|'))
                            Walk(child, path.Length == 0 ? key : path + "." + key, depth + 1);
                    break;
                case JsonArray a:
                    if (a.Count > 0) Walk(a[0], path.Length == 0 ? "0" : path + ".0", depth + 1);
                    break;
                case JsonValue:
                    found.Add((path, Short(Text(node, CultureInfo.InvariantCulture), 40)));
                    break;
            }
        }
        Walk(root, "", 0);
        return found;
    }

    private static string Value(string expr, JsonNode? data, DateTime now, CultureInfo culture)
    {
        int bar = expr.IndexOf('|');
        string path = (bar < 0 ? expr : expr[..bar]).Trim();
        string? format = bar < 0 ? null : expr[(bar + 1)..].Trim();
        switch (path)
        {
            case "@time": return now.ToString(culture.DateTimeFormat.ShortTimePattern, culture);
            case "@date": return now.ToString(culture.DateTimeFormat.ShortDatePattern, culture);
            case "@weekday": return now.ToString("dddd", culture);
        }
        var node = Find(data, path);
        if (node is null) return Missing;
        string text;
        switch (format)
        {
            case null or "":
                text = Text(node, culture);
                break;
            case "upper":
                text = Text(node, culture).ToUpper(culture);
                break;
            case "lower":
                text = Text(node, culture).ToLower(culture);
                break;
            case "time" or "date":
                text = Date(node) is { } at
                    ? at.ToString(format == "time" ? culture.DateTimeFormat.ShortTimePattern : culture.DateTimeFormat.ShortDatePattern, culture)
                    : Missing;
                break;
            default:
                // Number patterns only: digits' places, separators, percent. Anything else is shown as given.
                text = Num(node) is double n && format.Length <= 16 && format.All(c => c is '0' or '#' or '.' or ',' or '%')
                    ? n.ToString(format, culture)
                    : Text(node, culture);
                break;
        }
        return Short(text, 80);
    }

    private static string Text(JsonNode node, CultureInfo culture) => node switch
    {
        JsonValue v when v.TryGetValue(out string? s) => s.ReplaceLineEndings(" "),
        JsonValue v when v.TryGetValue(out bool b) => b ? "true" : "false",
        JsonValue v when v.TryGetValue(out double d) => d.ToString("0.##", culture),
        JsonArray a => a.Count.ToString(culture),
        _ => Missing,
    };

    private static double? Num(JsonNode? node) => node switch
    {
        JsonValue v when v.TryGetValue(out double d) && double.IsFinite(d) => d,
        JsonValue v when v.TryGetValue(out string? s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double p) && double.IsFinite(p) => p,
        _ => null,
    };

    private static DateTime? Date(JsonNode node)
    {
        if (Num(node) is double n && node is JsonValue v && !v.TryGetValue(out string? _))
        {
            if (n > 1e14 || n < 0) return null;
            return (n > 1e11 ? DateTimeOffset.FromUnixTimeMilliseconds((long)n) : DateTimeOffset.FromUnixTimeSeconds((long)n)).LocalDateTime;
        }
        return node is JsonValue s && s.TryGetValue(out string? text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? at.LocalDateTime
            : null;
    }

    private static string Short(string text, int max) => text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";

    // ---------------------------------------------------------------- Drawing

    /// <summary>
    /// The design on the dock and its panel. <paramref name="history"/> holds each spark line's numbers, by line;
    /// <paramref name="status"/> is a line under the panel (when it was read, or what went wrong).
    /// </summary>
    public static (JsonObject View, double Width, JsonObject Panel) Build(WidgetDesign design, JsonNode? data, IReadOnlyDictionary<int, IReadOnlyList<double>> history,
        DateTime now, string? status, string refreshText, CultureInfo? culture = null, bool compact = false)
    {
        culture ??= CultureInfo.CurrentCulture;
        var parts = new List<JsonObject>();
        double width = 0;
        for (int i = 0; i < design.Lines.Count; i++)
        {
            var line = design.Lines[i];
            double w;
            switch (line.Kind)
            {
                case "bar":
                    double value = Number(line.Text, data, now) is double n ? n / line.Max : 0;
                    parts.Add(View.Bar(value, line.Tone == "default" ? "accent" : line.Tone));
                    w = 72;
                    break;
                case "spark":
                    var values = history.TryGetValue(i, out var h) ? h : [];
                    parts.Add(View.Spark(Scale(values), line.Tone == "default" ? "accent" : line.Tone));
                    w = 72;
                    break;
                default:
                    string text = Fill(line.Text, data, now, culture);
                    parts.Add(View.Text(text, line.Style, line.Tone));
                    w = text.Length * line.Style switch { "display" => 12, "title" => 8.5, "caption" => 6, _ => 7 };
                    break;
            }
            if (design.Layout == "row") width += w + (i > 0 ? 6 : 0);
            else width = Math.Max(width, w);
        }
        var content = design.Layout == "row" ? View.Row(6, [.. parts]) : View.Column(1, [.. parts]);
        var glyph = design.Glyph is { } g ? View.Glyph(int.Parse(g, NumberStyles.HexNumber, CultureInfo.InvariantCulture), 18, "accent") : null;
        var view = glyph is not null ? View.Row(6, glyph, content) : content;
        if (design.Glyph is not null) width += 24;
        width = Math.Clamp(Math.Round(width + 12), 40, 260);
        if (compact)
        {
            // A side edge gives a square: the icon (if any) over the first line, cut short.
            var first = design.Lines[0];
            JsonObject small = first.Kind == "text"
                ? View.Text(Short(Fill(first.Text, data, now, culture), 6), "caption", first.Tone)
                : (JsonObject)parts[0].DeepClone();
            view = View.Column(2, glyph?.DeepClone() as JsonObject, small);
            width = 48;
        }

        string? host = design.Url is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : null;
        var panelLines = new List<JsonObject?> { View.Stack("v", 4, [View.Text(design.Name, "title"), host is null ? null : View.Text(host, "caption", "dim")], "start") };
        panelLines.Add(View.Column(4, [.. parts.Select(p => (JsonObject?)p.DeepClone())]));
        if (status is { Length: > 0 }) panelLines.Add(View.Text(Short(status, 60), "caption", "dim"));
        if (design.Url is not null) panelLines.Add(View.Button("refresh", View.Row(6, View.Glyph(0xE72C, 14), View.Text(refreshText))));
        return (view, width, View.Stack("v", 10, panelLines, "start"));
    }

    private static double[] Scale(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return [];
        double min = values.Min(), max = values.Max(), span = max - min;
        return [.. values.TakeLast(ViewTree.MaxSpark).Select(v => span <= 0 ? 0.5 : (v - min) / span)];
    }
}
