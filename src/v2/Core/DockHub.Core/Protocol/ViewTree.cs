using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DockHub.Core.Protocol;

/// <summary>
/// A widget's view: a small tree of nodes that says what to show, never how it looks. The dock draws it with its own
/// design (DockHub.UI), so every widget, built-in or from the community store, looks like part of DockHub.
///
/// Nodes ("k" is the kind):
/// <list type="bullet">
/// <item>stack: o ("h" or "v"), gap (0-32), align ("start", "center", "end"), children</item>
/// <item>text: text, style ("huge", "display", "title", "body", "caption"), tone, width (optional: a column of a list)</item>
/// <item>bar: value (0-1), tone</item>
/// <item>ring: value (0-1), size (12-64), tone, child (optional, drawn inside)</item>
/// <item>spark: values (up to 60 numbers, 0-1), tone</item>
/// <item>glyph: code (hex code point of a Segoe Fluent Icons glyph), size (10-40), tone</item>
/// <item>spacer: size (0-64)</item>
/// <item>button: action (letters, digits, "-", "_", ":", up to 40), child. The action "panel" is the dock's own: it
/// opens the widget's panel and is never sent back.</item>
/// <item>input: action (as a button's), text (what the box holds), hint (shown while it is empty). Enter sends the
/// action with the text. Only in a panel, where the keyboard reaches it.</item>
/// <item>wrap: text, tone. A paragraph that breaks into lines (a note, a headline); only in a panel.</item>
/// <item>pixels: rows (up to 24 strings of up to 24 characters; "." is empty, any other letter or digit a color),
/// palette (up to 8 of character to "#RRGGBB"), scale (1-4 device independent pixels a dot). A little picture: the
/// pet, an icon of the widget's own.</item>
/// <item>clock: time ("HH:mm" or "HH:mm:ss"), size (20-64). A small analog clock.</item>
/// <item>weather: code (a WMO weather code, 0-99), day (true or false), size (12-64). A colored picture of the weather.</item>
/// <item>tile: code, size (20-48), tone. A glyph on a soft rounded square.</item>
/// <item>paper: color ("yellow", "green", "blue", "pink", "purple", "orange"), child. Colored paper with dark ink; at the
/// root of a widget's view it is the whole card on the dock.</item>
/// </list>
/// A widget may send a second, bigger tree with its view: its panel, opened by a click on the widget.
/// Tones: "default", "dim", "accent", "good", "warn", "bad", and the colors "green", "orange", "red", "blue", "cyan",
/// "magenta", "pink", "purple", "yellow".
/// </summary>
public static class ViewTree
{
    public const int MaxDepth = 8;
    public const int MaxNodes = 200;
    public const int MaxChildren = 32;
    public const int MaxText = 200;
    public const int MaxTotalText = 2000;
    public const int MaxSpark = 60;
    public const int MaxPixels = 24;
    public const int MaxColors = 8;

    private static readonly string[] Tones = ["default", "dim", "accent", "good", "warn", "bad", "green", "orange", "red", "blue", "cyan", "magenta", "pink", "purple", "yellow"];
    private static readonly string[] Papers = ["yellow", "green", "blue", "pink", "purple", "orange"];
    private static readonly string[] Styles = ["huge", "display", "title", "body", "caption"];
    private static readonly string[] Aligns = ["start", "center", "end"];

    /// <summary>
    /// Checks a tree from a widget and returns a clean copy: only known kinds and fields, values clamped to their
    /// ranges, defaults filled in. Null with a reason when the tree breaks a rule (too deep, too big, unknown kind).
    /// </summary>
    public static JsonObject? Validate(JsonNode? root, out string? error)
    {
        var budget = new Budget();
        try
        {
            var clean = Clean(root, 1, budget);
            error = null;
            return clean;
        }
        catch (InvalidViewException e)
        {
            error = e.Message;
            return null;
        }
    }

    /// <summary>
    /// The tree's structure without its data: equal shapes mean the drawn elements can be kept and only their text,
    /// values and glyphs changed (the usual update), instead of drawing the widget anew.
    /// </summary>
    public static string Shape(JsonObject root)
    {
        var shape = new StringBuilder();
        AppendShape(root, shape);
        return shape.ToString();
    }

