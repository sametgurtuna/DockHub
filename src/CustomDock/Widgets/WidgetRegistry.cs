using System.Windows;
using System.Windows.Media;
using CustomDock.Core;
using CustomDock.Services;

namespace CustomDock.Widgets;

public sealed record WidgetVariant(string Id, string EnglishName, WidgetWidth Width = WidgetWidth.Auto)
{
    /// <summary>Display name in the interface language.</summary>
    public string Name => L.T(EnglishName);
}

/// <summary>Metadata, variants, and factory methods for a widget type.</summary>
public sealed class WidgetDescriptor
{
    private Geometry? _icon;

    public required string Id { get; init; }

    private string _name = "";
    private string _description = "";

    /// <summary>Display name in the interface language (the English name is the translation key).</summary>
    public required string Name { get => L.T(_name); init => _name = value; }

    public required string Category { get; init; }

    public required string Description { get => L.T(_description); init => _description = value; }

    /// <summary>The untranslated name and description (the translation keys).</summary>
    internal string EnglishName => _name;

    internal string EnglishDescription => _description;

    /// <summary>Outline icon drawn in a 24×24 box.</summary>
    public required string IconPath { get; init; }

    public string AccentKey { get; init; } = "AccentBlueBrush";

    public required IReadOnlyList<WidgetVariant> Variants { get; init; }

    public string DefaultVariant => Variants[0].Id;

    public required Func<WidgetBase> Factory { get; init; }

    /// <summary>Per-item settings class (null if none).</summary>
    public Type? SettingsType { get; init; }

    /// <summary>The release that brought the widget ("1.4.2"); the gallery marks those of <see cref="WidgetRegistry.NewIn"/> as new.</summary>
    public string? Since { get; init; }

    public bool IsNew => Since is not null && WidgetRegistry.NewIn.Contains(Since);

    /// <summary>Custom settings view. If null, the DataTemplate in Settings/WidgetSettingsTemplates.xaml is used.</summary>
    public Func<object, FrameworkElement>? SettingsViewFactory { get; init; }

    public Geometry Icon
    {
        get
        {
            if (_icon is null)
            {
                _icon = Geometry.Parse(IconPath);
                _icon.Freeze();
            }
            return _icon;
        }
    }

    public string VariantName(string? variant) => Variants.FirstOrDefault(v => v.Id == variant)?.Name ?? Variants[0].Name;

    public WidgetBase Create(DockItem item)
    {
        var widget = Factory();
        widget.Descriptor = this;
        widget.Item = item;
        return widget;
    }
}

public static class WidgetCategories
{
    public const string Clocks = "Clocks";
    public const string Reminders = "Reminders";
    public const string Notes = "Sticky notes";
    public const string Media = "Media";
    public const string System = "System";
    public const string Weather = "Weather";
    public const string AI = "AI";
    public const string Productivity = "Productivity";
    public const string Info = "Info";
    public const string Fun = "Fun";

    public const string Web = "Web widgets";

    public static readonly string[] Ordered = { Clocks, Reminders, Productivity, Notes, Media, System, Weather, Info, Fun, AI, Web };
}

/// <summary>
/// All available widgets. To add a new widget:
/// 1) Create a UserControl derived from WidgetBase,
/// 2) (optional) Add a settings class derived from ObservableObject and a DataTemplate,
/// 3) Add a WidgetDescriptor to the list below.
/// </summary>
public static class WidgetRegistry
{
    /// <summary>The widgets with one of these <see cref="WidgetDescriptor.Since"/> get the gallery's New badge and shelf.</summary>
    public static readonly string[] NewIn = { "1.6.0" };

    private const string ClockIcon = "M12,3 A9,9 0 1 1 11.99,3 Z M12,7 V12 L15,14";

