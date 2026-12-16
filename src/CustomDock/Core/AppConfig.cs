using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace CustomDock.Core;

public enum DockEdge { Bottom, Top, Left, Right }

public enum TaskbarMode
{
    /// <summary>DockHub replaces the Windows taskbar completely (taskbar is hidden).</summary>
    Replace,
    /// <summary>Windows taskbar also remains visible.</summary>
    ShowBoth,
}

/// <summary>Auto: dark from sunset to sunrise where the weather widget is, or between set times.</summary>
public enum ThemePreference { Dark, Light, System, Auto }

public enum BackdropKind
{
    /// <summary>Blurred glass (runs on inactive windows too, fluid).</summary>
    Blur,
    /// <summary>Windows Acrylic texture (grain + tint).</summary>
    Acrylic,
    /// <summary>No blur, solid color.</summary>
    Solid,
    /// <summary>No blur: the tint over the plain desktop. Works everywhere, unlike DWM blur, which some graphics drivers draw black.</summary>
    Transparent,
}

public enum DockSize { Small, Medium, Large }

public enum MotionPreference { System, Full, Reduced, Off }

public enum RunningIndicatorStyle { Line, Dots, Off }

/// <summary>Widgets on the dock: each on its own card, or straight on the dock with a thin line between them.</summary>
public enum WidgetStyle { Cards, Seamless }

/// <summary>How desktop widget cards look: see-through like the dock (default), solid, or no card at all.</summary>
public enum DesktopWidgetLook { Glass, Solid, Clear }

/// <summary>Size of the media notch. Medium is first so that the default is not written to the settings file.</summary>
public enum NotchSize { Medium, Small, Large }

/// <summary>Colors of the media notch: tinted from the album cover (default), always black, or the dock's theme.</summary>
public enum NotchStyle { CoverColor, Black, Theme }

/// <summary>An app's windows on one button (Always), or each window on a button of its own with its title (Never).</summary>
public enum CombineButtons { Always, Never }

public enum DockLayout
{
    /// <summary>Floating bar with margins and rounded corners.</summary>
    Floating,
    /// <summary>Classic taskbar attached to screen edge.</summary>
    Attached,
}

public enum DockWidthMode
{
    /// <summary>Spans full screen width.</summary>
    Full,
    /// <summary>Fits content width, centered.</summary>
    Fit,
}

public enum DockAlignment { Start, Center }

public enum DockItemKind { App, Widget, Separator, Group }

public enum MicrophoneIconMode
{
    /// <summary>Only while an app is using the microphone, like Windows.</summary>
    WhenInUse,
    Always,
    Off,
}

public enum SearchButtonAction
{
    /// <summary>Opens Windows Search (Win+S).</summary>
    WindowsSearch,
    /// <summary>Opens DockHub's quick launcher.</summary>
    Launcher,
}

/// <summary>%AppData%\DockHub\config.json content.</summary>
public sealed class AppConfig : ObservableObject
{
    public const int CurrentVersion = 2;

    private TaskbarMode _taskbarMode = TaskbarMode.Replace;
    private DockEdge _edge = DockEdge.Bottom;
    private string? _monitorDevice;
    private bool _showOnAllDisplays;
    private bool _runningAppsOnOwnDisplay = true;
    private bool _autoHide;
    private bool _hideOnFullscreen = true;
    private bool _startWithWindows = true;
    private ThemePreference _theme = ThemePreference.Dark;
    private BackdropKind _backdrop = BackdropKind.Blur;
    private double _tintOpacity = 0.55;
    private DockSize _size = DockSize.Small;
    private DockLayout _layout = DockLayout.Floating;
    private DockWidthMode _widthMode = DockWidthMode.Full;
    private DockAlignment _alignment = DockAlignment.Center;
    private double _edgeMargin = 6;
    private bool _hoverEffect = true;
    private bool _showStartButton = true;
    private bool _showSearchButton = true;
    private bool _showTaskViewButton;
    private bool _showRunningApps = true;
    private bool _showTray = true;
    private bool _showClock = true;
    private bool _clockShowDate = true;
    private bool _clockShowSeconds;
    private bool _showDesktopButton = true;

    public int Version { get; set; } = CurrentVersion;

    // ---------------- General / Taskbar

    public TaskbarMode TaskbarMode { get => _taskbarMode; set => Set(ref _taskbarMode, value); }

    public bool HideOnFullscreen { get => _hideOnFullscreen; set => Set(ref _hideOnFullscreen, value); }

    public bool StartWithWindows { get => _startWithWindows; set => Set(ref _startWithWindows, value); }

    private bool _explorerPinMenu = true;

    /// <summary>Adds "Pin to DockHub" to Explorer .exe/.lnk right-click context menu.</summary>
    public bool ExplorerPinMenu { get => _explorerPinMenu; set => Set(ref _explorerPinMenu, value); }

    public bool ShowStartButton { get => _showStartButton; set => Set(ref _showStartButton, value); }