    private static void AppendShape(JsonObject node, StringBuilder shape)
    {
        string kind = Str(node, "k");
        shape.Append(kind);
        switch (kind)
        {
            case "stack":
                shape.Append(':').Append(Str(node, "o")).Append(':').Append(Str(node, "align")).Append('[');
                if (node["children"] is JsonArray children)
                    foreach (var child in children.OfType<JsonObject>())
                    {
                        AppendShape(child, shape);
                        shape.Append(',');
                    }
                shape.Append(']');
                break;
            case "text":
                shape.Append(':').Append(Str(node, "style")).Append(':').Append(Str(node, "tone")).Append(':').Append(Num(node, "width"));
                break;
            case "ring":
                shape.Append(':').Append(Num(node, "size")).Append(':').Append(Str(node, "tone")).Append('(');
                if (node["child"] is JsonObject inner) AppendShape(inner, shape);
                shape.Append(')');
                break;
            case "button":
                shape.Append(':').Append(Str(node, "action")).Append('(');
                if (node["child"] is JsonObject content) AppendShape(content, shape);
                shape.Append(')');
                break;
            case "glyph":
                shape.Append(':').Append(Num(node, "size")).Append(':').Append(Str(node, "tone"));
                break;
            case "clock" or "weather":
                shape.Append(':').Append(Num(node, "size"));
                break;
            case "tile":
                shape.Append(':').Append(Num(node, "size")).Append(':').Append(Str(node, "tone"));
                break;
            case "paper":
                shape.Append(':').Append(Str(node, "color")).Append('(');
                if (node["child"] is JsonObject sheet) AppendShape(sheet, shape);
                shape.Append(')');
                break;
            case "spacer":
                shape.Append(':').Append(Num(node, "size"));
                break;
            case "pixels":
                // Size only: a new picture of the same size is drawn into the same element.
                shape.Append(':').Append(node["rows"] is JsonArray r ? r.Count : 0).Append('x')
                    .Append(node["rows"] is JsonArray r2 && r2.Count > 0 && r2[0] is JsonValue first ? first.GetValue<string>().Length : 0)
                    .Append('x').Append(Num(node, "scale"));
                break;
            case "input":
                shape.Append(':').Append(Str(node, "action"));
                break;
            default:
                shape.Append(':').Append(Str(node, "tone"));
                break;
        }
    }

