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
        new("clock", "Clock", ["analog", "digital", "calendar"], () => new ClockWidget()),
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
        new("weather", "Weather", ["current", "conditions", "hourly"], () => new WeatherWidget()),
        new("air-quality", "Air quality", ["ring", "details"], () => new AirQualityWidget()),
        new("sky", "Moon and sun", ["moon", "sun", "both"], () => new SkyWidget()),
        new("crypto", "Crypto", ["single", "list"], () => new CryptoWidget()),
        new("currency", "Exchange rates", ["single", "list"], () => new CurrencyWidget()),
        new("stocks", "Stocks", ["single", "list"], () => new StocksWidget()),
        new("news", "News", ["ticker", "icon"], () => new NewsWidget()),
        new("holidays", "Holidays", ["next", "compact"], () => new HolidaysWidget()),
        new("prayer", "Prayer times", ["next", "countdown"], () => new PrayerWidget()),
        new("alarm", "Alarm", ["default"], () => new AlarmWidget()),
        new("reminders", "Reminders", ["list", "next", "count"], () => new RemindersWidget()),
        new("calendar", "Calendar", ["next", "compact"], () => new CalendarWidget()),
        new("meetings", "Meetings", ["ring", "timeline"], () => new MeetingsWidget()),
        new("stack", "Stack", ["stack", "details"], () => new StackWidget()),
        new("speed-test", "Speed test", ["number", "details"], () => new SpeedTestWidget()),
        new("gpu", "GPU", ["numbers", "rings", "bars"], () => new GpuWidget()),
        new("temperatures", "Temperatures", ["number", "chart"], () => new TemperatureWidget()),
        new("github", "GitHub", ["status"], () => new GitHubWidget()),
        new("home-assistant", "Home Assistant", ["favorite"], () => new HomeAssistantWidget()),
        new("sports", "Scores", ["score", "compact"], () => new SportsWidget()),
        new("pet", "Pet", ["pet", "named"], () => new PetWidget()),
        new("ai-usage", "AI usage", ["numbers", "rings", "bars"], () => new AiUsageWidget()),
        new("designed", "Designed widget", ["design"], () => new DockHub.Widgets.Design.DesignedWidget()),
    ];

    public static WidgetKind? Find(string? id) => BuiltIn.FirstOrDefault(k => k.Id == id);
}
