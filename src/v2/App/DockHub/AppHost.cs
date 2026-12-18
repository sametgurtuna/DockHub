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
        Taskbar = new Taskbar(Program.Session);
    }

    public static AppHost? Current { get; private set; }

    public DispatcherQueue Ui => _ui;
    public SettingsStore Store { get; }
    public LoadReport Load { get; private set; } = new();
    public WidgetHostClient Widgets { get; }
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

    /// <summary>1.x's media notch, while it is on.</summary>
    public NotchWindow? Notch { get; private set; }

    /// <summary>1.x's volume and brightness indicator at the right edge, while its setting is on.</summary>
    public SideIndicatorWindow? SideIndicator { get; private set; }

    /// <summary>Wi-Fi and Bluetooth, made when the control center first opens.</summary>
    public Radios Radios => _radios ??= new Radios(action => _ui.TryEnqueue(() => action()));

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

        Store.Changed += () => { _saveTimer.Stop(); _saveTimer.Start(); };
        Shared.Changed += OnSettingChanged;
        Widgets.Event += e => _ui.TryEnqueue(() => OnWidgetEvent(e));

        PowerState = Platform.Power.Read();
        PowerProfile = PowerPolicy.Decide(V2.BatterySaving, PowerState);

        Dock = new DockWindow(this);
        // Made before the dock shows, so the dock leaves the bar's widgets to it from the first frame.
        if (Shared.TopBar.Enabled) Bar = new DockWindow(this, Core.Settings.DockRole.Bar);
        Dock.Show();
        ShowBar();
        // A dock on a side starts below the bar, which holds its strip only now.
        if (Bar is { Reserving: true }) Dock.Relayout(snap: true);
        ApplyTaskbar();
        Power.Register(Dock.Hwnd);

        DragZones = new Zones.DragZones(this);
        DragZones.Sync();
        SyncNotch();
        // An earlier run that hid Windows' volume indicator and could not bring it back (a crash): back now.
        if (!Shared.VolumeIndicator || !Shared.HideWindowsVolumeOsd) VolumeOsd.Restore(evenIfNotHiddenHere: true);
        SyncSideIndicator();

        RunWidgets();
        _ui.TryEnqueue(DispatcherQueuePriority.Low, Widgets.Start);

        Program.Instance.Listen(
            onActivate: () => _ui.TryEnqueue(() => Dock.Greet()),
            onExit: () => _ui.TryEnqueue(() => Exit("asked by another start")));

        // The daily copy of the settings, once things have settled.
        var backup = _ui.CreateTimer();
        backup.Interval = TimeSpan.FromSeconds(3);
        backup.IsRepeating = false;
        backup.Tick += (_, _) => DailyBackup();
        backup.Start();

        IdleMemory = new IdleMemory(_ui);
        IdleMemory.Start();

        if (Program.Options.MeasurePath is { } path)
            _ = new Diagnostics.Measurement(this, path, Program.Options.ScreenshotDir, Program.Options.Quick).RunAsync();
    }

    // ---------------------------------------------------------------- Settings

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
                Dock.SyncItems();
                Bar?.OnSettingChanged(name);
                RunWidgets();
                break;
            case "taskbarMode":
                ApplyTaskbar();
                Dock.Relayout(snap: true);
                Dock.OnSettingChanged(name);
                Bar?.OnSettingChanged(name);
                break;
            case "autoHide":
                // The dock gives its edge back (or takes it again) and hides or shows itself.
                Dock.OnSettingChanged(name);
                Bar?.OnSettingChanged(name);
                break;
            case "timeFormat":
                RunWidgets();
                Bar?.OnSettingChanged(name);
                break;
            case "language":
                // The dock's words, then the widgets'.
                Dock.OnSettingChanged(name);
                Bar?.OnSettingChanged(name);
                RunWidgets();
                break;
            case "edge":
                Dock.OnSettingChanged(name);
                Bar?.OnSettingChanged(name);
                // The bar may have moved after the dock placed itself beside it.
                if (Bar is not null) Dock.Relayout(snap: true);
                RunWidgets();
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
                Dock.OnSettingChanged(name);
                Bar?.OnSettingChanged(name);
                if (name == "monitorDevice") Notch?.Place();
                break;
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

    public void ChangeV2(Action<V2Settings> change)
    {
        change(V2);
        Store.NotifyV2Changed();
        Dock.OnV2Changed();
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

    /// <summary>Tells the widget process exactly which widgets the dock has (it starts, stops and restarts what differs).</summary>
    public void RunWidgets()
    {
        // Desktop widgets have no place in 2.0 yet: they don't run.
        bool barOn = Bar is not null;
        // The top bar lies across the screen while the dock may stand on a side: its widgets get their own layout.
        bool barCompact = Bar is { } bar && DockGeometry.IsVertical(bar.EdgeOf);
        var instances = Shared.Items
            .Where(i => i.Kind == DockItemKind.Widget && !string.IsNullOrEmpty(i.Widget))
            .Where(i => WidgetPlacement.ShowsOn(i, DockRole.Main, barOn) || WidgetPlacement.ShowsOn(i, DockRole.Bar, barOn))
            .Select(i => barOn && WidgetPlacement.OnBar(i)
                ? new WidgetInstance(i.Id, i.Widget!, i.Variant, i.Settings, WidgetPlacement.BarSurface, barCompact)
                : new WidgetInstance(i.Id, i.Widget!, i.Variant, i.Settings))
            .ToList();
        var globals = new JsonObject
        {
            ["timeFormat"] = Shared.TimeFormat,
            ["language"] = Shared.Language.ToString(),
            // On a side edge widgets get a square: they draw their small layouts.
            ["compact"] = DockGeometry.IsVertical(Shared.Edge),
        };
        Widgets.Run(instances, globals, PowerProfile.Saving);
    }

    private void OnWidgetEvent(HostEvent e)
    {
        switch (e)
        {
            case WidgetViewEvent view:
                Dock.ShowWidget(view.Id, view.Width, view.Root);
                Bar?.ShowWidget(view.Id, view.Width, view.Root);
                break;
            case WidgetSaveEvent save:
                // Into the item in config.json, where 1.x keeps a widget's settings too.
                var item = Shared.Items.FirstOrDefault(i => i.Id == save.Id);
                if (item is null) break;
                item.Node["settings"] = save.Settings.DeepClone();
                Shared.NotifyItemsChanged();
                break;
            case WidgetErrorEvent error:
                if (error.Disabled)
                {
                    Dock.WidgetStopped(error.Id);
                    Bar?.WidgetStopped(error.Id);
                }
                break;
            case HostStateEvent state:
                Log.Info($"widget process: {state.State}" + (state.Reason is { } why ? $" ({why})" : ""));
                Dock.OnWidgetHostState(state.State);
                Bar?.OnWidgetHostState(state.State);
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
        SaveNow();
        Emergency();
        DragZones?.Dispose();
        Notch?.Close();
        SideIndicator?.Close();
        ControlCenter.ControlCenterWindow.Current?.Close();
        Bar?.Close();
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
        try { Taskbar.Restore(); } catch (Exception e) { Log.Error("taskbar restore", e); }
        try { Dock?.ReleaseEdge(); } catch (Exception e) { Log.Error("appbar remove", e); }
        try { Bar?.ReleaseEdge(); } catch (Exception e) { Log.Error("bar appbar remove", e); }
        try { Widgets.Dispose(); } catch (Exception e) { Log.Error("widget process stop", e); }
        try { Power.Dispose(); } catch (Exception e) { Log.Error("power", e); }
    }
}