    public bool ShowSearchButton { get => _showSearchButton; set => Set(ref _showSearchButton, value); }

    public bool ShowTaskViewButton { get => _showTaskViewButton; set => Set(ref _showTaskViewButton, value); }

    /// <summary>Shows unpinned running apps at the end of the dock.</summary>
    public bool ShowRunningApps { get => _showRunningApps; set => Set(ref _showRunningApps, value); }

    private CombineButtons _combineButtons = CombineButtons.Always;

    /// <summary>Like Windows' "Combine taskbar buttons": Always (one button per app, as before) or Never (one per window).</summary>
    public CombineButtons CombineButtons { get => _combineButtons; set => Set(ref _combineButtons, value); }

    public bool ShowTray { get => _showTray; set => Set(ref _showTray, value); }

    public bool ShowClock { get => _showClock; set => Set(ref _showClock, value); }

    public bool ClockShowDate { get => _clockShowDate; set => Set(ref _clockShowDate, value); }

    public bool ClockShowSeconds { get => _clockShowSeconds; set => Set(ref _clockShowSeconds, value); }

    public bool ShowDesktopButton { get => _showDesktopButton; set => Set(ref _showDesktopButton, value); }

    private bool _showNetworkIcon = true;
    private bool _showVolumeIcon = true;
    private bool _showBatteryIcon = true;

    /// <summary>DockHub's own network / volume / battery icons next to the tray (Windows 11 keeps its own inside Explorer).</summary>
    public bool ShowNetworkIcon { get => _showNetworkIcon; set => Set(ref _showNetworkIcon, value); }

    public bool ShowVolumeIcon { get => _showVolumeIcon; set => Set(ref _showVolumeIcon, value); }

    /// <summary>Only shown on devices with a battery.</summary>
    public bool ShowBatteryIcon { get => _showBatteryIcon; set => Set(ref _showBatteryIcon, value); }

    private bool _showKeyboardLayout = true;
    private MicrophoneIconMode _microphoneIcon = MicrophoneIconMode.WhenInUse;
    private bool _showNotificationIndicator = true;
    private bool _showDesktopIndicator = true;
    private bool _runningAppsAllDesktops;
    private bool _previewPeek = true;
    private SearchButtonAction _searchButtonAction = SearchButtonAction.WindowsSearch;

    /// <summary>Input language indicator next to the tray (only while more than one keyboard layout is installed).</summary>
    public bool ShowKeyboardLayout { get => _showKeyboardLayout; set => Set(ref _showKeyboardLayout, value); }

    /// <summary>Microphone icon next to the tray: click to mute or unmute.</summary>
    public MicrophoneIconMode MicrophoneIcon { get => _microphoneIcon; set => Set(ref _microphoneIcon, value); }

    /// <summary>Notification count and Do Not Disturb state next to the clock.</summary>
    public bool ShowNotificationIndicator { get => _showNotificationIndicator; set => Set(ref _showNotificationIndicator, value); }

    /// <summary>Virtual desktop number next to Task view (only while more than one desktop exists).</summary>
    public bool ShowDesktopIndicator { get => _showDesktopIndicator; set => Set(ref _showDesktopIndicator, value); }

    /// <summary>Running apps from every virtual desktop, not just the current one.</summary>
    public bool RunningAppsAllDesktops { get => _runningAppsAllDesktops; set => Set(ref _runningAppsAllDesktops, value); }

    /// <summary>Hovering a window preview shows that window and fades the others (Aero Peek).</summary>
    public bool PreviewPeek { get => _previewPeek; set => Set(ref _previewPeek, value); }

    public SearchButtonAction SearchButtonAction { get => _searchButtonAction; set => Set(ref _searchButtonAction, value); }

    private bool _launcherFileSearch = true;

    /// <summary>The quick launcher also finds files and folders in the user's folder (Windows Search index).</summary>
    public bool LauncherFileSearch { get => _launcherFileSearch; set => Set(ref _launcherFileSearch, value); }

    /// <summary>IDs of tray icons that are always shown in the dock (null = import from Windows settings).</summary>
    public List<string>? PinnedTrayIcons { get; set; }

    /// <summary>Previously seen tray icons (new ones are pinned once based on Windows settings).</summary>
    public List<string> KnownTrayIcons { get; set; } = new();

    // ---------------- Appearance / Layout

    public DockEdge Edge { get => _edge; set => Set(ref _edge, value); }

    /// <summary>Monitor device name (e.g. \\.\DISPLAY2). null = primary monitor.</summary>
    public string? MonitorDevice { get => _monitorDevice; set => Set(ref _monitorDevice, value); }

    /// <summary>Shows a dock on every connected display. The main display (<see cref="MonitorDevice"/>) keeps widgets and tray icons.</summary>
    public bool ShowOnAllDisplays { get => _showOnAllDisplays; set => Set(ref _showOnAllDisplays, value); }

