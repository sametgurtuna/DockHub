using System.Globalization;
using System.Text.Json.Nodes;

namespace DockHub.Core.Protocol;

/// <summary>Builders for view trees (see <see cref="ViewTree"/>), for widget authors.</summary>
public static class View
{
    public static JsonObject Row(double gap, params JsonObject?[] children) => Stack("h", gap, children);

    public static JsonObject Column(double gap, params JsonObject?[] children) => Stack("v", gap, children);

    /// <summary>Lines of text under each other, all starting at the left: a value with its caption beside an icon.</summary>
    public static JsonObject Lines(params JsonObject?[] children) => Stack("v", 0, children, "start");

    public static JsonObject Stack(string orientation, double gap, IEnumerable<JsonObject?> children, string align = "center")
    {
        var array = new JsonArray();
        foreach (var child in children)
            if (child is not null) array.Add(child);
        return new JsonObject { ["k"] = "stack", ["o"] = orientation, ["gap"] = gap, ["align"] = align, ["children"] = array };
    }

    public static JsonObject Text(string text, string style = "body", string tone = "default")
        => new() { ["k"] = "text", ["text"] = text, ["style"] = style, ["tone"] = tone };

    /// <summary>A text as wide as this whatever it says, from its left edge: the columns of a list line up.</summary>
    public static JsonObject Cell(string text, double width, string style = "body", string tone = "default")
    {
        var cell = Text(text, style, tone);
        cell["width"] = width;
        return cell;
    }

    public static JsonObject Bar(double value, string tone = "accent") => new() { ["k"] = "bar", ["value"] = Math.Clamp(value, 0, 1), ["tone"] = tone };

    public static JsonObject Ring(double value, double size = 32, string tone = "accent", JsonObject? child = null)
    {
        var ring = new JsonObject { ["k"] = "ring", ["value"] = Math.Clamp(value, 0, 1), ["size"] = size, ["tone"] = tone };
        if (child is not null) ring["child"] = child;
        return ring;
    }

    public static JsonObject Spark(IEnumerable<double> values, string tone = "accent")
    {
        var array = new JsonArray();
        foreach (double v in values) array.Add(Math.Clamp(v, 0, 1));
        return new JsonObject { ["k"] = "spark", ["values"] = array, ["tone"] = tone };
    }

    /// <summary>A Segoe Fluent Icons glyph by its code point, such as 0xE7F4.</summary>
    public static JsonObject Glyph(int code, double size = 16, string tone = "default")
        => new() { ["k"] = "glyph", ["code"] = code.ToString("X4", CultureInfo.InvariantCulture), ["size"] = size, ["tone"] = tone };

    /// <summary>A little picture: rows of characters ("." empty), each other character a color of <paramref name="palette"/>.</summary>
    public static JsonObject Pixels(IEnumerable<string> rows, IReadOnlyDictionary<char, string> palette, double scale = 2)
    {
        var colors = new JsonObject();
        foreach (var (key, color) in palette) colors[key.ToString()] = color;
        return new JsonObject { ["k"] = "pixels", ["rows"] = new JsonArray([.. rows.Select(r => (JsonNode?)JsonValue.Create(r))]), ["palette"] = colors, ["scale"] = scale };
    }

    /// <summary>A small analog clock showing "HH:mm" or "HH:mm:ss" (then with a second hand).</summary>
    public static JsonObject Clock(string time, double size = 30) => new() { ["k"] = "clock", ["time"] = time, ["size"] = size };

    /// <summary>A colored picture of the weather: a WMO weather code, by day or by night.</summary>
    public static JsonObject Weather(int code, bool day = true, double size = 28) => new() { ["k"] = "weather", ["code"] = code, ["day"] = day, ["size"] = size };

    /// <summary>A glyph on a soft rounded square.</summary>
    public static JsonObject Tile(int code, double size = 34, string tone = "default")
        => new() { ["k"] = "tile", ["code"] = code.ToString("X4", CultureInfo.InvariantCulture), ["size"] = size, ["tone"] = tone };

    /// <summary>Colored paper with dark ink on it: on the dock, the whole card. Colors: yellow, green, blue, pink, purple, orange.</summary>
    public static JsonObject Paper(string color, JsonObject child) => new() { ["k"] = "paper", ["color"] = color, ["child"] = child };

    public static JsonObject Spacer(double size) => new() { ["k"] = "spacer", ["size"] = size };

    public static JsonObject Button(string action, JsonObject child) => new() { ["k"] = "button", ["action"] = action, ["child"] = child };

    /// <summary>A text box (panels only). Enter sends <paramref name="action"/> with what was typed.</summary>
    public static JsonObject Input(string action, string text = "", string hint = "")
        => new() { ["k"] = "input", ["action"] = action, ["text"] = text, ["hint"] = hint };

    /// <summary>A paragraph that breaks into lines (panels only).</summary>
    public static JsonObject Wrap(string text, string tone = "default") => new() { ["k"] = "wrap", ["text"] = text, ["tone"] = tone };

    /// <summary>The button that opens the widget's panel; the dock handles it.</summary>
    public const string OpenPanel = "panel";

    /// <summary>Sent to a widget when its panel opened and when it closed.</summary>
    public const string PanelOpened = "panel:opened", PanelClosed = "panel:closed";
}