    public static IReadOnlyList<WidgetDescriptor> All { get; } = new List<WidgetDescriptor>
    {
        // ------------------------------------------------ Clocks
        new()
        {
            Id = "clock", Name = "Clock", Category = WidgetCategories.Clocks,
            Description = "Clock and date. Analog, digital, or calendar view; calendar view also displays the next reminder.",
            IconPath = ClockIcon, AccentKey = "AccentOrangeBrush",
            Variants = new[] { new WidgetVariant("analog", "Analog", WidgetWidth.Standard), new WidgetVariant("digital", "Digital", WidgetWidth.Standard), new WidgetVariant("calendar", "Calendar", WidgetWidth.Wide) },
            Factory = () => new ClockWidget(), SettingsType = typeof(ClockSettings),
        },
        new()
        {
            Id = "world-clock", Name = "World clock", Category = WidgetCategories.Clocks,
            Description = "Clocks for different cities.",
            IconPath = "M12,3 A9,9 0 1 1 11.99,3 Z M3,12 H21 M12,3 C15,6 15,18 12,21 C9,18 9,6 12,3 Z", AccentKey = "AccentBlueBrush",
            Variants = new[] { new WidgetVariant("single", "Single city", WidgetWidth.Standard), new WidgetVariant("multi", "Multiple cities", WidgetWidth.Standard) },
            Factory = () => new WorldClockWidget(), SettingsType = typeof(WorldClockSettings),
            SettingsViewFactory = s => new WorldClockSettingsView((WorldClockSettings)s),
        },
        new()
        {
            Id = "stopwatch", Name = "Stopwatch", Category = WidgetCategories.Clocks,
            Description = "Click to start/stop, right-click to reset.",
            IconPath = "M12,5 A8,8 0 1 1 11.99,5 Z M12,9 V13 M10,2 H14 M19,6 L20.5,4.5", AccentKey = "AccentOrangeBrush",
            Variants = new[] { new WidgetVariant("default", "Stopwatch", WidgetWidth.Standard) },
            Factory = () => new StopwatchWidget(),
        },
        new()
        {
            Id = "focus", Name = "Focus timer", Category = WidgetCategories.Clocks,
            Description = "Pomodoro-style focus and break timer; sends notifications when time expires.",
            IconPath = "M12,3 A9,9 0 1 1 11.99,3 Z M12,6 A6,6 0 0 1 18,12", AccentKey = "AccentOrangeBrush",
            Variants = new[] { new WidgetVariant("default", "Focus timer", WidgetWidth.Standard) },
            Factory = () => new FocusWidget(), SettingsType = typeof(FocusSettings),
        },
        new()
        {
            Id = "countdown", Name = "Countdown", Category = WidgetCategories.Clocks,
            Description = "Countdown with presets; sends notification when finished.",
            IconPath = "M12,5 A8,8 0 1 1 11.99,5 Z M12,13 L15,10 M10,2 H14", AccentKey = "AccentYellowBrush",
            Variants = new[] { new WidgetVariant("default", "Countdown", WidgetWidth.Standard) },
            Factory = () => new CountdownWidget(), SettingsType = typeof(CountdownSettings),
        },
        new()
        {
            Id = "alarm", Name = "Alarm", Category = WidgetCategories.Clocks,
            Description = "Notification at a specific time (optional daily repeat).",
            IconPath = "M12,6 A7,7 0 1 1 11.99,6 Z M12,9 V13 L14,14 M4,5 L7,2.5 M20,5 L17,2.5", AccentKey = "AccentRedBrush",
            Variants = new[] { new WidgetVariant("default", "Alarm", WidgetWidth.Standard) },
            Factory = () => new AlarmWidget(), SettingsType = typeof(AlarmSettings),
        },
        new()
        {
            Id = "time-progress", Name = "Time progress", Category = WidgetCategories.Clocks,
            Description = "Elapsed progress of the day, week, month, or year.",
            IconPath = "M3,8 H21 V16 H3 Z M6,8 V16 M9,8 V16 M12,8 V16", AccentKey = "AccentPurpleBrush",
            Variants = new[] { new WidgetVariant("bar", "Bar", WidgetWidth.Wide), new WidgetVariant("ring", "Ring", WidgetWidth.Standard) },
            Factory = () => new TimeProgressWidget(), SettingsType = typeof(TimeProgressSettings),
        },

        // ------------------------------------------------ Reminders
        new()
        {
            Id = "hydration", Name = "Hydration", Category = WidgetCategories.Reminders,
            Description = "Countdown to next water reminder and daily goal. Click to add a glass.",
            IconPath = "M12,3 C12,3 5.5,10 5.5,14.5 A6.5,6.5 0 0 0 18.5,14.5 C18.5,10 12,3 12,3 Z", AccentKey = "AccentCyanBrush",
            Variants = new[] { new WidgetVariant("timer", "Timer", WidgetWidth.Standard), new WidgetVariant("progress", "Daily goal", WidgetWidth.Standard) },
            Factory = () => new HydrationWidget(), SettingsType = typeof(HydrationSettings),
        },
        new()
        {
            Id = "reminders", Name = "Reminders", Category = WidgetCategories.Reminders,
            Description = "Add reminders with text and time; shows a Windows notification when due.",
            IconPath = "M8,6 H20 M8,12 H20 M8,18 H20 M4,6 H4.5 M4,12 H4.5 M4,18 H4.5", AccentKey = "AccentBlueBrush",
            Variants = new[] { new WidgetVariant("list", "List", WidgetWidth.Wide), new WidgetVariant("next", "Next", WidgetWidth.Wide), new WidgetVariant("count", "Count", WidgetWidth.Standard) },
            Factory = () => new RemindersWidget(),
        },

        // ------------------------------------------------ Notes
        new()
        {
            Id = "notes", Name = "Sticky note", Category = WidgetCategories.Notes,
            Description = "Color-customizable, auto-saving sticky note.",
            IconPath = "M5,4 H19 V14 L14,20 H5 Z M14,20 V14 H19", AccentKey = "AccentYellowBrush",
            Variants = new[] { new WidgetVariant("sticky", "Sticky note", WidgetWidth.Wide) },
            Factory = () => new NotesWidget(), SettingsType = typeof(NotesSettings),
        },

        // ------------------------------------------------ Media
        new()
        {
            Id = "media", Name = "Now playing", Category = WidgetCategories.Media,
            Description = "Track info and controls from Spotify, YouTube Music, browsers, etc. (Windows SMTC).",
            IconPath = "M9,17 V5 L20,3 V15 M9,17 A2.5,2.5 0 1 1 4,17 A2.5,2.5 0 1 1 9,17 Z M20,15 A2.5,2.5 0 1 1 15,15 A2.5,2.5 0 1 1 20,15 Z", AccentKey = "AccentPinkBrush",
            Variants = new[] { new WidgetVariant("full", "Full", WidgetWidth.Wide), new WidgetVariant("compact", "Compact", WidgetWidth.Wide), new WidgetVariant("mini", "Mini", WidgetWidth.Compact) },
            Factory = () => new MediaWidget(), SettingsType = typeof(MediaSettings),
        },

        // ------------------------------------------------ System
        new()
        {
            Id = "system", Name = "CPU and memory", Category = WidgetCategories.System,
            Description = "Live CPU and memory usage.",
            IconPath = "M3,12 H7 L10,4 L14,20 L17,12 H21", AccentKey = "AccentMagentaBrush",
            Variants = new[] { new WidgetVariant("numbers", "Numbers", WidgetWidth.Standard), new WidgetVariant("rings", "Rings", WidgetWidth.Standard), new WidgetVariant("bars", "Bars", WidgetWidth.Wide) },
            Factory = () => new SystemWidget(), SettingsType = typeof(SystemSettings),
        },
        new()
        {
            Id = "network", Name = "Network speed", Category = WidgetCategories.System,
            Description = "Real-time download and upload speeds.",
            IconPath = "M8,4 V20 M4,16 L8,20 L12,16 M16,20 V4 M12,8 L16,4 L20,8", AccentKey = "AccentBlueBrush",
            Variants = new[] { new WidgetVariant("numbers", "Numbers only", WidgetWidth.Standard), new WidgetVariant("chart", "Chart", WidgetWidth.Wide) },
            Factory = () => new NetworkWidget(),
        },
        new()
        {
            Id = "status", Name = "Status", Category = WidgetCategories.System,
            Description = "Battery, disk, memory, and CPU usage rings.",
            IconPath = "M12,4 A8,8 0 1 1 11.99,4 Z M12,8 A4,4 0 1 1 11.99,8 Z", AccentKey = "AccentGreenBrush",
            Variants = new[] { new WidgetVariant("rings", "Rings", WidgetWidth.Standard), new WidgetVariant("percent", "Percentage ring", WidgetWidth.Standard), new WidgetVariant("icons", "Icon only", WidgetWidth.Compact) },
            Factory = () => new StatusWidget(), SettingsType = typeof(StatusSettings),
        },

        // ------------------------------------------------ Weather
        new()
        {
            Id = "weather", Name = "Weather", Category = WidgetCategories.Weather,
            Description = "Current and hourly weather from Open-Meteo (no API key required).",
            IconPath = "M17.5,19 H8 A5,5 0 1 1 9.6,9.3 A6,6 0 0 1 20.8,11.6 A3.8,3.8 0 0 1 17.5,19 Z", AccentKey = "AccentCyanBrush",
            Variants = new[] { new WidgetVariant("current", "Current", WidgetWidth.Standard), new WidgetVariant("conditions", "Conditions", WidgetWidth.Standard), new WidgetVariant("hourly", "Hourly forecast", WidgetWidth.Wide) },
            Factory = () => new WeatherWidget(), SettingsType = typeof(WeatherSettings),
            SettingsViewFactory = s => new WeatherSettingsView((WeatherSettings)s),
        },

        // ------------------------------------------------ Productivity
        new()
        {
            Id = "calendar", Name = "Calendar", Category = WidgetCategories.Productivity,
            Description = "Your next meeting from Google, Outlook or any iCal (.ics) calendar link, with a Join button for Teams, Meet and Zoom and a reminder before it starts.",
            IconPath = CalendarWidget.Icon, AccentKey = "AccentRedBrush",
            Variants = new[] { new WidgetVariant("next", "Next event", WidgetWidth.Wide), new WidgetVariant("compact", "Time until", WidgetWidth.Compact) },
            Factory = () => new CalendarWidget(), SettingsType = typeof(CalendarSettings),
        },
        new()
        {
            Id = "meetings", Name = "Meetings", Category = WidgetCategories.Productivity,
            Description = "A countdown ring to your next meeting and the time left in the one you're in, today's timeline, and a notch countdown with Join five minutes before.",
            IconPath = MeetingsWidget.Icon, AccentKey = "AccentBlueBrush",
            Variants = new[] { new WidgetVariant("ring", "Ring", WidgetWidth.Compact), new WidgetVariant("timeline", "Timeline", WidgetWidth.Wide) },
            Since = "1.4.2", Factory = () => new MeetingsWidget(), SettingsType = typeof(MeetingSettings),
        },
        new()
        {
            Id = "habits", Name = "Habits", Category = WidgetCategories.Productivity,
            Description = "Up to five daily habits as rings that fill over the week, with streaks and a year grid. Kept only on this PC.",
            IconPath = HabitsWidget.Icon, AccentKey = "AccentGreenBrush",
            Variants = new[] { new WidgetVariant("rings", "Rings", WidgetWidth.Compact), new WidgetVariant("list", "List", WidgetWidth.Standard) },
            Since = "1.4.2", Factory = () => new HabitsWidget(),
        },
        new()
        {
            Id = "clipboard", Name = "Clipboard history", Category = WidgetCategories.Productivity,
            Description = "The last 25 things you copied, text and images. Click to copy again, pin the ones you need. Kept only in memory; password managers are never recorded.",
            IconPath = ClipboardWidget.Icon, AccentKey = "AccentCyanBrush",
            Variants = new[] { new WidgetVariant("latest", "Latest item", WidgetWidth.Wide), new WidgetVariant("icon", "Icon only", WidgetWidth.Compact) },
            Factory = () => new ClipboardWidget(),
        },
        new()
        {
            Id = "stack", Name = "Folder stack", Category = WidgetCategories.Productivity,
            Description = "The newest files of your Downloads (or any) folder. Click to browse, drag files straight into other apps.",
            IconPath = "M4,7.5 A1.5,1.5 0 0 1 5.5,6 H9.5 L11.5,8 H18.5 A1.5,1.5 0 0 1 20,9.5 V18 A1.5,1.5 0 0 1 18.5,19.5 H5.5 A1.5,1.5 0 0 1 4,18 Z M12,10.5 V16 M9.5,13.5 L12,16 L14.5,13.5", AccentKey = "AccentYellowBrush",
            Variants = new[] { new WidgetVariant("stack", "Stack", WidgetWidth.Compact), new WidgetVariant("details", "Detailed", WidgetWidth.Wide) },
            Factory = () => new StackWidget(), SettingsType = typeof(StackSettings),
        },
        new()
        {
            Id = "currency", Name = "Exchange rates", Category = WidgetCategories.Productivity,
            Description = "Daily exchange rates from the European Central Bank and crypto prices (BTC, ETH and more) with the change since the previous day and a two-week trend.",
            IconPath = CurrencyWidget.Icon, AccentKey = "AccentGreenBrush",
            Variants = new[] { new WidgetVariant("single", "Single pair", WidgetWidth.Standard), new WidgetVariant("list", "Several pairs", WidgetWidth.Standard) },
            Factory = () => new CurrencyWidget(), SettingsType = typeof(CurrencySettings),
        },
        new()
        {
            Id = "stocks", Name = "Stocks", Category = WidgetCategories.Productivity,
            Description = "Stock and index prices with the change since the previous close and a month's trend. Delayed prices from Stooq, no API key needed.",
            IconPath = StocksWidget.Icon, AccentKey = "AccentGreenBrush",
            Variants = new[] { new WidgetVariant("single", "Single stock", WidgetWidth.Standard), new WidgetVariant("list", "Several stocks", WidgetWidth.Wide) },
            Factory = () => new StocksWidget(), SettingsType = typeof(StockSettings),
        },
        new()
        {
            Id = "do-not-disturb", Name = "Do not disturb", Category = WidgetCategories.Productivity,
            Description = "Shows whether Do Not Disturb or Focus is on and how many notifications wait. Click to open the notification center and switch it.",
            IconPath = DoNotDisturbWidget.Icon, AccentKey = "AccentPurpleBrush",
            Variants = new[] { new WidgetVariant("icon", "Icon only", WidgetWidth.Compact), new WidgetVariant("status", "Status", WidgetWidth.Standard) },
            Factory = () => new DoNotDisturbWidget(),
        },

        new()
        {
            Id = "todo", Name = "To do", Category = WidgetCategories.Productivity,
            Description = "Today's tasks: a simple list on this PC or today's and overdue tasks from Todoist. Tick to complete, add new ones from the flyout.",
            IconPath = TodoWidget.Icon, AccentKey = "AccentGreenBrush",
            Variants = new[] { new WidgetVariant("list", "List", WidgetWidth.Wide), new WidgetVariant("count", "Count", WidgetWidth.Standard) },
            Factory = () => new TodoWidget(), SettingsType = typeof(TodoSettings),
            SettingsViewFactory = s => new TodoSettingsView((TodoSettings)s),
        },
        new()
        {
            Id = "github", Name = "GitHub", Category = WidgetCategories.Productivity,
            Description = "Your unread GitHub notifications, your open pull requests with the state of their checks, and the ones waiting for your review. With your own token, kept in Credential Manager.",
            IconPath = GitHubWidget.Icon, AccentKey = "AccentPurpleBrush",
            Variants = new[] { new WidgetVariant("status", "Status", WidgetWidth.Standard) },
            Since = "1.6.0", Factory = () => new GitHubWidget(), SettingsType = typeof(GitHubSettings),
            SettingsViewFactory = s => GitHubWidget.SettingsView((GitHubSettings)s),
        },
        new()
        {
            Id = "home-assistant", Name = "Home Assistant", Category = WidgetCategories.Productivity,
            Description = "One Home Assistant entity on the dock, a click on its icon toggles it, and a panel with the lights, switches, scenes and sensors you pick. With your address and a long-lived access token, kept in Credential Manager.",
            IconPath = HomeAssistantWidget.Icon, AccentKey = "AccentBlueBrush",
            Variants = new[] { new WidgetVariant("favorite", "Favorite", WidgetWidth.Standard) },
            Since = "1.6.0", Factory = () => new HomeAssistantWidget(), SettingsType = typeof(HomeAssistantSettings),
            SettingsViewFactory = s => HomeAssistantWidget.SettingsView((HomeAssistantSettings)s),
        },
        new()
        {
            Id = "control-center", Name = "Control center", Category = WidgetCategories.System,
            Description = "A button for the control center: Wi-Fi, Bluetooth, sound, brightness, dark mode and the other quick settings in one panel.",
            IconPath = ControlCenterWidget.Icon, AccentKey = "AccentBlueBrush",
            Variants = new[] { new WidgetVariant("icon", "Icon only", WidgetWidth.Compact) },
            Factory = () => new ControlCenterWidget(),
        },
        new()
        {
            Id = "screenshot", Name = "Screenshot", Category = WidgetCategories.Productivity,
            Description = "One click opens the Windows snipping overlay; the other button saves every screen to Pictures\\Screenshots and copies it.",
            IconPath = ScreenshotWidget.Icon, AccentKey = "AccentPinkBrush",
            Variants = new[] { new WidgetVariant("icon", "Icon only", WidgetWidth.Compact), new WidgetVariant("buttons", "Buttons", WidgetWidth.Compact) },
            Factory = () => new ScreenshotWidget(), SettingsType = typeof(ScreenshotSettings),
        },

        // ------------------------------------------------ AI
        new()
        {
            Id = "ai-usage", Name = "AI usage", Category = WidgetCategories.AI,
            Description = "Limits of your AI coding assistant: Claude Code (5-hour and weekly), OpenAI Codex (5-hour and weekly) or Gemini CLI (requests today). Read on this PC, no account needed.",
            IconPath = "M12,3 L14.2,9.2 L20.8,9.2 L15.5,13.1 L17.5,19.3 L12,15.6 L6.5,19.3 L8.5,13.1 L3.2,9.2 L9.8,9.2 Z", AccentKey = "AccentOrangeBrush",
            Variants = new[] { new WidgetVariant("numbers", "Numbers", WidgetWidth.Standard), new WidgetVariant("rings", "Rings", WidgetWidth.Standard), new WidgetVariant("bars", "Bars", WidgetWidth.Wide) },
            Factory = () => new AIUsageWidget(), SettingsType = typeof(AIUsageSettings),
        },

        new()
        {
            Id = "assistant", Name = "Assistant", Category = WidgetCategories.AI,
            Description = "Ask DockHub in your own words: move the dock, pin apps, set reminders, start focus, summarize the clipboard. Uses your own AI key or a model on this PC; changes are asked first and can be undone.",
            IconPath = AssistantWidget.Icon, AccentKey = "AccentPurpleBrush",
            Variants = new[] { new WidgetVariant("status", "Status", WidgetWidth.Standard), new WidgetVariant("icon", "Icon only", WidgetWidth.Compact) },
            Since = "1.6.0", Factory = () => new AssistantWidget(),
        },

        // ------------------------------------------------ Audio and Hardware
        new()
        {
            Id = "audio", Name = "Audio device", Category = WidgetCategories.Media,
            Description = "Quick switch between headphones and speakers, volume adjustment with mouse wheel, and mute.",
            IconPath = "M12,3 A9,9 0 0 0 3,12 V18 A3,3 0 0 0 6,21 H7 A2,2 0 0 0 9,19 V15 A2,2 0 0 0 7,13 H5 V12 A7,7 0 0 1 19,12 V13 H17 A2,2 0 0 0 15,15 V19 A2,2 0 0 0 17,21 H18 A3,3 0 0 0 21,18 V12 A9,9 0 0 0 12,3 Z", AccentKey = "AccentCyanBrush",
            Variants = new[] { new WidgetVariant("compact", "Compact", WidgetWidth.Standard), new WidgetVariant("slider", "Slider", WidgetWidth.Wide) },
            Factory = () => new AudioWidget(),
        },
        new()
        {
            Id = "gpu", Name = "GPU", Category = WidgetCategories.System,
            Description = "Graphics card load and video memory, from the same counters Task Manager uses.",
            IconPath = "M4,7 H20 V17 H4 Z M8,17 V20 M16,17 V20 M8,10 H10 V14 H8 Z M13,10 H16 V14 H13 Z M2,10 H4 M2,14 H4", AccentKey = "AccentGreenBrush",
            Variants = new[] { new WidgetVariant("numbers", "Numbers", WidgetWidth.Standard), new WidgetVariant("rings", "Rings", WidgetWidth.Standard), new WidgetVariant("bars", "Bars", WidgetWidth.Wide) },
            Factory = () => new GpuWidget(), SettingsType = typeof(GpuSettings),
        },
        new()
        {
            Id = "display", Name = "Brightness", Category = WidgetCategories.System,
            Description = "Screen brightness with the mouse wheel or a slider (laptop screens and DDC/CI monitors), and whether night light is on.",
            IconPath = DisplayWidget.Icon, AccentKey = "AccentYellowBrush",
            Variants = new[] { new WidgetVariant("slider", "Slider", WidgetWidth.Wide), new WidgetVariant("icon", "Icon only", WidgetWidth.Compact) },
            Factory = () => new DisplayWidget(),
        },
        new()
        {
            Id = "radios", Name = "Wi-Fi and Bluetooth", Category = WidgetCategories.System,
            Description = "Turn Wi-Fi and Bluetooth on or off in one click, like Quick Settings.",
            IconPath = RadiosWidget.Icon, AccentKey = "AccentBlueBrush",
            Variants = new[] { new WidgetVariant("buttons", "Buttons", WidgetWidth.Compact), new WidgetVariant("icons", "Icon only", WidgetWidth.Compact) },
            Factory = () => new RadiosWidget(),
        },
        new()
        {
            Id = "ping", Name = "Ping", Category = WidgetCategories.System,
            Description = "How long a reply from a server takes (1.1.1.1 or one you choose), every five seconds, with packet loss and a trend line.",
            IconPath = PingWidget.Icon, AccentKey = "AccentGreenBrush",
            Variants = new[] { new WidgetVariant("number", "Number", WidgetWidth.Compact), new WidgetVariant("chart", "Chart", WidgetWidth.Standard) },
            Factory = () => new PingWidget(), SettingsType = typeof(PingSettings),
        },
        new()
        {
            Id = "power-mode", Name = "Power mode", Category = WidgetCategories.System,
            Description = "Switch between best power efficiency, balanced and best performance in one click, and see when battery saver is on.",
            IconPath = PowerModeWidget.Icon, AccentKey = "AccentOrangeBrush",
            Variants = new[] { new WidgetVariant("icon", "Icon only", WidgetWidth.Compact), new WidgetVariant("buttons", "Buttons", WidgetWidth.Wide) },
            Factory = () => new PowerModeWidget(),
        },
        new()
        {
            Id = "recycle-bin", Name = "Recycle bin", Category = WidgetCategories.System,
            Description = "macOS-style recycle bin. Drag and drop files to delete, click to open, or right-click to empty.",
            IconPath = "M8,5 H16 M3,6 H21 M5,6 V19 A2,2 0 0 0 7,21 H17 A2,2 0 0 0 19,19 V6 M10,10 V17 M14,10 V17", AccentKey = "AccentBlueBrush",
            Variants = new[] { new WidgetVariant("icon", "Icon only", WidgetWidth.Compact), new WidgetVariant("details", "Detailed", WidgetWidth.Standard) },
            Factory = () => new RecycleBinWidget(),
        },
        new()
        {
            Id = "battery-devices", Name = "Device batteries", Category = WidgetCategories.System,
            Description = "Battery levels of Bluetooth headphones, mice and keyboards, Xbox and PlayStation controllers, and Logitech, Razer, HyperX, SteelSeries and LAMZU receivers. Click to see and reorder all devices.",
            IconPath = "M4,7 H18 A2,2 0 0 1 20,9 V15 A2,2 0 0 1 18,17 H4 A2,2 0 0 1 2,15 V9 A2,2 0 0 1 4,7 Z M20,11 H22 V13 H20 Z", AccentKey = "AccentGreenBrush",
            Variants = new[] { new WidgetVariant("single", "Single device", WidgetWidth.Standard), new WidgetVariant("multi", "Multiple devices", WidgetWidth.Standard) },
            Factory = () => new BatteryDevicesWidget(), SettingsType = typeof(BatteryDevicesSettings),
        },
        new()
        {
            Id = "disk", Name = "Disk space", Category = WidgetCategories.System,
            Description = "How full your drives are. The ring turns orange at 75% and red at 90%; the panel lists every drive with Disk Cleanup and Storage settings.",
            IconPath = DiskWidget.Icon, AccentKey = "AccentGreenBrush",
            Variants = new[] { new WidgetVariant("ring", "Ring", WidgetWidth.Compact), new WidgetVariant("bar", "Bar", WidgetWidth.Standard), new WidgetVariant("all", "All drives", WidgetWidth.Wide) },
            Since = "1.4.2", Factory = () => new DiskWidget(), SettingsType = typeof(DiskSettings),
        },
        new()
        {
            Id = "temperatures", Name = "Temperatures", Category = WidgetCategories.System,
            Description = "CPU (thermal zones) and NVIDIA GPU temperatures with fan speed and a ten-minute chart. No administrator rights needed.",
            IconPath = TemperatureWidget.Icon, AccentKey = "AccentOrangeBrush",
            Variants = new[] { new WidgetVariant("number", "Number", WidgetWidth.Compact), new WidgetVariant("chart", "Chart", WidgetWidth.Standard) },
            Since = "1.4.2", Factory = () => new TemperatureWidget(), SettingsType = typeof(TemperatureSettings),
        },
        new()
        {
            Id = "uptime", Name = "Uptime", Category = WidgetCategories.System,
            Description = "How long the PC has been on and since you signed in, whether a restart is waiting, and pending Windows updates.",
            IconPath = UptimeWidget.Icon, AccentKey = "AccentBlueBrush",
            Variants = new[] { new WidgetVariant("text", "Text", WidgetWidth.Compact), new WidgetVariant("details", "Detailed", WidgetWidth.Standard) },
            Since = "1.4.2", Factory = () => new UptimeWidget(),
        },
        new()
        {
            Id = "health", Name = "System health", Category = WidgetCategories.System,
            Description = "The processor, memory, the system drive, the battery's wear and the time since a restart in one ring, with what's worth a look in the panel. Measured on this PC.",
            IconPath = HealthWidget.Icon, AccentKey = "AccentGreenBrush",
            Variants = new[] { new WidgetVariant("ring", "Ring", WidgetWidth.Standard), new WidgetVariant("icon", "Icon only", WidgetWidth.Compact) },
            Since = "1.6.0", Factory = () => new HealthWidget(),
        },
        new()
        {
            Id = "network-info", Name = "Wi-Fi and IP", Category = WidgetCategories.System,
            Description = "The network you're on, Wi-Fi signal, local address, gateway, DNS and VPN. Your public address is looked up only when you open the panel.",
            IconPath = NetworkInfoWidget.Icon, AccentKey = "AccentCyanBrush",
            Variants = new[] { new WidgetVariant("signal", "Signal", WidgetWidth.Standard), new WidgetVariant("details", "Detailed", WidgetWidth.Standard) },
            Since = "1.4.2", Factory = () => new NetworkInfoWidget(),
        },
        new()
        {
            Id = "speed-test", Name = "Internet speed", Category = WidgetCategories.System,
            Description = "Test download, upload, ping and jitter with speed.cloudflare.com, and keep your last results.",
            IconPath = SpeedTestWidget.Icon, AccentKey = "AccentGreenBrush",
            Variants = new[] { new WidgetVariant("number", "Number", WidgetWidth.Compact), new WidgetVariant("details", "Detailed", WidgetWidth.Standard) },
            Since = "1.4.2", Factory = () => new SpeedTestWidget(),
        },
        // ------------------------------------------------ Info
        new()
        {
            Id = "news", Name = "News", Category = WidgetCategories.Info,
            Description = "Headlines from the news sites and blogs you choose (RSS and Atom, or just the site's address), taking turns on the dock; the last 20 in the panel.",
            IconPath = NewsWidget.Icon, AccentKey = "AccentOrangeBrush",
            Variants = new[] { new WidgetVariant("ticker", "Headlines", WidgetWidth.Wide), new WidgetVariant("icon", "Icon only", WidgetWidth.Compact) },
            Since = "1.4.3", Factory = () => new NewsWidget(), SettingsType = typeof(NewsSettings),
            SettingsViewFactory = s => NewsWidget.SettingsView((NewsSettings)s),
        },
        new()
        {
            Id = "air-quality", Name = "Air quality", Category = WidgetCategories.Info,
            Description = "The air quality index, PM2.5, ozone and pollen where you are, with the next day's trend (Open-Meteo, no key).",
            IconPath = AirQualityWidget.Icon, AccentKey = "AccentGreenBrush",
            Variants = new[] { new WidgetVariant("ring", "Ring", WidgetWidth.Compact), new WidgetVariant("details", "Detailed", WidgetWidth.Standard) },
            Since = "1.4.3", Factory = () => new AirQualityWidget(), SettingsType = typeof(AirQualitySettings),
            SettingsViewFactory = s => AirQualityWidget.SettingsView((AirQualitySettings)s),
        },
        new()
        {
            Id = "sky", Name = "Moon and sun", Category = WidgetCategories.Info,
            Description = "The moon's phase and the next full moon, sunrise, sunset and the golden hour, the length of the day, the planets up tonight, meteor showers and eclipses. Worked out on this PC.",
            IconPath = SkyWidget.Icon, AccentKey = "AccentYellowBrush",
            Variants = new[] { new WidgetVariant("moon", "Moon", WidgetWidth.Compact), new WidgetVariant("sun", "Sun", WidgetWidth.Standard), new WidgetVariant("both", "Moon and sun", WidgetWidth.Standard) },
            Since = "1.4.3", Factory = () => new SkyWidget(), SettingsType = typeof(SkySettings),
            SettingsViewFactory = s => SkyWidget.SettingsView((SkySettings)s),
        },
        new()
        {
            Id = "crypto", Name = "Crypto", Category = WidgetCategories.Info,
            Description = "Bitcoin, Ethereum and more in dollars, euros or lira with the 24-hour change and a seven-day line (CoinGecko), and price alarms that ring in the notch.",
            IconPath = CryptoWidget.Icon, AccentKey = "AccentOrangeBrush",
            Variants = new[] { new WidgetVariant("single", "Single coin", WidgetWidth.Standard), new WidgetVariant("list", "Several coins", WidgetWidth.Wide) },
            Since = "1.4.3", Factory = () => new CryptoWidget(), SettingsType = typeof(CryptoSettings),
        },
        new()
        {
            Id = "holidays", Name = "Holidays", Category = WidgetCategories.Info,
            Description = "A countdown to the next public holiday in your country (Nager.Date) and to your own special days, like birthdays and anniversaries, with confetti in the notch on the day.",
            IconPath = HolidaysWidget.Icon, AccentKey = "AccentPinkBrush",
            Variants = new[] { new WidgetVariant("next", "Next day", WidgetWidth.Standard), new WidgetVariant("compact", "Days only", WidgetWidth.Compact) },
            Since = "1.4.3", Factory = () => new HolidaysWidget(), SettingsType = typeof(HolidaySettings),
        },
        new()
        {
            Id = "prayer", Name = "Prayer times", Category = WidgetCategories.Info,
            Description = "The day's prayer times where you are and a countdown to the next, worked out on this PC with your country's method (Diyanet in Turkey), and a short alert in the notch when a time comes.",
            IconPath = PrayerWidget.Icon, AccentKey = "AccentGreenBrush",
            Variants = new[] { new WidgetVariant("next", "Next time", WidgetWidth.Standard), new WidgetVariant("countdown", "Countdown", WidgetWidth.Compact) },
            Since = "1.6.0", Factory = () => new PrayerWidget(), SettingsType = typeof(PrayerSettings),
            SettingsViewFactory = s => PrayerWidget.SettingsView((PrayerSettings)s),
        },
        // ------------------------------------------------ Fun
        new()
        {
            Id = "event-countdown", Name = "Event countdown", Category = WidgetCategories.Fun,
            Description = "Days left to the things you look forward to (a trip, a concert, an exam) with a progress ring, and a celebration in the notch on the day.",
            IconPath = EventCountdownWidget.Icon, AccentKey = "AccentMagentaBrush",
            Variants = new[] { new WidgetVariant("next", "Next event", WidgetWidth.Standard), new WidgetVariant("ring", "Ring", WidgetWidth.Compact) },
            Since = "1.4.3", Factory = () => new EventCountdownWidget(),
        },
        new()
        {
            Id = "pet", Name = "Pet", Category = WidgetCategories.Fun,
            Description = "A little pixel cat or dog that lives on your dock: pick its color and name, pet it for a heart, and now and then it takes a walk along the dock.",
            IconPath = PetWidget.Icon, AccentKey = "AccentOrangeBrush",
            Variants = new[] { new WidgetVariant("pet", "Pet", WidgetWidth.Compact), new WidgetVariant("named", "With its name", WidgetWidth.Compact) },
            Since = "1.4.3", Factory = () => new PetWidget(), SettingsType = typeof(PetSettings),
            SettingsViewFactory = s => PetWidget.SettingsView((PetSettings)s),
        },
        new()
        {
            Id = "chance", Name = "Dice and wheel", Category = WidgetCategories.Fun,
            Description = "Roll dice, flip a coin or spin a wheel of your own options when you can't decide.",
            IconPath = ChanceWidget.Icon, AccentKey = "AccentRedBrush",
            Variants = new[] { new WidgetVariant("dice", "Dice", WidgetWidth.Compact), new WidgetVariant("text", "Last result", WidgetWidth.Standard) },
            Since = "1.4.3", Factory = () => new ChanceWidget(), SettingsType = typeof(ChanceSettings),
        },
        new()
        {
            Id = "sports", Name = "Scores", Category = WidgetCategories.Fun,
            Description = "Live scores and the next match of the teams you follow (football and the NBA, from ESPN's public scoreboards) or the next Formula 1 race, with a notch alert for goals.",
            IconPath = SportsWidget.Icon, AccentKey = "AccentGreenBrush",
            Variants = new[] { new WidgetVariant("score", "Score", WidgetWidth.Standard), new WidgetVariant("compact", "Compact", WidgetWidth.Compact) },
            Since = "1.4.3", Factory = () => new SportsWidget(), SettingsType = typeof(SportsSettings),
            SettingsViewFactory = s => SportsWidget.SettingsView((SportsSettings)s),
        },
        new()
        {
            Id = "drawing", Name = "Drawing board", Category = WidgetCategories.Fun,
            Description = "A small board to sketch on with colors, a highlighter, an eraser and undo; copy or save it as a PNG, or draw over the whole screen (Esc to finish).",
            IconPath = DrawingWidget.Icon, AccentKey = "AccentPurpleBrush",
            Variants = new[] { new WidgetVariant("thumb", "Drawing", WidgetWidth.Compact) },
            Since = "1.4.3", Factory = () => new DrawingWidget(),
        },
    };

    /// <summary>Adds (or replaces) a widget type at runtime, e.g. an installed web widget.</summary>
    public static void Register(WidgetDescriptor descriptor)
    {
        var list = (List<WidgetDescriptor>)All;
        list.RemoveAll(d => string.Equals(d.Id, descriptor.Id, StringComparison.OrdinalIgnoreCase));
        list.Add(descriptor);
    }

    /// <summary>Takes a widget type away again (an uninstalled web widget).</summary>
    public static void Unregister(string id)
        => ((List<WidgetDescriptor>)All).RemoveAll(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));

    public static WidgetDescriptor? Find(string? id)
        => All.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
}