    /// <summary>With docks on all displays: unpinned running apps appear only on the dock of the display their window is on.</summary>
    public bool RunningAppsOnOwnDisplay { get => _runningAppsOnOwnDisplay; set => Set(ref _runningAppsOnOwnDisplay, value); }

    public bool AutoHide { get => _autoHide; set => Set(ref _autoHide, value); }

    public ThemePreference Theme { get => _theme; set => Set(ref _theme, value); }

    private bool _liquidGlass;
    private bool _liquidRefraction;

    /// <summary>Liquid Glass material: a bright lit rim, sheen and shade, a glass droplet under the pointer.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool LiquidGlass { get => _liquidGlass; set => Set(ref _liquidGlass, value); }

    /// <summary>Liquid Glass bends what is behind the dock at its edges (captures the screen under it).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool LiquidRefraction { get => _liquidRefraction; set => Set(ref _liquidRefraction, value); }

    private bool _autoThemeByHours;
    private int? _autoThemeLightAt;
    private int? _autoThemeDarkAt;

    /// <summary>The automatic theme switches at set times even when the weather widget knows sunrise and sunset.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AutoThemeByHours { get => _autoThemeByHours; set => Set(ref _autoThemeByHours, value); }

    /// <summary>Minutes after midnight the automatic theme turns light (set times); null for 7:00.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AutoThemeLightAt { get => _autoThemeLightAt; set => Set(ref _autoThemeLightAt, value); }

    /// <summary>Minutes after midnight the automatic theme turns dark (set times); null for 19:00.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AutoThemeDarkAt { get => _autoThemeDarkAt; set => Set(ref _autoThemeDarkAt, value); }

    public BackdropKind Backdrop { get => _backdrop; set => Set(ref _backdrop, value); }

    public double TintOpacity { get => _tintOpacity; set => Set(ref _tintOpacity, Math.Clamp(value, 0, 1)); }

    /// <summary>Size of the main dock (and of other displays without their own size).</summary>
    public DockSize Size { get => _size; set => Set(ref _size, value); }

    /// <summary>Per-display size overrides for docks on other displays, keyed by device name (e.g. \.\DISPLAY1).</summary>
    public Dictionary<string, DockSize> DisplaySizes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Own size of a display's dock, or null when it follows <see cref="Size"/>.</summary>
    public DockSize? DisplaySizeOf(string device)
    {
        foreach (var (key, size) in DisplaySizes)
            if (string.Equals(key, device, StringComparison.OrdinalIgnoreCase)) return size;
        return null;
    }

    /// <summary>Sets (or with null, clears) a display's own dock size.</summary>
    public void SetDisplaySize(string device, DockSize? size)
    {
        if (DisplaySizeOf(device) == size) return;
        foreach (var key in DisplaySizes.Keys.Where(k => string.Equals(k, device, StringComparison.OrdinalIgnoreCase)).ToList())
            DisplaySizes.Remove(key);
        if (size is { } value) DisplaySizes[device] = value;
        OnPropertyChanged(nameof(DisplaySizes));
    }

    /// <summary>
    /// Per-display layout of docks on other displays (edge, auto-hide, shape), keyed by device name. A setting left out
    /// follows the main dock. null when no display has one.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, DisplayDockSettings>? DisplayDocks { get; set; }

    /// <summary>A display's own layout, or null when it follows the main dock in everything.</summary>
    public DisplayDockSettings? DisplayDockOf(string device)
    {
        if (DisplayDocks is null) return null;
        foreach (var (key, value) in DisplayDocks)
            if (string.Equals(key, device, StringComparison.OrdinalIgnoreCase)) return value;
        return null;
    }

    /// <summary>Changes a display's own layout; a display left with no setting of its own is removed.</summary>
    public void SetDisplayDock(string device, Func<DisplayDockSettings, DisplayDockSettings> change)
    {
        var before = DisplayDockOf(device) ?? new DisplayDockSettings();
        var after = change(before);
        if (after == before) return;
        var docks = new Dictionary<string, DisplayDockSettings>(StringComparer.OrdinalIgnoreCase);
        if (DisplayDocks is not null)
            foreach (var (key, value) in DisplayDocks)
                if (!string.Equals(key, device, StringComparison.OrdinalIgnoreCase)) docks[key] = value;
        if (!after.IsEmpty) docks[device] = after;
        DisplayDocks = docks.Count == 0 ? null : docks;
        OnPropertyChanged(nameof(DisplayDocks));
    }

    public DockLayout Layout { get => _layout; set => Set(ref _layout, value); }

    public DockWidthMode WidthMode { get => _widthMode; set => Set(ref _widthMode, value); }

    public DockAlignment Alignment { get => _alignment; set => Set(ref _alignment, value); }

    public double EdgeMargin { get => _edgeMargin; set => Set(ref _edgeMargin, Math.Clamp(value, 0, 32)); }

    public bool HoverEffect { get => _hoverEffect; set => Set(ref _hoverEffect, value); }

