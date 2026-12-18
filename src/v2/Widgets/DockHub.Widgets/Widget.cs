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

    /// <summary>Power saving turned on or off. Timers made with Every adjust by themselves.</summary>
    public virtual void OnPowerChanged() { }

    /// <summary>The widget was removed or the process is stopping. Timers stop by themselves.</summary>
    public virtual void Stop() { }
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

    /// <summary>Shows a view tree, <paramref name="width"/> DIP wide on the dock. Sending the same view again costs nothing.</summary>
    void Show(JsonObject view, double width);

    void SaveSettings();

    /// <summary>
    /// Calls <paramref name="tick"/> every interval on the widget thread. With <paramref name="followsPower"/>, the
    /// interval grows while power saving is on. Ticks never pile up: a slow tick skips the ones it missed.
    /// </summary>
    IDisposable Every(TimeSpan interval, Action tick, bool followsPower = true);

    void Log(string message);
}

/// <summary>
/// App settings widgets follow, sent by the dock. <see cref="Compact"/>: the dock stands on a side edge and a widget
/// gets a square as wide as the bar is thick, so it draws a smaller layout (as 1.x's widgets do there). When these
/// change, the widgets are started again.
/// </summary>
public sealed record WidgetGlobals(string TimeFormat, string Language, bool Compact = false)
{
    public static readonly WidgetGlobals Default = new("System", "System");

    public static WidgetGlobals From(JsonObject? o) => o is null
        ? Default
        : new(o.GetString("timeFormat") ?? "System", o.GetString("language") ?? "System", o.GetBool("compact", false));

    public JsonObject ToJson() => new() { ["timeFormat"] = TimeFormat, ["language"] = Language, ["compact"] = Compact };
}

/// <summary>A kind of widget: its id (as stored in config.json), its name and its variants, the first being the default.</summary>
public sealed record WidgetKind(string Id, string Name, IReadOnlyList<string> Variants, Func<Widget> Create)
{
    public string DefaultVariant => Variants[0];

    public string VariantOrDefault(string? variant) => variant is not null && Variants.Contains(variant) ? variant : DefaultVariant;
}