    /// <summary>Whether an action name is one a widget may use: letters, digits, "-", "_", ":", up to 40.</summary>
    public static bool IsAction(string action)
        => action.Length is > 0 and <= 40 && action.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or ':');

    private static string ActionOf(JsonObject o)
    {
        string action = Str(o, "action");
        if (!IsAction(action)) throw new InvalidViewException($"action \"{action}\" is not a valid name");
        return action;
    }

    private static string Counted(string text, Budget budget, int max = MaxText)
    {
        if (text.Length > max) text = text[..max];
        budget.Text += text.Length;
        if (budget.Text > MaxTotalText) throw new InvalidViewException($"more than {MaxTotalText} characters of text");
        return text;
    }

    private sealed class Budget
    {
        public int Nodes;
        public int Text;
    }

    private sealed class InvalidViewException(string message) : Exception(message);

    private static JsonObject Clean(JsonNode? node, int depth, Budget budget)
    {
        if (node is not JsonObject o) throw new InvalidViewException("a node is not an object");
        if (depth > MaxDepth) throw new InvalidViewException($"deeper than {MaxDepth}");
        if (++budget.Nodes > MaxNodes) throw new InvalidViewException($"more than {MaxNodes} nodes");

        string kind = Str(o, "k");
        var clean = new JsonObject { ["k"] = kind };
        switch (kind)
        {
            case "stack":
            {
                clean["o"] = Str(o, "o") == "h" ? "h" : "v";
                clean["gap"] = Clamp(Num(o, "gap", 4), 0, 32);
                clean["align"] = OneOf(Str(o, "align"), Aligns, "center");
                var children = new JsonArray();
                if (o["children"] is JsonArray list)
                {
                    if (list.Count > MaxChildren) throw new InvalidViewException($"a stack has more than {MaxChildren} children");
                    foreach (var child in list) children.Add(Clean(child, depth + 1, budget));
                }
                clean["children"] = children;
                break;
            }
            case "text":
            {
                string text = Str(o, "text");
                if (text.Length > MaxText) text = text[..MaxText];
                budget.Text += text.Length;
                if (budget.Text > MaxTotalText) throw new InvalidViewException($"more than {MaxTotalText} characters of text");
                clean["text"] = text;
                clean["style"] = OneOf(Str(o, "style"), Styles, "body");
                if (o["width"] is not null) clean["width"] = Clamp(Num(o, "width", 0), 8, 400);
                clean["tone"] = OneOf(Str(o, "tone"), Tones, "default");
                break;
            }
            case "bar":
                clean["value"] = Clamp(Num(o, "value", 0), 0, 1);
                clean["tone"] = OneOf(Str(o, "tone"), Tones, "accent");
                break;
            case "ring":
                clean["value"] = Clamp(Num(o, "value", 0), 0, 1);
                clean["size"] = Clamp(Num(o, "size", 32), 12, 64);
                clean["tone"] = OneOf(Str(o, "tone"), Tones, "accent");
                if (o["child"] is JsonObject inner) clean["child"] = Clean(inner, depth + 1, budget);
                break;
            case "spark":
            {
                var values = new JsonArray();
                if (o["values"] is JsonArray list)
                    foreach (var v in list.TakeLast(MaxSpark))
                        values.Add(Clamp(NumberOf(v) ?? 0, 0, 1));
                clean["values"] = values;
                clean["tone"] = OneOf(Str(o, "tone"), Tones, "accent");
                break;
            }
            case "glyph":
                clean["code"] = GlyphOf(o);
                clean["size"] = Clamp(Num(o, "size", 16), 10, 40);
                clean["tone"] = OneOf(Str(o, "tone"), Tones, "default");
                break;
            case "clock":
            {
                string time = Str(o, "time");
                if (!TimeOnly.TryParseExact(time, ["HH:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    throw new InvalidViewException($"clock time \"{time}\" is not HH:mm or HH:mm:ss");
                clean["time"] = time;
                clean["size"] = Clamp(Num(o, "size", 30), 20, 64);
                break;
            }
            case "weather":
                clean["code"] = (int)Clamp(Num(o, "code", 3), 0, 99);
                clean["day"] = o["day"] is not JsonValue day || day.GetValueKind() != JsonValueKind.False;
                clean["size"] = Clamp(Num(o, "size", 28), 12, 64);
                break;
            case "tile":
                clean["code"] = GlyphOf(o);
                clean["size"] = Clamp(Num(o, "size", 34), 20, 48);
                clean["tone"] = OneOf(Str(o, "tone"), Tones, "default");
                break;
            case "paper":
                clean["color"] = OneOf(Str(o, "color"), Papers, "yellow");
                clean["child"] = Clean(o["child"], depth + 1, budget);
                break;
            case "spacer":
                clean["size"] = Clamp(Num(o, "size", 4), 0, 64);
                break;
            case "button":
                clean["action"] = ActionOf(o);
                clean["child"] = Clean(o["child"], depth + 1, budget);
                break;
            case "input":
                clean["action"] = ActionOf(o);
                clean["text"] = Counted(Str(o, "text"), budget);
                clean["hint"] = Counted(Str(o, "hint"), budget);
                break;
            case "wrap":
                clean["text"] = Counted(Str(o, "text"), budget, MaxText * 3);
                clean["tone"] = OneOf(Str(o, "tone"), Tones, "default");
                break;
            case "pixels":
            {
                if (o["rows"] is not JsonArray rows || rows.Count is 0 or > MaxPixels) throw new InvalidViewException($"pixels need 1 to {MaxPixels} rows");
                int width = -1;
                var cleanRows = new JsonArray();
                foreach (var row in rows)
                {
                    string line = row is JsonValue rv && rv.GetValueKind() == JsonValueKind.String ? rv.GetValue<string>() : "";
                    if (line.Length is 0 or > MaxPixels || !line.All(c => c == '.' || char.IsAsciiLetterOrDigit(c)))
                        throw new InvalidViewException($"a row of pixels is 1 to {MaxPixels} letters, digits or dots");
                    if (width >= 0 && line.Length != width) throw new InvalidViewException("rows of pixels differ in length");
                    width = line.Length;
                    cleanRows.Add(line);
                }
                var palette = new JsonObject();
                if (o["palette"] is JsonObject colors)
                {
                    if (colors.Count > MaxColors) throw new InvalidViewException($"more than {MaxColors} pixel colors");
                    foreach (var (key, value) in colors)
                    {
                        string color = value is JsonValue cv && cv.GetValueKind() == JsonValueKind.String ? cv.GetValue<string>() : "";
                        if (key.Length != 1 || !char.IsAsciiLetterOrDigit(key[0]) || !IsColor(color))
                            throw new InvalidViewException($"pixel color \"{key}\" is not a letter with a #RRGGBB color");
                        palette[key] = color.ToUpperInvariant();
                    }
                }
                clean["rows"] = cleanRows;
                clean["palette"] = palette;
                clean["scale"] = Clamp(Math.Round(Num(o, "scale", 2)), 1, 4);
                break;
            }
            default:
                throw new InvalidViewException($"unknown node kind \"{kind}\"");
        }
        return clean;
    }

    private static string GlyphOf(JsonObject o)
    {
        string code = Str(o, "code");
        if (!int.TryParse(code, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int point) || point < 0x20 || point > 0x10FFFF
            || point is >= 0xD800 and <= 0xDFFF)
            throw new InvalidViewException($"glyph code \"{code}\" is not a character");
        return point.ToString("X4", CultureInfo.InvariantCulture);
    }

    private static bool IsColor(string color) => color.Length == 7 && color[0] == '#' && color[1..].All(Uri.IsHexDigit);

    private static string Str(JsonObject o, string name) => o[name] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : "";

    private static double Num(JsonObject o, string name, double fallback = 0) => NumberOf(o[name]) ?? fallback;

    /// <summary>A finite number, whether it came from parsed JSON or was set in code.</summary>
    private static double? NumberOf(JsonNode? node)
    {
        if (node is not JsonValue v || v.GetValueKind() != JsonValueKind.Number) return null;
        double? d = v.TryGetValue(out double a) ? a : v.TryGetValue(out int b) ? b : v.TryGetValue(out long c) ? c
            : v.TryGetValue(out float f) ? f : v.TryGetValue(out decimal m) ? (double)m : null;
        return d is double x && double.IsFinite(x) ? x : null;
    }

    private static double Clamp(double value, double min, double max) => double.IsFinite(value) ? Math.Clamp(value, min, max) : min;

    private static string OneOf(string value, string[] allowed, string fallback) => Array.IndexOf(allowed, value) >= 0 ? value : fallback;
}