    private RunningIndicatorStyle _runningIndicator = RunningIndicatorStyle.Line;

    /// <summary>How open apps are marked: a line that widens with more windows, one dot per window, or nothing.</summary>
    public RunningIndicatorStyle RunningIndicator { get => _runningIndicator; set => Set(ref _runningIndicator, value); }

    private bool _alignWidgetWidths = true;

    /// <summary>Widget cards snap their width to a grid of half the dock height, so the dock keeps an even rhythm.</summary>
    public bool AlignWidgetWidths { get => _alignWidgetWidths; set => Set(ref _alignWidgetWidths, value); }

    private WidgetStyle _widgetStyle = WidgetStyle.Cards;

    /// <summary>Cards (each widget on its own card, as before) or Seamless (no card; a thin line between widgets).</summary>
    public WidgetStyle WidgetStyle { get => _widgetStyle; set => Set(ref _widgetStyle, value); }

    private DesktopWidgetLook _desktopWidgetLook = DesktopWidgetLook.Glass;
    private double _desktopWidgetCorner = 18;

    /// <summary>Desktop widgets: glass cards (like the dock), solid cards, or none (text straight on the wallpaper).</summary>
    public DesktopWidgetLook DesktopWidgetLook { get => _desktopWidgetLook; set => Set(ref _desktopWidgetLook, value); }

    /// <summary>Desktop widgets: how round the cards' corners are (DIP, 0-32).</summary>
    public double DesktopWidgetCorner { get => _desktopWidgetCorner; set => Set(ref _desktopWidgetCorner, Math.Clamp(value, 0, 32)); }

    private TopBarSettings _topBar = new();

    /// <summary>The top bar (off by default; settings from before it existed load as off).</summary>
    public TopBarSettings TopBar { get => _topBar; set => Set(ref _topBar, value ?? new TopBarSettings()); }

    private bool _mediaNotch;

    /// <summary>
    /// The media notch at the top center of the main display (off by default). Not written while off, so settings files
    /// stay the same for DockHub for Mac, which has no notch yet.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MediaNotch { get => _mediaNotch; set => Set(ref _mediaNotch, value); }

    // The notch's own settings are not written while at their defaults either (see MediaNotch).
    private NotchSize _mediaNotchSize;
    private NotchStyle _mediaNotchStyle;
    private bool _mediaNotchSimpleBars;
    private bool _mediaNotchDesktopOnly;
    private bool _mediaNotchNoActivities;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public NotchSize MediaNotchSize { get => _mediaNotchSize; set => Set(ref _mediaNotchSize, value); }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public NotchStyle MediaNotchStyle { get => _mediaNotchStyle; set => Set(ref _mediaNotchStyle, value); }

    /// <summary>The level bars only show that something plays instead of following the real audio level.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MediaNotchSimpleBars { get => _mediaNotchSimpleBars; set => Set(ref _mediaNotchSimpleBars, value); }

    /// <summary>The media notch shows only while the desktop is in front (no app window active).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MediaNotchDesktopOnly { get => _mediaNotchDesktopOnly; set => Set(ref _mediaNotchDesktopOnly, value); }

    private string? _mediaNotchDisplay;

    /// <summary>Display the media notch is on (device name); null for the main dock's display.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MediaNotchDisplay { get => _mediaNotchDisplay; set => Set(ref _mediaNotchDisplay, value); }

    /// <summary>No device, audio output and charging notices in the notch.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MediaNotchNoActivities { get => _mediaNotchNoActivities; set => Set(ref _mediaNotchNoActivities, value); }

    private bool _mediaNotchNoLive;

    /// <summary>No running timers, alarms and reminders in the notch.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MediaNotchNoLive { get => _mediaNotchNoLive; set => Set(ref _mediaNotchNoLive, value); }

    private bool _mediaNotchNoRain;

    /// <summary>No heads-up in the notch when rain is about to start.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MediaNotchNoRain { get => _mediaNotchNoRain; set => Set(ref _mediaNotchNoRain, value); }

    private bool _stageManager;

    /// <summary>Stage manager: the app in front stays, the others wait in a strip on the left edge.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool StageManager { get => _stageManager; set => Set(ref _stageManager, value); }

    private bool _controlCenterPinned;
    private bool _controlCenterShown;
    private double? _controlCenterLeft;
    private double? _controlCenterTop;

    /// <summary>The control center stays on the desktop where it was put (and comes back after a restart).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ControlCenterPinned { get => _controlCenterPinned; set => Set(ref _controlCenterPinned, value); }

    /// <summary>The pinned control center was on the desktop when DockHub last quit: it comes back at start.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ControlCenterShown { get => _controlCenterShown; set => Set(ref _controlCenterShown, value); }

    /// <summary>Where the pinned control center is, in DIPs; null until it was moved.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? ControlCenterLeft { get => _controlCenterLeft; set => Set(ref _controlCenterLeft, value); }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? ControlCenterTop { get => _controlCenterTop; set => Set(ref _controlCenterTop, value); }

