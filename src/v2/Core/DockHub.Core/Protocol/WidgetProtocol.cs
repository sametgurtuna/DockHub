using System.Text.Json.Nodes;

namespace DockHub.Core.Protocol;

/// <summary>
/// How the dock and the widget process talk: one JSON object per line over a named pipe that only the current user
/// can open (no network). Every message has "t" (its type); "hello" carries the protocol version, and a dock refuses
/// a host that speaks another one.
/// </summary>
public static class WidgetProtocol
{
    /// <summary>2: panels, text boxes and paragraphs (input, wrap), and an action's text.</summary>
    public const int Version = 2;

    /// <summary>The longest line either side accepts; longer ones are dropped.</summary>
    public const int MaxLineBytes = 256 * 1024;

    /// <summary>The host's heartbeat; the dock restarts a host that is silent for <see cref="SilenceLimit"/>.</summary>
    public static readonly TimeSpan HeartbeatEvery = TimeSpan.FromSeconds(1);

    public static readonly TimeSpan SilenceLimit = TimeSpan.FromSeconds(2.5);

    // Host to dock.

    /// <summary>{ v, pid, types: [...] }: the host is ready and says which widget types it has.</summary>
    public const string Hello = "hello";

    public const string Heartbeat = "heartbeat";

    /// <summary>{ id, width, root, panel? }: a widget instance's view and its panel (see <see cref="ViewTree"/>).</summary>
    public const string View = "view";

    /// <summary>{ id?, message }: a widget failed; the others keep running.</summary>
    public const string Error = "error";

    /// <summary>{ id, settings }: a widget changed its own settings (a note's text, a counter); the dock saves them.</summary>
    public const string Save = "save";

    /// <summary>{ id, title, body }: a widget asks for a notification (an alarm rang, a reminder is due). Added within
    /// protocol 2: an older dock ignores it.</summary>
    public const string Notify = "notify";

    /// <summary>{ id, name, on }: something a widget is doing that the dock follows (name "focus": a focus session runs).
    /// Added within protocol 2: an older dock ignores it.</summary>
    public const string State = "state";

    // Dock to host.

    /// <summary>{ instances: [{ id, type, variant, settings }], saving }: run exactly these widgets.</summary>
    public const string Run = "run";

    /// <summary>{ id, action, text? }: the user pressed something in a widget, or pressed Enter in a text box.</summary>
    public const string Action = "action";

    /// <summary>{ saving }: power saving turned on or off; widgets update less often while it is on.</summary>
    public const string Power = "power";

    /// <summary>{ news }: asks what the running widgets know about today, for the assistant's daily summary. The host
    /// answers with the same type: { calendar: [...], todos: [...], weather?, reminders: [...], headlines: [...] }. Added
    /// within protocol 2: an older host doesn't answer.</summary>
    public const string Facts = "facts";

    /// <summary>{ kind: "crash" | "hang" }: tests only, to see the dock recover.</summary>
    public const string Fault = "fault";

    public static JsonObject Message(string type, Action<JsonObject>? fill = null)
    {
        var message = new JsonObject { ["t"] = type };
        fill?.Invoke(message);
        return message;
    }

    public static string? TypeOf(JsonObject message) => message["t"] is JsonValue v && v.TryGetValue(out string? t) ? t : null;

    /// <summary>One line on the wire.</summary>
    public static string Serialize(JsonObject message) => message.ToJsonString();
}
