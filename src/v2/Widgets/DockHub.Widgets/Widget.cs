using DockHub.Core.Language;
using System.Text.Json.Nodes;
using DockHub.Core.Settings;

namespace DockHub.Widgets;

/// <summary>
/// A widget. It runs in the widget process, on that process's widget thread (one call at a time, never two at
/// once), and says what to show with a view tree (DockHub.Core.Protocol.View). The dock draws it. A widget that
/// throws is reported and, after a few errors, stopped; one that stops answering is named and the process restarts.
/// </summary>
public abstract class Widget
{
    private IWidgetContext? _context;

    protected IWidgetContext Context => _context ?? throw new InvalidOperationException("The widget hasn't started.");

    internal void Attach(IWidgetContext context) => _context = context;

    /// <summary>Show something right away, then set up updates with <see cref="IWidgetContext.Every"/>.</summary>
    public virtual void Start() { }

    /// <summary>A button in the view was pressed; <paramref name="action"/> is its name.</summary>
    public virtual void OnAction(string action) { }

    /// <summary>Enter was pressed in a text box of the panel; <paramref name="text"/> is what it held.</summary>
    public virtual void OnInput(string action, string text) { }

    /// <summary>The panel opened or closed: what only it shows (running seconds) can wait until it is open.</summary>
    public virtual void OnPanel(bool open) { }

    /// <summary>Power saving turned on or off. Timers made with Every adjust by themselves.</summary>
    public virtual void OnPowerChanged() { }

    /// <summary>The widget was removed or the process is stopping. Timers stop by themselves.</summary>
    public virtual void Stop() { }

    /// <summary>A text in DockHub's language (System follows Windows); German and Spanish come from the tables, by the English words.</summary>
    protected string T(string english, string turkish) => Phrases.Pick(Context.Globals.Code, english, turkish);

    protected string T(Phrase english, Phrase turkish) => Phrases.Pick(Context.Globals.Code, english, turkish);
}

/// <summary>What a widget can do.</summary>
public interface IWidgetContext
{
    string InstanceId { get; }

    string Variant { get; }

    /// <summary>The widget's own settings. Change them, then call <see cref="SaveSettings"/> to keep them.</summary>
    JsonObject Settings { get; }

    /// <summary>Settings of the whole app a widget may follow (clock format, language).</summary>
    WidgetGlobals Globals { get; }

    bool PowerSaving { get; }

    /// <summary>
    /// Shows a view tree, <paramref name="width"/> DIP wide on the dock, and the bigger <paramref name="panel"/> a click
    /// opens (a button with the action "panel", or anywhere on a widget without buttons). Sending the same again costs nothing.
    /// </summary>
    void Show(JsonObject view, double width, JsonObject? panel = null);

    void SaveSettings();

    /// <summary>
    /// The widget's data file, kept beside config.json in the data folder as 1.x keeps it ("todo-&lt;item id&gt;" by
    /// default, so 1.x's notes, tasks and habits come up in 2.0). An empty object when there is none.
    /// </summary>
    JsonObject LoadData(string? name = null);

    /// <summary>Writes the data file (whole, then swapped in, so a crash never leaves half of it).</summary>
    void SaveData(JsonObject data, string? name = null);

    /// <summary>
    /// Calls <paramref name="tick"/> every interval on the widget thread. With <paramref name="followsPower"/>, the
    /// interval grows while power saving is on. Ticks never pile up: a slow tick skips the ones it missed.
    /// </summary>
    IDisposable Every(TimeSpan interval, Action tick, bool followsPower = true);

    void Log(string message);

    /// <summary>A notification from the dock (an alarm rang, a reminder is due): a title and a line or two.</summary>
    void Notify(string title, string body = "");

    /// <summary>Tells the dock that something it follows started or stopped ("focus": a focus session runs).</summary>
    void Report(string name, bool on);

    /// <summary>
    /// Runs slow work (a network call, a ping) off the widget thread, then <paramref name="done"/> back on it with the
    /// result, or <paramref name="failed"/> with what went wrong. Nothing comes back once the widget has stopped.
    /// </summary>
    void Run<T>(Func<Task<T>> work, Action<T> done, Action<Exception>? failed = null);

    /// <summary>The settings of the first widget of a type on the dock (a place the Weather widget has), or null.</summary>
    JsonObject? SettingsOf(string type);
}

/// <summary>
/// App settings widgets follow, sent by the dock. <see cref="Compact"/>: the dock stands on a side edge and a widget
/// gets a square as wide as the bar is thick, so it draws a smaller layout (as 1.x's widgets do there). When these
/// change, the widgets are started again.
/// </summary>
public sealed record WidgetGlobals(string TimeFormat, string Language, bool Compact = false, string? DataDir = null)
{
    public static readonly WidgetGlobals Default = new("System", "System");

    public static WidgetGlobals From(JsonObject? o) => o is null
        ? Default
        : new(o.GetString("timeFormat") ?? "System", o.GetString("language") ?? "System", o.GetBool("compact", false), o.GetString("data"));

    /// <summary>The language to write in: "en", "tr", "de" or "es".</summary>
    public string Code => Phrases.CodeOf(Enum.TryParse<UiLanguage>(Language, out var language) ? language : UiLanguage.System);

    public JsonObject ToJson()
    {
        var o = new JsonObject { ["timeFormat"] = TimeFormat, ["language"] = Language, ["compact"] = Compact };
        if (DataDir is not null) o["data"] = DataDir;
        return o;
    }
}

/// <summary>A kind of widget: its id (as stored in config.json), its name and its variants, the first being the default.</summary>
public sealed record WidgetKind(string Id, string Name, IReadOnlyList<string> Variants, Func<Widget> Create)
{
    public string DefaultVariant => Variants[0];

    public string VariantOrDefault(string? variant) => variant is not null && Variants.Contains(variant) ? variant : DefaultVariant;
}