    private bool _notchNoAppActivities;
    private bool _notchApi;
    private int? _notchApiPort;

    /// <summary>Other apps, scripts and web widgets may not show activities in the notch.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NotchNoAppActivities { get => _notchNoAppActivities; set => Set(ref _notchNoAppActivities, value); }

    /// <summary>The local notch API (127.0.0.1 only, with a token) is on.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NotchApi { get => _notchApi; set => Set(ref _notchApi, value); }

    /// <summary>The local notch API's port; null for the default (47821).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? NotchApiPort { get => _notchApiPort; set => Set(ref _notchApiPort, value); }

    private List<string>? _controlCenterTiles;

    /// <summary>The control center's tiles in order, hidden ones with "!" in front; null for the default (see ControlCenterLayout).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? ControlCenterTiles { get => _controlCenterTiles; set => Set(ref _controlCenterTiles, value); }

    private bool _focusModeWithTimer, _focusKeepNotifications, _focusHideDock, _screenTime;
    private List<string>? _focusBlockedApps, _focusBlockedSites;

    /// <summary>Every focus timer session turns focus mode on.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FocusModeWithTimer { get => _focusModeWithTimer; set => Set(ref _focusModeWithTimer, value); }

    /// <summary>Executable names focus mode pauses (minimizes).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? FocusBlockedApps { get => _focusBlockedApps; set => Set(ref _focusBlockedApps, value is { Count: > 0 } ? value : null); }

    /// <summary>Sites (words of a browser tab's title) focus mode pauses.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? FocusBlockedSites { get => _focusBlockedSites; set => Set(ref _focusBlockedSites, value is { Count: > 0 } ? value : null); }

    /// <summary>DockHub's notifications show during focus too (by default they wait).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FocusKeepNotifications { get => _focusKeepNotifications; set => Set(ref _focusKeepNotifications, value); }

    /// <summary>The docks hide at their edge while focusing.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FocusHideDock { get => _focusHideDock; set => Set(ref _focusHideDock, value); }

    private FocusSound _focusSound;
    private int _focusSoundVolume, _focusWeeklyGoal;
    private bool _focusSoundManual;

    /// <summary>The background sound of focus (None: no sound).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public FocusSound FocusSound { get => _focusSound; set => Set(ref _focusSound, value); }

    /// <summary>Volume of the focus sound, 5 to 100; 0 is the default (40).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int FocusSoundVolume { get => _focusSoundVolume; set => Set(ref _focusSoundVolume, value is 0 or DefaultFocusSoundVolume ? 0 : Math.Clamp(value, 5, 100)); }

    public const int DefaultFocusSoundVolume = 40;

    /// <summary>The focus sound's volume with the default filled in.</summary>
    [JsonIgnore]
    public int FocusSoundLevel => _focusSoundVolume == 0 ? DefaultFocusSoundVolume : _focusSoundVolume;

    /// <summary>The focus sound only plays when started by hand, not with every focus.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FocusSoundManual { get => _focusSoundManual; set => Set(ref _focusSoundManual, value); }

    /// <summary>Minutes of focus a week to aim for; 0 is the default (300).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int FocusWeeklyGoal { get => _focusWeeklyGoal; set => Set(ref _focusWeeklyGoal, value is 0 or DefaultFocusWeeklyGoal ? 0 : Math.Clamp(value, 30, 6000)); }

    public const int DefaultFocusWeeklyGoal = 300;

    /// <summary>The weekly focus goal in minutes with the default filled in.</summary>
    [JsonIgnore]
    public int FocusGoalMinutes => _focusWeeklyGoal == 0 ? DefaultFocusWeeklyGoal : _focusWeeklyGoal;

    private bool _dragZonesOff;

    /// <summary>Holding Shift while dragging a window shows no zones.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DragZonesOff { get => _dragZonesOff; set => Set(ref _dragZonesOff, value); }

    /// <summary>The drag zone layout of each display by device name (local only); a missing display uses its default.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, ZoneLayout>? ZoneLayouts { get; set; }

    public ZoneLayout GetZoneLayout(string device, Box screen) =>
        ZoneLayouts is { } layouts && layouts.TryGetValue(device, out var layout) ? layout : WindowLayout.DefaultLayout(screen);

    public void SetZoneLayout(string device, ZoneLayout layout)
    {
        ZoneLayouts ??= new Dictionary<string, ZoneLayout>(StringComparer.OrdinalIgnoreCase);
        ZoneLayouts[device] = layout;
        OnPropertyChanged(nameof(ZoneLayouts));
    }

    private List<Scene>? _scenes;

    /// <summary>Desktop scenes (Settings › Windows and scenes); null for none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<Scene>? Scenes { get => _scenes; set => Set(ref _scenes, value is { Count: > 0 } ? value : null); }

    private bool _notchLyricsOff;

    /// <summary>The expanded notch shows no lyrics (and asks LRCLIB for none).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NotchLyricsOff { get => _notchLyricsOff; set => Set(ref _notchLyricsOff, value); }

