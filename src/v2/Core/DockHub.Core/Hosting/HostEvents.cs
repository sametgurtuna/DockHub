using System.Text.Json.Nodes;

namespace DockHub.Core.Hosting;

/// <summary>A widget to run: its id in config.json, its type and variant, and its settings.</summary>
/// <param name="Place">"bar" on the top bar, null on the dock. Added within protocol 1 (older hosts ignore it): a
/// widget that moves starts again and draws at once in its new place.</param>
/// <param name="Compact">This widget's own small layout, when its bar stands on another edge than the dock (the
/// globals' "compact" is the dock's). Added within protocol 1; null leaves the globals' value.</param>
public sealed record WidgetInstance(string Id, string Type, string? Variant, JsonObject? Settings, string? Place = null, bool? Compact = null);

public enum HostState
{
    Starting,
    Running,
    /// <summary>It crashed, hung or exited; a new one is on its way. Widgets keep their last view, dimmed.</summary>
    Restarting,
    /// <summary>It keeps failing (or speaks another protocol): no more restarts until DockHub restarts.</summary>
    Failed,
    Stopped,
}

/// <summary>Something the widget process said or did. Raised on a pool thread: the dock moves it to its UI thread.</summary>
public abstract record HostEvent;

/// <summary>A widget's view, and its panel if it has one.</summary>
public sealed record WidgetViewEvent(string Id, double Width, JsonObject Root, JsonObject? Panel = null) : HostEvent;

/// <summary>A widget failed. With Disabled, it won't run again until DockHub restarts.</summary>
public sealed record WidgetErrorEvent(string Id, string Message, bool Disabled) : HostEvent;

/// <summary>A widget changed its own settings; the dock writes them into its item in config.json.</summary>
public sealed record WidgetSaveEvent(string Id, JsonObject Settings) : HostEvent;

/// <summary>A widget asks for a notification (an alarm, a reminder); the dock shows it.</summary>
public sealed record WidgetNotifyEvent(string Id, string Title, string Body) : HostEvent;

/// <summary>A widget started or stopped doing something the dock follows ("focus": a focus session).</summary>
public sealed record WidgetStateEvent(string Id, string Name, bool On) : HostEvent;

/// <summary>What the widgets know about today, asked for with <see cref="WidgetHostClient.AskFacts"/>.</summary>
public sealed record WidgetFactsEvent(IReadOnlyList<string> Calendar, IReadOnlyList<string> Todos, string? Weather,
    IReadOnlyList<string> Reminders, IReadOnlyList<string> Headlines) : HostEvent
{
    public bool Empty => Calendar.Count == 0 && Todos.Count == 0 && string.IsNullOrWhiteSpace(Weather) && Reminders.Count == 0 && Headlines.Count == 0;
}

public sealed record HostStateEvent(HostState State, string? Reason) : HostEvent;
