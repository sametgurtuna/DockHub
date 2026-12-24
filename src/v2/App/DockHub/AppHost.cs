using System.Diagnostics;
using System.Text.Json.Nodes;
using DockHub.Core.Diagnostics;
using DockHub.Core.Hosting;
using DockHub.Core.Motion;
using DockHub.Core.Power;
using DockHub.Core.Settings;
using DockHub.Dock;
using DockHub.Notch;
using DockHub.Platform;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace DockHub;

/// <summary>
/// DockHub while it runs: the settings, the widget process, the taskbar, power, and the dock window, and the one way
/// out (<see cref="Exit"/>) that saves, stops the widgets and gives the taskbar and the screen edge back.
/// </summary>
internal sealed class AppHost
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(700);

    private readonly DispatcherQueue _ui;
    private readonly DispatcherQueueTimer _saveTimer;
    private readonly Lock _emergencyGate = new();
    private bool _exiting;
    private bool _emergencyDone;

    private AppHost()
    {
        _ui = DispatcherQueue.GetForCurrentThread();
        _saveTimer = _ui.CreateTimer();
        _saveTimer.Interval = SaveDelay;
        _saveTimer.IsRepeating = false;
        _saveTimer.Tick += (_, _) => SaveNow();
        Store = new SettingsStore(Program.Paths);
        Widgets = new WidgetHostClient(WidgetHostStart);
        DockWidgets = new DockHub.Widgets.DockWidgets(this, e => OnWidgetEvent(e));
        Taskbar = new Taskbar(Program.Session);
    }

    public static AppHost? Current { get; private set; }

    public DispatcherQueue Ui => _ui;
    public SettingsStore Store { get; }
    public LoadReport Load { get; private set; } = new();
    public WidgetHostClient Widgets { get; }

    /// <summary>The widgets that run in the dock itself (player, volume, screen, radios, power mode).</summary>
    internal DockHub.Widgets.DockWidgets DockWidgets { get; }

    /// <summary>Every widget type there is: the widget process's and the dock's own.</summary>
    public IReadOnlyCollection<string> WidgetTypes => Widgets.Types.Concat(DockWidgets.Types).Concat(WebWidgets.Catalog.Installed.Select(m => m.WidgetId)).Distinct().ToArray();

    public IReadOnlyList<string> WidgetVariantsOf(string type) => WebWidgets.Catalog.ForWidgetId(type) is { } web ? web.Variants.Select(v => v.Id).ToArray() : DockWidgets.VariantsOf(type) ?? Widgets.VariantsOf(type);

    /// <summary>A widget's look by name; an HTML widget names its own.</summary>
    public string WidgetVariantName(string type, string variant) =>
        WebWidgets.Catalog.ForWidgetId(type)?.Variants.FirstOrDefault(v => v.Id == variant)?.Name ?? Strings.WidgetVariant(variant);

    /// <summary>A widget's name; an HTML widget brings its own.</summary>
    public string WidgetName(string type) => WebWidgets.Catalog.ForWidgetId(type)?.Name ?? Strings.Widget(type);

    /// <summary>1.x's HTML widgets; no web view runs unless one is on the dock, the bar or the desktop.</summary>
    public DockHub.Web.WebWidgetService WebWidgets => _webWidgets ??= new DockHub.Web.WebWidgetService(this);

    private DockHub.Web.WebWidgetService? _webWidgets;

    /// <summary>A widget's button: the dock's own widgets take it here, the rest go to the widget process.</summary>
    public void PressWidget(string id, string action, string? text = null)
    {
        if (!DockWidgets.Press(id, action, text)) Widgets.Press(id, action, text);
    }

    /// <summary>A dock widget's settings, into its item in config.json.</summary>
    internal void SaveWidgetSettings(string id, JsonObject settings)
    {
        var item = Shared.Items.FirstOrDefault(i => i.Id == id);
        if (item is null)
        {
            SaveStartWidgetSettings(id, settings);
            return;
        }
        item.Node["settings"] = settings.DeepClone();
        Shared.NotifyItemsChanged();
    }

    /// <summary>A Start menu widget's settings go to config.v2.json, beside the widget.</summary>
    private void SaveStartWidgetSettings(string id, JsonObject settings)
    {
        if (V2.StartWidgets.All(w => w.Id != id)) return;
        ChangeV2(v =>
        {
            if (v.StartWidgets.FirstOrDefault(w => w.Id == id) is { } widget) widget.Settings = (JsonObject)settings.DeepClone();
        });
    }

    /// <summary>Adds a widget to the Start menu's widget area, or takes one away.</summary>
    public void AddStartWidget(string type, JsonObject? settings = null)
    {
        var variants = WidgetVariantsOf(type);
        var widget = StartWidget.New(type, variants.Count > 0 ? variants[0] : null);
        widget.Settings = settings;
        ChangeV2(v => v.StartWidgets.Add(widget));
        RunWidgets();
    }

    public void RemoveStartWidget(string id)
    {
        ChangeV2(v => v.StartWidgets.RemoveAll(w => w.Id == id));
        _widgetViews.Remove(id);
        _widgetPanels.Remove(id);
        RunWidgets();
    }
    public Taskbar Taskbar { get; }
    public Power Power { get; } = new();
    public IdleMemory? IdleMemory { get; private set; }
    public PowerState PowerState { get; private set; } = PowerState.PluggedIn;
    public PowerProfile PowerProfile { get; private set; }
    public DockWindow Dock { get; private set; } = null!;
    public Zones.DragZones DragZones { get; private set; } = null!;

    /// <summary>What plays, from Windows' media controls (made when the notch is first turned on).</summary>
    public MediaSessions? Media { get; private set; }

    /// <summary>1.x's top bar, while it is on: a second dock window with the widgets placed on it and a clock.</summary>
    public DockWindow? Bar { get; private set; }

    /// <summary>1.x's "Show on all displays": a dock on each display but the main dock's, by device name.</summary>
    public IReadOnlyCollection<DockWindow> SecondaryDocks => _secondaryDocks.Values;

    /// <summary>The displays that have (or are getting) a dock of their own; widgets placed there leave the main dock.</summary>
    public IReadOnlyCollection<string> SecondaryDisplays => _secondaryDisplays;

    private readonly Dictionary<string, DockWindow> _secondaryDocks = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _secondaryDisplays = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _failedDisplays = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (double Width, JsonObject Root)> _widgetViews = [];

    /// <summary>Every dock but the bar: the main one, then the other displays'.</summary>
    public IEnumerable<DockWindow> Docks => _secondaryDocks.Count == 0 ? new[] { Dock } : _secondaryDocks.Values.Prepend(Dock);

    /// <summary>What a widget last drew (a dock that gets the widget later shows it at once).</summary>
    public (double Width, JsonObject Root)? LastWidgetView(string id) => _widgetViews.TryGetValue(id, out var v) ? v : null;

    private readonly Dictionary<string, JsonObject> _widgetPanels = [];

    /// <summary>The panel a widget sent with its last view, if it has one.</summary>
    public JsonObject? LastWidgetPanel(string id) => _widgetPanels.GetValueOrDefault(id);

    /// <summary>1.x's media notch, while it is on.</summary>
    public NotchWindow? Notch { get; private set; }

    private Notifications.NotificationCenter? _notifications;

    /// <summary>The notification center's list; started the first time something asks for it.</summary>
    public Notifications.NotificationCenter Notifications
    {
        get
        {
            if (_notifications is null)
            {
                _notifications = new Notifications.NotificationCenter(this);
                _notifications.EnsureStarted();
            }
            return _notifications;
        }
    }

    public Dictionary<string, string> AppNames() => DockHub.Start.StartMenuWindow.AppNamesById();

    /// <summary>1.x's volume and brightness indicator at the right edge, while its setting is on.</summary>
    public SideIndicatorWindow? SideIndicator { get; private set; }

    /// <summary>Wi-Fi and Bluetooth, made when the control center first opens.</summary>
    public Radios Radios => _radios ??= new Radios(action => _ui.TryEnqueue(() => action()));

    /// <summary>1.x's assistant (off until turned on in the settings); made the first time something asks for it.</summary>
    public DockHub.Assistant.AssistantService Assistant => _assistant ??= new DockHub.Assistant.AssistantService(this);

    private DockHub.Assistant.AssistantService? _assistant;

    /// <summary>1.x's daily summary; made only once it is turned on.</summary>
    public DockHub.Assistant.AssistantSummary Summary => _summary ??= new DockHub.Assistant.AssistantSummary(this);

    private DockHub.Assistant.AssistantSummary? _summary;

    /// <summary>1.x's launcher plugins, in the Start menu's search; none runs before it is used.</summary>
    public DockHub.Plugins.PluginService Plugins => _plugins ??= new DockHub.Plugins.PluginService(this);

    private DockHub.Plugins.PluginService? _plugins;

    private Radios? _radios;

    /// <summary>What plays: one reader for the notch and the control center, made when one of them first needs it.</summary>
    public MediaSessions EnsureMedia() => Media ??= new MediaSessions(action => _ui.TryEnqueue(() => action()));
    public SharedConfig Shared => Store.Shared;
    public V2Settings V2 => Store.V2;

    /// <summary>Glass for this run only (--glass), else the setting.</summary>
    public GlassKind Glass => _glassOverride ?? V2.Glass;

    private GlassKind? _glassOverride;

    /// <summary>The glass was asked for on the command line: the top bar uses it too.</summary>
    public bool GlassForced => _glassOverride is not null;

    public static void Start()
    {
        Current = new AppHost();
        Current.Run();
    }

    private void Run()
    {
        var clock = Stopwatch.StartNew();
        Load = Store.Load(DefaultItems.Create);
        Log.Info($"settings loaded in {clock.ElapsedMilliseconds} ms: first run {Load.FirstRun}, migrated {Load.Migrated}"
            + (Load.Backup is { } b ? $", backup {Path.GetFileName(b)}" : "")
            + (Load.RecoveredFrom is { } r ? $", recovered from {Path.GetFileName(r)}" : "")
            + (Load.Notes.Count > 0 ? ": " + string.Join("; ", Load.Notes) : ""));
        _glassOverride = Program.Options.Glass;
        Program.Session.Started(DateTimeOffset.Now);

        Appearance.IconPacks.Use(Shared.IconPack);
        _itemIds = Shared.Items.Select(i => i.Id).ToHashSet();
        Store.Changed += () => { _saveTimer.Stop(); _saveTimer.Start(); };
        Shared.Changed += OnSettingChanged;
        Widgets.Event += e => _ui.TryEnqueue(() => OnWidgetEvent(e));

        PowerState = Platform.Power.Read();
        PowerProfile = PowerPolicy.Decide(V2.BatterySaving, PowerState);

        Dock = new DockWindow(this);
        // Known before the dock shows, so it never draws, even briefly, a widget placed on another display's dock.
        _secondaryDisplays = WantedSecondaryDisplays();
        // Made before the dock shows, so the dock leaves the bar's widgets to it from the first frame.
        if (Shared.TopBar.Enabled) Bar = new DockWindow(this, Core.Settings.DockRole.Bar);
        Dock.Show();
        ShowBar();
        // A dock on a side starts below the bar, which holds its strip only now.
        if (Bar is { Reserving: true }) Dock.Relayout(snap: true);
        ApplyTaskbar();
        // After the first frame: apps answer the call for their icons one by one.
        _ui.TryEnqueue(DispatcherQueuePriority.Low, () => Tray.Sync());
        Power.Register(Dock.Hwnd);

        DragZones = new Zones.DragZones(this);
        DragZones.Sync();
        SyncNotch();
        // An earlier run that hid Windows' volume indicator and could not bring it back (a crash): back now.
        if (!Shared.VolumeIndicator || !Shared.HideWindowsVolumeOsd) VolumeOsd.Restore(evenIfNotHiddenHere: true);
        SyncSideIndicator();

        RunWidgets();
        _ui.TryEnqueue(DispatcherQueuePriority.Low, Widgets.Start);
        // Workspaces that follow a virtual desktop: watched from the start.
        if (V2.Workspaces.Any(w => w.DesktopId is not null)) _ui.TryEnqueue(DispatcherQueuePriority.Low, () => Workspaces.Sync());
        // The phone link: only when the user turned it on.
        if (V2.PhoneEnabled) _ui.TryEnqueue(DispatcherQueuePriority.Low, () => Phone.Apply());
        // Stage manager, automations and screen time, where they are used: once the open windows are known.
        _ui.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (Shared.MoveProfileRules()) Log.Info("1.x's profile rules are automations now");
            SyncRoutines();
        });
        if (Shared.SyncFolder is not null) _ui.TryEnqueue(DispatcherQueuePriority.Low, () => Sync.Sync());
        // The other displays' docks come after the first frame; they follow the displays from then on.
        _ui.TryEnqueue(DispatcherQueuePriority.Low, SyncSecondaryDocks);
        Dock.DisplaysChanged += SyncSecondaryDocks;

        Program.Instance.Listen(
            onActivate: () => _ui.TryEnqueue(() =>
            {
                if (!WebWidgets.TakeHandedPackage()) Dock.Greet();
            }),
            onExit: () => _ui.TryEnqueue(() => Exit("asked by another start")));

        // The daily copy of the settings, once things have settled.
        var backup = _ui.CreateTimer();
        backup.Interval = TimeSpan.FromSeconds(3);
        backup.IsRepeating = false;
        backup.Tick += (_, _) => DailyBackup();
        backup.Start();

        IdleMemory = new IdleMemory(_ui);
        IdleMemory.Start();

        if (Program.Options.InstallWidget is not null) _ui.TryEnqueue(DispatcherQueuePriority.Low, () => WebWidgets.TakeHandedPackage());
        if (Program.Options.MeasurePath is null)
        {
            Updates.Start();
            if (!V2.TourDone) _ui.TryEnqueue(DispatcherQueuePriority.Low, () => Tour.TourWindow.Open(this));
        }

        if (Program.Options.MeasurePath is { } path)
            _ = new Diagnostics.Measurement(this, path, Program.Options.ScreenshotDir, Program.Options.Quick, Program.Options.Part).RunAsync();
    }

    // ---------------------------------------------------------------- Settings

    private HashSet<string> _itemIds = [];
    private SettingsSync? _sync;

    /// <summary>Settings sync through a folder (runs only while one is chosen).</summary>
    public SettingsSync Sync => _sync ??= new SettingsSync(this);

    /// <summary>A sound for something added or removed; none when the items changed wholesale (a workspace).</summary>
    private void SoundItems()
    {
        var now = Shared.Items.Select(i => i.Id).ToHashSet();
        bool added = now.Except(_itemIds).Any(), removed = _itemIds.Except(now).Any();
        _itemIds = now;
        if (added != removed) Appearance.DockSounds.Play(this, added ? Core.Appearance.DockSound.Add : Core.Appearance.DockSound.Remove);
    }

    private void OnSettingChanged(string name)
    {
        if (name.StartsWith("topBar.", StringComparison.Ordinal))
        {
            // 1.x's top bar: turned on or off here; its edge, size and the rest are the bar's own.
            if (name == "topBar.enabled") SyncBar();
            else Bar?.OnSettingChanged(name);
            // The bar's strip grew, shrank or went: a dock on a side follows it.
            if (name is "topBar.size" or "topBar.layout" or "topBar.autoHide" or "topBar.edge") Dock.Relayout(snap: true);
            // A bar on a side edge (written by hand) draws its widgets small; nothing restarts if nothing changed.
            if (name == "topBar.edge") RunWidgets();
            return;
        }
        switch (name)
        {
            case "items":
                SoundItems();
                foreach (var dock in Docks) dock.SyncItems();
                Bar?.OnSettingChanged(name);
                RunWidgets();
                SyncDesktop();
                break;
            case "iconPack":
                Appearance.IconPacks.Use(Shared.IconPack);
                foreach (var dock in Docks) dock.OnSettingChanged(name);
                break;
            case "syncFolder":
                Sync.Sync();
                break;
            case "desktopPlaces":
                break;
            case "desktopWidgetLook" or "desktopWidgetCorner":
                _desktop?.Restyle();
                break;
            case "showTray":
                Tray.Sync();
                break;
            case "trayIcons":
                break;
            case "taskbarMode":
                // The tray first when the taskbar comes back, after when it goes: apps always find one.
                if (!ReplacesTaskbar) Tray.Sync();
                ApplyTaskbar();
                Tray.Sync();
                foreach (var dock in Docks)
                {
                    dock.Relayout(snap: true);
                    dock.OnSettingChanged(name);
                }
                Bar?.OnSettingChanged(name);
                break;
            case "autoHide":
                // The dock gives its edge back (or takes it again) and hides or shows itself.
                foreach (var dock in Docks) dock.OnSettingChanged(name);
                Bar?.OnSettingChanged(name);
                break;
            case "timeFormat":
                RunWidgets();
                Bar?.OnSettingChanged(name);
                break;
            case "language":
                // The dock's words, then the widgets'.
                foreach (var dock in Docks) dock.OnSettingChanged(name);
                Bar?.OnSettingChanged(name);
                RunWidgets();
                break;
            case "edge":
                foreach (var dock in Docks) dock.OnSettingChanged(name);
                Bar?.OnSettingChanged(name);
                // The bar may have moved after the dock placed itself beside it.
                if (Bar is not null) Dock.Relayout(snap: true);
                RunWidgets();
                break;
            case "showOnAllDisplays":
                SyncSecondaryDocks();
                break;
            case "runningAppsOnOwnDisplay":
                foreach (var dock in Docks) dock.SyncItems();
                break;
            case "mediaNotch":
                SyncNotch();
                break;
            case "mediaNotchSize" or "mediaNotchDisplay":
                Notch?.Place();
                break;
            case "mediaNotchStyle":
                Notch?.Recolor();
                SideIndicator?.Recolor();
                break;
            case "volumeIndicator":
                SyncSideIndicator();
                break;
            case "hideWindowsVolumeOsd":
                if (!Shared.HideWindowsVolumeOsd) VolumeOsd.Restore();
                break;
            case "scenes":
                Dock.OnSettingChanged("hotkeys");
                break;
            case "automations":
                SyncRoutines();
                Dock.OnSettingChanged("hotkeys");
                break;
            case "stageManager" or "screenTime":
                SyncRoutines();
                break;
            case "focusModeWithTimer" or "focusBlockedApps" or "focusBlockedSites" or "focusKeepNotifications" or "focusHideDock"
                or "focusSound" or "focusSoundVolume" or "focusSoundManual" or "focusWeeklyGoal":
                _focus?.OnSettingChanged(name);
                break;
            case "assistantEnabled" or "assistantDailySummary":
                SyncRoutines();
                break;
            case "notchLyricsOff":
                Notch?.OnLyricsSettingChanged();
                break;
            case "mediaNotchNoActivities" or "mediaNotchDesktopOnly":
                Notch?.OnNoticeSettingsChanged();
                break;
            case "dragZonesOff":
                DragZones.Sync();
                break;
            case "zoneLayouts":
                // Read at every drag.
                break;
            case "startWithWindows":
                // Written when the setting changes, not at every start: a 2.0 build being tried doesn't take
                // 1.x's place at sign-in until the user asks (the installer sets it from Faz 9 on).
                Startup.Set(Shared.StartWithWindows);
                break;
            default:
                foreach (var dock in Docks) dock.OnSettingChanged(name);
                Bar?.OnSettingChanged(name);
                if (name == "monitorDevice")
                {
                    Notch?.Place();
                    // The main dock moved: the display it left may get a dock of its own, the one it took loses its.
                    SyncSecondaryDocks();
                }
                break;
        }
    }

    // ---------------------------------------------------------------- Docks on every display

    /// <summary>Every connected display but the main dock's, while 1.x's "Show on all displays" is on, minus failed ones.</summary>
    private HashSet<string> WantedSecondaryDisplays()
    {
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Shared.ShowOnAllDisplays) return wanted;
        nint main = Dock.Monitor;
        foreach (var display in Displays.All())
            if (display.Monitor != main && !_failedDisplays.Contains(display.Device)) wanted.Add(display.Device);
        return wanted;
    }

    /// <summary>
    /// Measurement: the CI machine has one display, so a dock "for another display" is opened on it (it stands above
    /// the main dock), to see widgets and running apps split between docks. Null closes it.
    /// </summary>
    public DockWindow? TestDisplayDock(string? device)
    {
        foreach (var gone in _secondaryDocks.Keys.ToList())
        {
            _secondaryDocks[gone].Close();
            _secondaryDocks.Remove(gone);
        }
        _secondaryDisplays = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        DockWindow? dock = null;
        if (device is not null)
        {
            _secondaryDisplays.Add(device);
            dock = new DockWindow(this, Core.Settings.DockRole.Main, device);
            _secondaryDocks[device] = dock;
            dock.Show();
        }
        foreach (var d in Docks) d.SyncItems();
        return dock;
    }

    /// <summary>Opens a dock on every display other than the main one, or closes them, as 1.x does.</summary>
    private void SyncSecondaryDocks()
    {
        if (_exiting) return;
        // A display that comes back is tried again.
        _failedDisplays.RemoveWhere(d => Displays.All().All(x => !string.Equals(x.Device, d, StringComparison.OrdinalIgnoreCase)));
        _secondaryDisplays = WantedSecondaryDisplays();
        bool changed = false;
        foreach (var device in _secondaryDocks.Keys.Where(d => !_secondaryDisplays.Contains(d)).ToList())
        {
            try { _secondaryDocks[device].Close(); } catch (Exception e) { Log.Error($"dock on {device}: close", e); }
            _secondaryDocks.Remove(device);
            changed = true;
        }
        foreach (var device in _secondaryDisplays.Where(d => !_secondaryDocks.ContainsKey(d)).ToList())
        {
            DockWindow? dock = null;
            try
            {
                dock = new DockWindow(this, Core.Settings.DockRole.Main, device);
                _secondaryDocks[device] = dock;
                dock.Show();
                Log.Info($"dock on {device}");
            }
            catch (Exception e)
            {
                // Its widgets go back to the main dock; the display is tried again when it is plugged in again.
                Log.Error($"dock on {device}", e);
                _secondaryDocks.Remove(device);
                _failedDisplays.Add(device);
                _secondaryDisplays.Remove(device);
                try { dock?.Close(); } catch (Exception) { }
            }
            changed = true;
        }
        // Widgets move between docks, and running apps are split by display only while several docks exist.
        if (changed)
        {
            foreach (var dock in Docks) dock.SyncItems();
            _focus?.HideDocks();
        }
    }

    /// <summary>Opens the top bar, or closes it, as 1.x's setting says; the dock takes back or gives up its widgets.</summary>
    private void SyncBar()
    {
        if (!Shared.TopBar.Enabled)
        {
            if (Bar is null) return;
            Bar.Close();
            Bar = null;
            Dock.SyncItems();
            Dock.Relayout(snap: true);
            RunWidgets();
            return;
        }
        if (Bar is not null) return;
        Bar = new DockWindow(this, Core.Settings.DockRole.Bar);
        ShowBar();
        Dock.SyncItems();
        Dock.Relayout(snap: true);
        RunWidgets();
        Notch?.Place();
        Notch?.BringToFront();
    }

    private void ShowBar()
    {
        if (Bar is null) return;
        try
        {
            Bar.Show();
        }
        catch (Exception e)
        {
            // The dock stays up without it.
            Log.Error("top bar", e);
            try { Bar.Close(); } catch (Exception) { }
            Bar = null;
        }
    }

    /// <summary>Opens the notch, or closes it, as the setting says. Nothing of it is made while it is off.</summary>
    private void SyncNotch()
    {
        if (!Shared.MediaNotch)
        {
            Notch?.Close();
            Notch = null;
            return;
        }
        if (Notch is not null) return;
        var media = EnsureMedia();
        try
        {
            Notch = new NotchWindow(this, media);
        }
        catch (Exception e)
        {
            Log.Error("notch", e);
            return;
        }
        _ = media.StartAsync();
    }

    /// <summary>Opens the side indicator, or closes it, as the setting says. Nothing of it is made while it is off.</summary>
    private void SyncSideIndicator()
    {
        if (!Shared.VolumeIndicator)
        {
            SideIndicator?.Close();
            SideIndicator = null;
            return;
        }
        if (SideIndicator is not null) return;
        try
        {
            SideIndicator = new SideIndicatorWindow(this);
        }
        catch (Exception e)
        {
            Log.Error("side indicator", e);
        }
    }

    private WorkspaceSwitcher? _workspaces;

    public WorkspaceSwitcher Workspaces => _workspaces ??= new WorkspaceSwitcher(this);

    private DockHub.Voice.VoiceService? _voice;

    public DockHub.Voice.VoiceService Voice => _voice ??= new DockHub.Voice.VoiceService(this);

    private DockHub.Desktop.DesktopWidgets? _desktop;

    /// <summary>1.x's widgets on the desktop; null until there is one.</summary>
    public DockHub.Desktop.DesktopWidgets? Desktop => _desktop;

    /// <summary>The installed HTML widgets changed: every place that shows widgets looks again.</summary>
    public void SyncWidgetPlaces()
    {
        if (_exiting) return;
        foreach (var dock in Docks) dock.SyncItems();
        Bar?.OnSettingChanged("items");
        SyncDesktop();
    }

    private DockHub.Pets.PetWalks? _pets;

    /// <summary>The pet widget's walks along the dock; made with the first pet.</summary>
    public DockHub.Pets.PetWalks? Pets => _pets;

    private void SyncDesktop()
    {
        if (_exiting) return;
        if (_pets is not null || Shared.Items.Any(i => i.Widget == "pet")) (_pets ??= new DockHub.Pets.PetWalks(this)).Sync();
        if (_desktop is null && !Shared.Items.Any(DockHub.Core.Desktop.DesktopStacks.IsOnDesktop)) return;
        _desktop ??= new DockHub.Desktop.DesktopWidgets(this);
        _desktop.Sync();
    }

    private Focus.FocusMode? _focus;

    /// <summary>1.x's focus mode, with its statistics and sounds; made the first time something needs it.</summary>
    public Focus.FocusMode Focus => _focus ??= new Focus.FocusMode(this);

    public Focus.FocusMode? FocusIfStarted => _focus;

    private Focus.ScreenTime? _screenTime;

    public Focus.ScreenTime ScreenTime => _screenTime ??= new Focus.ScreenTime(this);

    private Scenes.SceneRunner? _scenes;

    public Scenes.SceneRunner Scenes => _scenes ??= new Scenes.SceneRunner(this);

    private Scenes.StageManager? _stage;

    public Scenes.StageManager Stage => _stage ??= new Scenes.StageManager(this);

    private Automations.AutomationRunner? _automations;

    public Automations.AutomationRunner Automations => _automations ??= new Automations.AutomationRunner(this);

    /// <summary>Starts what these settings ask for; nothing is made while there is no rule, stage or screen time.</summary>
    private void SyncRoutines()
    {
        if (_exiting) return;
        if (_stage is not null || Shared.StageManager) Stage.Sync();
        if (_screenTime is not null || Shared.ScreenTime) ScreenTime.Apply();
        if (_automations is not null || Shared.Automations.Count > 0) Automations.Sync();
        if (_summary is not null || (Shared.AssistantEnabled && Shared.AssistantDailySummary)) Summary.Sync();
    }

    /// <summary>The shortcuts of scenes and automations, for the dock to register with its own.</summary>
    public IReadOnlyList<(string Name, Core.Input.Hotkey Hotkey, Action Run)> ExtraHotkeys()
    {
        var list = new List<(string, Core.Input.Hotkey, Action)>();
        foreach (var scene in Shared.Scenes)
            if (Core.Input.Hotkey.Parse(scene.Hotkey) is { } hotkey)
            {
                string id = scene.Id;
                list.Add(("scene " + scene.Name, hotkey, () => Scenes.Open(id)));
            }
        if (Shared.Automations.Count > 0) list.AddRange(Automations.Shortcuts());
        return list;
    }

    private TrayHost? _tray;

    /// <summary>Other apps' notification area icons, while DockHub has the taskbar's place.</summary>
    public TrayHost Tray => _tray ??= new TrayHost(this);

    private DockHub.Updates.UpdateService? _updates;

    public DockHub.Updates.UpdateService Updates => _updates ??= new DockHub.Updates.UpdateService(this);

    private PhoneLink? _phone;

    /// <summary>The phone link (listens only while the setting is on).</summary>
    public PhoneLink Phone => _phone ??= new PhoneLink(this);

    public PhoneLink? PhoneIfStarted => _phone;

    /// <summary>Every widget run again (the dock's items or the Start menu's changed wholesale: a workspace switch).</summary>
    public void RestartWidgets()
    {
        _widgetViews.Clear();
        _widgetPanels.Clear();
        RunWidgets();
    }

    public void ChangeV2(Action<V2Settings> change)
    {
        change(V2);
        Store.NotifyV2Changed();
        foreach (var dock in Docks) dock.OnV2Changed();
        Bar?.OnV2Changed();
        Widgets.SetPower(PowerProfile.Saving);
    }

    public void SetGlass(GlassKind glass)
    {
        _glassOverride = null;
        ChangeV2(v => v.Glass = glass);
    }

    private void SaveNow()
    {
        try
        {
            Store.Save();
            DailyBackup();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("settings not saved", e);
        }
    }

    private void DailyBackup()
    {
        try { Store.DailyBackup(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn("daily backup failed: " + e.Message);
        }
    }

    // ---------------------------------------------------------------- Taskbar

    /// <summary>Replace: the Windows taskbar is hidden while DockHub runs. ShowBoth: it stays.</summary>
    public bool ReplacesTaskbar => Shared.TaskbarMode == TaskbarMode.Replace;

    private void ApplyTaskbar()
    {
        if (ReplacesTaskbar) Taskbar.Hide();
        else
        {
            Taskbar.Restore();
            Taskbar.StopWatching();
        }
    }

    // ---------------------------------------------------------------- Power

    /// <summary>Windows said the power source or energy saver changed.</summary>
    public void OnPowerChanged()
    {
        var state = Platform.Power.Read();
        var profile = PowerPolicy.Decide(V2.BatterySaving, state);
        PowerState = state;
        if (profile == PowerProfile) return;
        PowerProfile = profile;
        Log.Info($"power: {(profile.Saving ? "saving" : "normal")} (battery {state.OnBattery}, energy saver {state.EnergySaver})");
        Widgets.SetPower(profile.Saving);
        foreach (var dock in Docks) dock.UpdateRefraction();
    }

    // ---------------------------------------------------------------- Widgets

    private ProcessStartInfo WidgetHostStart(string pipe)
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "DockHub.WidgetHost.exe");
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppContext.BaseDirectory };
        info.ArgumentList.Add("--pipe");
        info.ArgumentList.Add(pipe);
        info.ArgumentList.Add("--parent");
        info.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return info;
    }

    private List<WidgetInstance> _running = [];

    /// <summary>A running widget of this type, wherever it stands; null without one.</summary>
    public string? WidgetOf(string type) => _running.FirstOrDefault(w => w.Type == type)?.Id;

    /// <summary>Tells the widget process exactly which widgets the dock has (it starts, stops and restarts what differs).</summary>
    public void RunWidgets()
    {
        bool barOn = Bar is not null;
        // The top bar lies across the screen while the dock may stand on a side: its widgets get their own layout.
        bool barCompact = Bar is { } bar && DockGeometry.IsVertical(bar.EdgeOf);
        var instances = Shared.Items
            .Where(i => i.Kind == DockItemKind.Widget && !string.IsNullOrEmpty(i.Widget) && !DockHub.Web.WebWidgetService.IsWeb(i.Widget))
            .Where(i => WidgetPlacement.ShowsOn(i, DockRole.Main, barOn) || WidgetPlacement.ShowsOn(i, DockRole.Bar, barOn))
            .Select(i => barOn && WidgetPlacement.OnBar(i)
                ? new WidgetInstance(i.Id, i.Widget!, i.Variant, i.Settings, WidgetPlacement.BarSurface, barCompact)
                : new WidgetInstance(i.Id, i.Widget!, i.Variant, i.Settings))
            .ToList();
        instances.AddRange(Shared.Items.Where(i => DockHub.Core.Desktop.DesktopStacks.IsOnDesktop(i) && !string.IsNullOrEmpty(i.Widget) && !DockHub.Web.WebWidgetService.IsWeb(i.Widget))
            .Select(i => new WidgetInstance(i.Id, i.Widget!, i.Variant, i.Settings, WidgetPlacement.DesktopSurface, false)));
        // The Start menu's widgets run too, so the menu opens with them drawn.
        instances.AddRange(V2.StartWidgets.Where(w => w.Type.Length > 0).Select(w => new WidgetInstance(w.Id, w.Type, w.Variant, w.Settings, null, false)));
        var globals = new JsonObject
        {
            ["timeFormat"] = Shared.TimeFormat,
            ["language"] = Shared.Language.ToString(),
            // On a side edge widgets get a square: they draw their small layouts.
            ["compact"] = DockGeometry.IsVertical(Shared.Edge),
            // Widgets keep their data where 1.x keeps it (notes, tasks, habits), beside config.json.
            ["data"] = Program.Paths.Data,
        };
        _focus?.KeepSessions(instances.Select(i => i.Id));
        _running = instances;
        Widgets.Run(instances, globals, PowerProfile.Saving);
        DockWidgets.Run(instances, DockGeometry.IsVertical(Shared.Edge), Strings.Code);
    }

    private void OnWidgetEvent(HostEvent e)
    {
        switch (e)
        {
            case WidgetViewEvent view:
                _widgetViews[view.Id] = (view.Width, view.Root);
                if (view.Panel is { } panel)
                {
                    _widgetPanels[view.Id] = panel;
                    if (global::DockHub.Dock.WidgetPanelWindow.Current is { } open && open.Id == view.Id) open.Show(panel);
                }
                else
                {
                    _widgetPanels.Remove(view.Id);
                    if (global::DockHub.Dock.WidgetPanelWindow.Current is { } open && open.Id == view.Id) open.Close();
                }
                foreach (var dock in Docks) dock.ShowWidget(view.Id, view.Width, view.Root);
                Bar?.ShowWidget(view.Id, view.Width, view.Root);
                _desktop?.Show(view.Id);
                global::DockHub.Start.StartMenuWindow.Current?.WidgetChanged(view.Id);
                break;
            case WidgetStateEvent { Name: "focus" } focusing:
                Focus.Report(focusing.Id, focusing.On);
                break;
            case WidgetStateEvent { Name: "sound:cat" or "sound:dog" } petted:
                Appearance.DockSounds.Pet(this, dog: petted.Name == "sound:dog");
                break;
            case WidgetFactsEvent facts:
                _summary?.OnFacts(facts);
                break;
            case WidgetNotifyEvent notify:
                Notifier.Show(this, notify.Title, notify.Body);
                break;
            case WidgetSaveEvent save:
                // Into the item in config.json, where 1.x keeps a widget's settings too.
                var item = Shared.Items.FirstOrDefault(i => i.Id == save.Id);
                if (item is null)
                {
                    SaveStartWidgetSettings(save.Id, save.Settings);
                    break;
                }
                item.Node["settings"] = save.Settings.DeepClone();
                Shared.NotifyItemsChanged();
                break;
            case WidgetErrorEvent error:
                if (error.Disabled)
                {
                    _widgetViews.Remove(error.Id);
                    _widgetPanels.Remove(error.Id);
                    foreach (var dock in Docks) dock.WidgetStopped(error.Id);
                    Bar?.WidgetStopped(error.Id);
                    _desktop?.Dim(error.Id);
                }
                break;
            case HostStateEvent state:
                Log.Info($"widget process: {state.State}" + (state.Reason is { } why ? $" ({why})" : ""));
                foreach (var dock in Docks) dock.OnWidgetHostState(state.State);
                Bar?.OnWidgetHostState(state.State);
                if (state.State is HostState.Restarting or HostState.Failed) _focus?.ForgetSessions();
                if (state.State == HostState.Running) SyncDesktop();
                else if (state.State is HostState.Restarting or HostState.Failed) _desktop?.Dim(null);
                break;
        }
    }

    // ---------------------------------------------------------------- Exit

    /// <summary>The way out: saves, stops the widgets, gives back the taskbar and the screen edge, then exits.</summary>
    public void Exit(string reason)
    {
        if (_exiting) return;
        _exiting = true;
        Log.Info("exiting: " + reason);
        _saveTimer.Stop();
        IdleMemory?.Stop();
        try
        {
            _focus?.Exit();
            _screenTime?.Save();
            _stage?.Stop();
        }
        catch (Exception e)
        {
            Log.Error("focus and stage stop", e);
        }
        _summary?.Stop();
        _pets?.Stop();
        _sync?.Stop();
        _plugins?.StopAll();
        _webWidgets?.Stop();
        SaveNow();
        Emergency();
        DragZones?.Dispose();
        _desktop?.Close();
        Notch?.Close();
        SideIndicator?.Close();
        ControlCenter.ControlCenterWindow.Current?.Close();
        Bar?.Close();
        foreach (var dock in _secondaryDocks.Values) dock.Close();
        Dock.Close();
        Program.Session.Ended();
        Application.Current.Exit();
    }

    /// <summary>
    /// What must happen however DockHub ends (crash, Windows shutting down, process exit): the taskbar comes back, the
    /// screen edge is freed and the widget process stops. Any thread, more than once is fine.
    /// </summary>
    public void Emergency()
    {
        lock (_emergencyGate)
        {
            if (_emergencyDone) return;
            _emergencyDone = true;
        }
        try { _tray?.Stop(); } catch (Exception e) { Log.Error("tray stop", e); }
        try { _stage?.Restore(); } catch (Exception e) { Log.Error("stage restore", e); }
        try { Taskbar.Restore(); } catch (Exception e) { Log.Error("taskbar restore", e); }
        try { Dock?.ReleaseEdge(); } catch (Exception e) { Log.Error("appbar remove", e); }
        try { Bar?.ReleaseEdge(); } catch (Exception e) { Log.Error("bar appbar remove", e); }
        foreach (var dock in _secondaryDocks.Values.ToArray())
            try { dock.ReleaseEdge(); } catch (Exception e) { Log.Error("display dock appbar remove", e); }
        Notifier.Unregister();
        try { DockWidgets.StopAll(); } catch (Exception e) { Log.Error("dock widgets stop", e); }
        try { Widgets.Dispose(); } catch (Exception e) { Log.Error("widget process stop", e); }
        try { Power.Dispose(); } catch (Exception e) { Log.Error("power", e); }
        _updates?.Dispose();
        try { _phone?.Dispose(); } catch (Exception e) { Log.Error("phone link", e); }
    }
}