    private string? _themeTint;

    /// <summary>The dock's glass color from a store theme (#RRGGBB); null keeps the theme's own.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ThemeTint { get => _themeTint; set => Set(ref _themeTint, value); }

    private string? _themeAccent;

    /// <summary>The accent color from a store theme (#RRGGBB); null follows the Windows accent color.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ThemeAccent { get => _themeAccent; set => Set(ref _themeAccent, value); }

    private string? _themeName;

    /// <summary>The name of the store theme in use, shown in Settings; cleared when its colors are reset.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ThemeName { get => _themeName; set => Set(ref _themeName, value); }

    /// <summary>Count screen time on this PC (local only).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ScreenTime { get => _screenTime; set => Set(ref _screenTime, value); }

    private List<AutomationRule>? _automations;

    /// <summary>"When this happens, do that" rules (Settings › Automations); null when there are none. Synced; the 1.2 profile rules move here.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AutomationRule>? Automations { get => _automations; set => Set(ref _automations, value is { Count: > 0 } ? value : null); }

    private bool _hideControlCenterButton;

    /// <summary>No control center button on the top bar (or on the dock's tray when there is no top bar).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HideControlCenterButton { get => _hideControlCenterButton; set => Set(ref _hideControlCenterButton, value); }

    private bool _volumeIndicator;

    /// <summary>A pill at the right edge of the main display shows volume and brightness changes.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool VolumeIndicator { get => _volumeIndicator; set => Set(ref _volumeIndicator, value); }

    private bool _hideWindowsVolumeOsd;

    /// <summary>Windows' own volume indicator is hidden while DockHub's stands in for it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HideWindowsVolumeOsd { get => _hideWindowsVolumeOsd; set => Set(ref _hideWindowsVolumeOsd, value); }

    private double _textScale;

    /// <summary>Text size of settings, panels and menus. 0 follows Windows' "Text size" setting.</summary>
    public double TextScale { get => _textScale; set => Set(ref _textScale, value <= 0 ? 0 : Math.Clamp(value, 1, 2)); }

    /// <summary>Layouts the user saved from their own setup (Settings › Appearance › Layout presets).</summary>
    public List<CustomLayoutPreset> CustomPresets { get; set; } = new();

