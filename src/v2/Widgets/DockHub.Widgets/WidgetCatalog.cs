using DockHub.Widgets.BuiltIn;

namespace DockHub.Widgets;

/// <summary>
/// The widgets DockHub 2.0 has so far. Ids and variant ids are 1.x's, so items people already have on their dock
/// come up by themselves. Types 2.0 hasn't rebuilt yet stay in config.json and are skipped (plans/v2.0-yol-haritasi.md, Faz 5).
/// </summary>
public static class WidgetCatalog
{
    public static IReadOnlyList<WidgetKind> BuiltIn { get; } =
    [
        new("clock", "Clock", ["digital", "analog", "calendar"], () => new ClockWidget()),
        new("system", "CPU and memory", ["numbers", "rings", "bars"], () => new SystemWidget()),
        new("world-clock", "World clock", ["single", "multi"], () => new WorldClockWidget()),
        new("stopwatch", "Stopwatch", ["default"], () => new StopwatchWidget()),
        new("focus", "Focus timer", ["default"], () => new FocusWidget()),
        new("countdown", "Countdown", ["default"], () => new CountdownWidget()),
        new("time-progress", "Time progress", ["bar", "ring"], () => new TimeProgressWidget()),
        new("hydration", "Hydration", ["timer", "progress"], () => new HydrationWidget()),
        new("notes", "Sticky note", ["sticky"], () => new NotesWidget()),
        new("todo", "To do", ["list", "count"], () => new TodoWidget()),
        new("habits", "Habits", ["rings", "list"], () => new HabitsWidget()),
        new("uptime", "Uptime", ["text", "details"], () => new UptimeWidget()),
        new("event-countdown", "Event countdown", ["next", "ring"], () => new EventCountdownWidget()),
        new("chance", "Dice and wheel", ["dice", "text"], () => new ChanceWidget()),
        new("disk", "Disk space", ["ring", "bar", "all"], () => new DiskWidget()),
        new("network", "Network speed", ["numbers", "chart"], () => new NetworkWidget()),
        new("network-info", "Wi-Fi and IP", ["signal", "details"], () => new NetworkInfoWidget()),
        new("ping", "Ping", ["number", "chart"], () => new PingWidget()),
        new("recycle-bin", "Recycle bin", ["icon", "details"], () => new RecycleBinWidget()),
        new("health", "System health", ["ring", "icon"], () => new HealthWidget()),
        new("status", "Status", ["rings", "percent", "icons"], () => new StatusWidget()),
    ];

    public static WidgetKind? Find(string? id) => BuiltIn.FirstOrDefault(k => k.Id == id);
}
