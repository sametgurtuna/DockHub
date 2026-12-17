using System.Text.Json.Nodes;

namespace DockHub.Spike.Shared;

/// <summary>
/// The pipe between the dock and the widget process: one JSON object per line, both ways.
/// Widget process to dock: hello, heartbeat, widget (a declarative view tree). Dock to widget process: action, crash, hang.
/// </summary>
public static class Protocol
{
    public const string Hello = "hello";
    public const string Heartbeat = "heartbeat";
    public const string Widget = "widget";
    public const string Action = "action";
    public const string Crash = "crash";
    public const string Hang = "hang";

    public static string Message(string type, Action<JsonObject>? fill = null)
    {
        var o = new JsonObject { ["t"] = type };
        fill?.Invoke(o);
        return o.ToJsonString();
    }

    // View tree nodes. A node is a JSON object with "k" (kind):
    //   stack: o ("h" or "v"), gap, children
    //   text: text, style ("title", "body", "caption"), tone ("normal", "dim", "accent")
    //   bar: value (0..1)
    //   glyph: code (a Segoe Fluent Icons code point, e.g. "E7F4")
    public static JsonObject Stack(string orientation, double gap, params JsonNode[] children)
    {
        var array = new JsonArray();
        foreach (var child in children) array.Add(child);
        return new JsonObject { ["k"] = "stack", ["o"] = orientation, ["gap"] = gap, ["children"] = array };
    }

    public static JsonObject Text(string text, string style = "body", string tone = "normal")
        => new() { ["k"] = "text", ["text"] = text, ["style"] = style, ["tone"] = tone };

    public static JsonObject Bar(double value) => new() { ["k"] = "bar", ["value"] = Math.Clamp(value, 0, 1) };

    public static JsonObject Glyph(string code) => new() { ["k"] = "glyph", ["code"] = code };
}