    /// <summary>
    /// Settings of widgets a layout preset took off the dock, by widget type (weather city, units...). A later preset
    /// that brings the type back starts from them instead of the defaults.
    /// </summary>
    public Dictionary<string, JsonObject> RemovedWidgetSettings { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    private bool _smartAutoHide;

    /// <summary>With auto-hide: the dock only hides while the active window overlaps it.</summary>
    public bool SmartAutoHide { get => _smartAutoHide; set => Set(ref _smartAutoHide, value); }

    // ---------------- Accessibility

    private MotionPreference _motion = MotionPreference.System;

    /// <summary>Animation level; System follows Windows' "Animation effects" setting.</summary>
    public MotionPreference Motion { get => _motion; set => Set(ref _motion, value); }

    // ---------------- Language

    private UiLanguage _language = UiLanguage.System;

    /// <summary>Interface language; System follows the Windows display language. Applies after a restart.</summary>
    public UiLanguage Language { get => _language; set => Set(ref _language, value); }

    private TimeFormat _timeFormat = TimeFormat.System;

    /// <summary>How times are written everywhere (the dock's clock, widgets): as Windows does, or 24 / 12 hour.</summary>
    public TimeFormat TimeFormat { get => _timeFormat; set => Set(ref _timeFormat, value); }

    // ---------------- Assistant (1.6)

    private bool _assistantEnabled;
    private AssistantProvider _assistantProvider = AssistantProvider.Anthropic;
    private string _assistantModel = "";
    private string _assistantAddress = "";
    private bool _assistantDailySummary;
    private string _assistantSummaryTime = "08:00";
    private bool _assistantSummaryNews;

    /// <summary>The assistant is on. Off by default: nothing goes to any AI service until the user turns it on.</summary>
    public bool AssistantEnabled { get => _assistantEnabled; set => Set(ref _assistantEnabled, value); }

    /// <summary>Where answers come from. The key itself is in Credential Manager, never in this file.</summary>
    public AssistantProvider AssistantProvider { get => _assistantProvider; set => Set(ref _assistantProvider, value); }

    /// <summary>The model; empty uses the provider's small default.</summary>
    public string AssistantModel { get => _assistantModel; set => Set(ref _assistantModel, value?.Trim() ?? ""); }

    /// <summary>
    /// The server's address (Ollama, LM Studio); empty uses the provider's default. For a command line (Claude Code,
    /// Codex...) the program's file; empty finds it on PATH.
    /// </summary>
    public string AssistantAddress { get => _assistantAddress; set => Set(ref _assistantAddress, value?.Trim() ?? ""); }

    /// <summary>A short summary of the day every morning, in the notch and as a notification.</summary>
    public bool AssistantDailySummary { get => _assistantDailySummary; set => Set(ref _assistantDailySummary, value); }

    /// <summary>When the daily summary comes ("HH:mm").</summary>
    public string AssistantSummaryTime { get => _assistantSummaryTime; set => Set(ref _assistantSummaryTime, AssistantLogic.NormalizeTime(value)); }

    /// <summary>The daily summary also lists a few news headlines.</summary>
    public bool AssistantSummaryNews { get => _assistantSummaryNews; set => Set(ref _assistantSummaryNews, value); }

    // ---------------- Dock effects (1.6)

    private double _magnification = DockMagnification.DefaultPercent;
    private bool _dockSounds;
    private string _iconPack = "";

    /// <summary>How much the icon under the pointer grows, in percent (0 = off). Off with reduced motion.</summary>
    public double Magnification { get => _magnification; set => Set(ref _magnification, DockMagnification.Clamp(value)); }

    /// <summary>Short sounds made in code when an app opens and items are added or removed. Off by default.</summary>
    public bool DockSounds { get => _dockSounds; set => Set(ref _dockSounds, value); }

    /// <summary>The icon pack's folder (a folder of the user's or an imported .dockicons file); empty for the apps' own icons.</summary>
    public string IconPack { get => _iconPack; set => Set(ref _iconPack, value?.Trim() ?? ""); }

    // ---------------- Updates

    private bool _checkForUpdates = true;
    private bool _includePrereleases;

    /// <summary>Checks GitHub Releases every hour (and after the PC wakes) for a newer DockHub.</summary>
    public bool CheckForUpdates { get => _checkForUpdates; set => Set(ref _checkForUpdates, value); }

    public bool IncludePrereleases { get => _includePrereleases; set => Set(ref _includePrereleases, value); }

    // ---------------- Keyboard

    private bool _winNumberHotkeys = true;

    /// <summary>Win+1..9 / Win+0 open and switch dock apps (replace mode only).</summary>
    public bool WinNumberHotkeys { get => _winNumberHotkeys; set => Set(ref _winNumberHotkeys, value); }

    /// <summary>Global shortcuts by action id (<see cref="HotkeyActions"/>). Missing = default, empty string = off.</summary>
    public Dictionary<string, string> Hotkeys { get; set; } = new();

    public HotkeyGesture? GetHotkey(string actionId)
    {
        string? text = Hotkeys.TryGetValue(actionId, out var custom) ? custom : HotkeyActions.Find(actionId)?.DefaultGesture;
        return HotkeyGesture.Parse(text);
    }

    public void SetHotkey(string actionId, HotkeyGesture? gesture)
    {
        Hotkeys[actionId] = gesture?.ToString() ?? "";
        OnPropertyChanged(nameof(Hotkeys));
    }

    /// <summary>All shortcuts at once (settings from another PC).</summary>
    public void ReplaceHotkeys(Dictionary<string, string> hotkeys)
    {
        Hotkeys = new Dictionary<string, string>(hotkeys);
        OnPropertyChanged(nameof(Hotkeys));
    }

    private string? _syncFolder;

    /// <summary>Folder the settings are shared through with other PCs (OneDrive...); null: settings sync is off.</summary>
    public string? SyncFolder { get => _syncFolder; set => Set(ref _syncFolder, string.IsNullOrWhiteSpace(value) ? null : value); }

    /// <summary>This PC in the sync folder (so it never takes back what it wrote itself).</summary>
    public string? SyncDeviceId { get; set; }

    /// <summary>When the settings this PC last wrote to, or took from, the sync folder were written (UTC).</summary>
    public DateTime? SyncAppliedAt { get; set; }

    /// <summary>The first-run welcome screen was completed or closed.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool WelcomeShown { get; set; }

    // ---------------- Diagnostics

    /// <summary>Writes verbose icon/window diagnostics to log.txt. Only editable in config.json.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DebugLogging { get; set; }

    // ---------------- Profiles

    /// <summary>Saved dock setups (empty until the user creates one).</summary>
    public List<DockProfile> Profiles { get; set; } = new();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ActiveProfileId { get; set; }

    // ---------------- Items

    /// <summary>Dock items (app, widget, separator), from left to right.</summary>
    public List<DockItem> Items { get; set; } = new();

    // ---------------- v1 compatibility (read-only, not written back after migration)

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<LegacyWidgetEntry>? Widgets { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, JsonObject>? WidgetSettings { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ReserveSpace { get; set; }

    [JsonIgnore]
    public bool IsFirstRun { get; set; }

    /// <summary>Fired when the items list changes (add, remove, reorder).</summary>
    public event EventHandler? ItemsChanged;

    public void NotifyItemsChanged() => ItemsChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>Represents a single dock item.</summary>
public sealed class DockItem : ObservableObject
{
    private string? _variant;
    private string? _name;
    private bool _pinnedEnd;

    public string Id { get; set; } = NewId();

    public DockItemKind Kind { get; set; }

    // ---- App

    /// <summary>.exe, .lnk, folder, URI, or shell:AppsFolder\AUMID.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Path { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Arguments { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get => _name; set => Set(ref _name, value); }

    // ---- Widget

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Widget { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Variant { get => _variant; set => Set(ref _variant, value); }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonObject? Settings { get; set; }

    /// <summary>Widgets only: pinned to the fixed right edge of the dock (after the tray/clock) instead of scrolling with the other items.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PinnedEnd { get => _pinnedEnd; set => Set(ref _pinnedEnd, value); }

    private string? _display;

    /// <summary>
    /// Widgets only: the display (device name, "\\.\DISPLAY2") whose dock shows the widget when "Show on all displays"
    /// is on. Null, or a display without a dock, means the main dock.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Display { get => _display; set => Set(ref _display, value); }

    /// <summary>The <see cref="Surface"/> of a widget on the top bar.</summary>
    public const string BarSurface = "bar";

    /// <summary>The <see cref="Surface"/> of a widget on the desktop (under the windows; <see cref="Display"/> is its display).</summary>
    public const string DesktopSurface = "desktop";

    private double? _desktopX;
    private double? _desktopY;

    /// <summary>Desktop widgets: left edge, DIP from the left of the display's work area. Null: not placed yet.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? DesktopX { get => _desktopX; set => Set(ref _desktopX, value); }

    /// <summary>Desktop widgets: top edge, DIP from the top of the display's work area. Null: not placed yet.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? DesktopY { get => _desktopY; set => Set(ref _desktopY, value); }

    private string? _desktopSize;

    /// <summary>Desktop widgets: "small", "medium" or "large" (see <see cref="DesktopCells"/>). Null: as on the dock.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DesktopSize { get => _desktopSize; set => Set(ref _desktopSize, value); }

    private string? _stackId;
    private bool _stackFront;
    private bool _stackSmart;

    /// <summary>Desktop widgets: the stack the widget is in (widgets dropped on the same card). Null: on its own.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StackId { get => _stackId; set => Set(ref _stackId, value); }

    /// <summary>Desktop widgets in a stack: the one in front.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool StackFront { get => _stackFront; set => Set(ref _stackFront, value); }

    /// <summary>Desktop widgets in a stack: the stack turns by itself to what matters now (see StackRules).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool StackSmart { get => _stackSmart; set => Set(ref _stackSmart, value); }

    private string? _surface;

    /// <summary>
    /// Widgets only: <see cref="BarSurface"/> when the widget lives on the top bar. While the bar is off it shows on the
    /// dock. Null: the dock.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Surface { get => _surface; set => Set(ref _surface, value); }

    private bool _collapseWhenIdle;

    /// <summary>Widgets only: show the small tile while the widget has nothing to show (see WidgetBase.IsIdle).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CollapseWhenIdle { get => _collapseWhenIdle; set => Set(ref _collapseWhenIdle, value); }

    /// <summary>Widgets that start collapsed while idle when newly added.</summary>
    private static readonly HashSet<string> CollapseByDefault = new() { "media", "notes", "reminders" };

    // ---- Group

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GroupName { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GroupAccent { get; set; }

    /// <summary>Child items inside a group folder.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<DockItem>? Children { get; set; }

    public static string NewId() => Guid.NewGuid().ToString("N")[..10];

    public static DockItem App(string path, string? name = null) => new() { Kind = DockItemKind.App, Path = path, Name = name };

    public static DockItem ForWidget(string widget, string? variant = null)
        => new() { Kind = DockItemKind.Widget, Widget = widget, Variant = variant, CollapseWhenIdle = CollapseByDefault.Contains(widget) };

    public static DockItem Separator() => new() { Kind = DockItemKind.Separator };

    public static DockItem Group(string name, List<DockItem>? children = null)
        => new() { Kind = DockItemKind.Group, GroupName = name, GroupAccent = "AccentBlueBrush", Children = children ?? new() };
}

/// <summary>A layout the user saved: the look plus the widgets (type and layout) of the setup at that time.</summary>
public sealed class CustomLayoutPreset
{
    public string Id { get; set; } = DockItem.NewId();

    public string Name { get; set; } = "";

    public JsonObject? Appearance { get; set; }

    public List<CustomPresetWidget> Widgets { get; set; } = new();
}

public sealed class CustomPresetWidget
{
    public string Widget { get; set; } = "";

    public string? Variant { get; set; }
}

public sealed class LegacyWidgetEntry
{
    public string Id { get; set; } = "";
    public bool Enabled { get; set; }
}

/// <summary>What a dock on another display sets for itself; null follows the main dock.</summary>
public sealed record DisplayDockSettings
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DockEdge? Edge { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AutoHide { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DockLayout? Layout { get; init; }

    [JsonIgnore]
    public bool IsEmpty => Edge is null && AutoHide is null && Layout is null;
}
