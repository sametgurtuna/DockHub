using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Markup;
using CustomDock.Core;
using CustomDock.Dock;
using CustomDock.Services;
using CustomDock.Settings;
using CustomDock.Shell;
using Microsoft.Win32;

namespace CustomDock;

public partial class App : Application
{
    private SingleInstance? _singleInstance;
    private bool _running;
    private ShellHost? _shell;
    private DockWindow? _dock;
    private bool _justUpdated;
    /// <summary>Docks on the other displays (when "Show on all displays" is on), keyed by device name.</summary>
    private readonly Dictionary<string, DockWindow> _secondaryDocks = new(StringComparer.OrdinalIgnoreCase);
    private DockWindow? _topBar;
    private Notch.MediaNotchWindow? _mediaNotch;
    private Notch.SideIndicatorWindow? _sideIndicator;
    private TopBarSettings? _topBarSettings;
    private TrayIconManager? _tray;
    private SettingsWindow? _settings;
    private AppPickerWindow? _appPicker;
    private IdleMemory? _idleMemory;
    private bool _cleanedUp;
    private static bool _taskbarTouched;
    private System.Collections.Specialized.NotifyCollectionChangedEventHandler? _trayIconsChangedHandler;

    public static App Instance => (App)Current;
    public ShellHost? Shell => _shell;

    private readonly Stopwatch _startupClock = Stopwatch.StartNew();

    /// <summary>"--measure-startup file": measure the startup and ten seconds after it, write them there and quit (CI).</summary>
    private string? _measureFile;

    protected override void OnStartup(StartupEventArgs e)
    {
        StartupPacing.MarkStart();

        // Date and number formats in XAML bindings should follow system culture (defaults to en-US).
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag)));

        // WPF animations are capped at 60 FPS by default; keep smooth on high refresh rate displays.
        System.Windows.Media.Animation.Timeline.DesiredFrameRateProperty.OverrideMetadata(
            typeof(System.Windows.Media.Animation.Timeline),
            new FrameworkPropertyMetadata { DefaultValue = Math.Clamp(Native.NativeMethods.GetRefreshRate(), 60, 240) });

        base.OnStartup(e);
        _measureFile = ArgumentValue(e.Args, "--measure-startup");
        AppPaths.EnsureCreated();

        // "DockHub.exe activity start --title ...": a script shows something in the running DockHub's notch.
        if (e.Args.Length > 0 && e.Args[0].Equals("activity", StringComparison.OrdinalIgnoreCase))
        {
            Shutdown(SendActivity(e.Args));
            return;
        }

        // Emergency recovery: "DockHub.exe --restore-taskbar"
        if (e.Args.Any(a => a.Equals("--restore-taskbar", StringComparison.OrdinalIgnoreCase)))
        {
            TaskbarController.ForceShow();
            Shutdown();
            return;
        }

        // "DockHub.exe --pin <file>": Explorer right-click pin integration
        if (PinArgumentPath(e.Args) is { } pinPath)
            ExplorerPinMenu.Enqueue(pinPath);

        // "DockHub.exe --install-widget <file>": a .dockwidget package opened in File Explorer
        if (ArgumentValue(e.Args, InstallWidgetArgument) is { } packagePath)
            RequestQueue.WidgetPackages.Enqueue(packagePath);

        _singleInstance = new SingleInstance();
        bool exitRequested = e.Args.Any(a => a.Equals("--exit", StringComparison.OrdinalIgnoreCase));
        if (exitRequested)
        {
            // "DockHub.exe --exit": cleanly closes the running instance.
            if (!_singleInstance.TryAcquire())
            {
                SingleInstance.SignalExit();
                _singleInstance.WaitForExit(TimeSpan.FromSeconds(15));
            }
            Shutdown();
            return;
        }

        // Started by the installer after an update: the old version may still be closing.
        _justUpdated = e.Args.Any(a => a.Equals(UpdatedArgument, StringComparison.OrdinalIgnoreCase));
        if (!_singleInstance.TryAcquire(_justUpdated ? TimeSpan.FromSeconds(20) : TimeSpan.Zero))
        {
            // Second instance triggered by toast click closes silently; otherwise show settings of running instance.
            if (PinArgumentPath(e.Args) is not null)
                SingleInstance.SignalPin();
            else if (ArgumentValue(e.Args, InstallWidgetArgument) is not null)
                SingleInstance.SignalWidget();
            else if (!e.Args.Any(a => a.Contains("ToastActivated", StringComparison.OrdinalIgnoreCase)))
                SingleInstance.SignalExisting();
            Shutdown();
            return;
        }

        _running = true;
        RegisterCrashHandlers();
        _idleMemory = new IdleMemory(Dispatcher);
        _idleMemory.Start();

        // If the previous session crashed while taskbar was hidden, restore it before ManagedShell starts.
        TaskbarController.RecoverFromPreviousSession();

        System.Windows.Forms.Application.EnableVisualStyles();

        AppServices.ConfigService.Load();
        var config = AppServices.Config;
        if (config.DebugLogging) Log.DebugEnabled = true;
        L.Initialize(config.Language);
        TimeFormats.Apply(config.TimeFormat);
        config.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppConfig.TimeFormat)) TimeFormats.Apply(AppServices.Config.TimeFormat);
        };

        // How the last session ended, and restart by Windows if this one crashes.
        if (!CrashRecovery.Begin(e.Args))
        {
            // Windows restarted DockHub after it crashed repeatedly: stop here and leave the taskbar to Windows. Nothing
            // was started yet, and the full clean-up would also clear the notification.
            CrashRecovery.NotifyLoop();
            CrashRecovery.End();
            _running = false;
            Shutdown();
            return;
        }
        ApplyMotionLevel();
        TextScale.Initialize();
        Controls.WidgetCard.AlignWidths = config.AlignWidgetWidths;
        Widgets.Web.WebWidgetCatalog.LoadAll();
        Widgets.Web.WebWidgetDevReload.Apply(config.DebugLogging);
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Accessibility) ApplyMotionLevel();
        };
        ThemeManager.Apply(config.Theme);

        if (config.StartWithWindows != StartupManager.IsEnabled())
            StartupManager.Set(config.StartWithWindows); // Also updates path if exe was moved
        ExplorerPinMenu.Set(config.ExplorerPinMenu);

        StartShell();

        _tray = new TrayIconManager();
        AppServices.Notifications.Fallback = (title, body) => _tray?.ShowBalloon(title, body);
        AppServices.Notifications.Initialize();
        if (AppServices.ConfigService.RecoveredFromBackup is { } backupDate)
            AppServices.Notifications.Show(L.T("Settings restored from backup"), L.T("config.json was damaged, so DockHub loaded your backup from {0}.", backupDate.ToString("g")));
        AppServices.Reminders.Start();
        BatteryHealthService.Start();
        ItemDataStore.PurgeOld();
        AppServices.Updates.UpdateAvailable += OnUpdateAvailable;
        if (AppServices.Updates.TakeUnfinishedInstall())
            AppServices.Notifications.Show(L.T("The update didn't finish"),
                L.T("DockHub is still on {0}. The installer's log is in {1}.", UpdateService.CurrentRelease, UpdateService.InstallerLogPath), "update",
                new ToastAction(L.T("Details"), NotificationService.ActionOpenUpdate));
        AppServices.Updates.Start();
        AssistantSummary.Start();
        _ = CheckWidgetUpdatesAsync();

        CreateDock();
        ApplyTaskbarMode();
        StartKeyboardShortcuts();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, DesktopWidgets.Start);
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, Dock.StageManager.Sync);
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, Dock.ControlCenterWindow.RestorePinned);
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, UpdateActivityApi);
        // Before the profile rules: a profile a rule switches to at startup is applied in full (theme and all).
        config.PropertyChanged += OnConfigChanged;
        FocusMode.Start();
        FocusSounds.Start();
        FocusStats.Start();
        AppServices.ScreenTime.Apply(config.ScreenTime);
        StartAutomations();
        UndoToast.Attach(AppServices.ConfigService.History);
        WidgetItemView.SettingsRequested += item => ShowSettings("items", item.Id);

        _singleInstance.Listen(Dispatcher, () => ShowSettings(), ExitApplication, ProcessPinRequests, ProcessWidgetPackages, ActivityHub.ProcessQueued);
        ProcessPinRequests();
        ProcessWidgetPackages();
        SystemEvents.SessionEnding += (_, _) => Cleanup();

        if (config.IsFirstRun && !config.WelcomeShown && _measureFile is null)
            ShowWelcome();

        Log.Info($"DockHub started (v{typeof(App).Assembly.GetName().Version}, mode: {config.TaskbarMode}).");
        CrashRecovery.AfterStartup(Dispatcher);
        WhatsNew.AfterStartup(Dispatcher, config.IsFirstRun);

        if (Log.DebugEnabled)
        {
            // Once windows and tray icons have settled, record how DockHub sees them.
            var diagnosticsTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            diagnosticsTimer.Tick += (_, _) =>
            {
                diagnosticsTimer.Stop();
                if (_shell is not null) Log.Debug("Startup diagnostics:" + Environment.NewLine + WindowDiagnostics.Dump(_shell, AppServices.Config));
            };
            diagnosticsTimer.Start();
        }
    }

    private void StartShell()
    {
        var config = AppServices.Config;
        _shell = new ShellHost(config.TaskbarMode == TaskbarMode.Replace, config.PinnedTrayIcons);
        AppServices.Shell = _shell;
        _taskbarTouched = true;

        if (_shell.Tray is { } tray)
        {
            if (config.PinnedTrayIcons is null)
                TrayPreferences.ImportWindowsPromotedIcons(tray);
            _trayIconsChangedHandler = (_, _) => TrayPreferences.ApplyNewIcons(tray);
            tray.TrayIcons.CollectionChanged += _trayIconsChangedHandler;
        }
    }

    /// <summary>Automations (Settings › Automations), including the profile rules of 1.2.</summary>
    private void StartAutomations()
    {
        if (_shell is null) return;
        var running = _shell.RunningApps;
        AppServices.Automations.Start(() =>
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in running.Groups)
                foreach (var window in group.Windows)
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(window.WinFileName)) names.Add(ProfileRules.NormalizeApp(window.WinFileName));
                    }
                    catch { /* window closed meanwhile */ }
                }
            return names;
        });
        running.GroupsChanged += AppServices.Automations.Queue;
    }

    private void RegisterCrashHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error(args.Exception, "Unhandled UI exception");
            args.Handled = true; // Prevent single widget error from taking down the entire dock.
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                Log.Error(ex, "Fatal exception");
            SafeRestoreTaskbar();
        };

        AppDomain.CurrentDomain.ProcessExit += (_, _) => SafeRestoreTaskbar();

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error(args.Exception, "Unobserved task exception");
            args.SetObserved();
        };
    }

    /// <summary>Ensures the user is never left without a taskbar: called on all exit paths.</summary>
    private static void SafeRestoreTaskbar()
    {
        try { Native.VolumeOsd.Restore(); } catch { }
        if (!_taskbarTouched) return;
        try
        {
            AppServices.Shell?.Taskbar.Restore();
        }
        catch
        {
            // Last resort: will be restored via session.json on next launch.
        }
    }

    /// <summary>Newer versions of the web widgets installed from a link, at most once a day, a minute after startup.</summary>
    private static async Task CheckWidgetUpdatesAsync()
    {
        if (!Widgets.Web.WebWidgetCatalog.Installed.Any(m => Widgets.Web.WidgetSource.Read(m.Folder) is not null)) return;
        await Task.Delay(TimeSpan.FromMinutes(1));
        var fresh = await Widgets.Web.WebWidgetUpdates.CheckAsync(Widgets.Web.WebWidgetDownloader.Client);
        foreach (var update in fresh)
            AppServices.Notifications.Show(L.T("Widget update: {0}", update.Name), L.T("Version {0} is available (you have {1}).", update.Version, update.InstalledVersion),
                "widget-update-" + update.Id, new ToastAction(L.T("Open the gallery"), NotificationService.ActionOpenGallery));
    }

    private void CreateDock()
    {
        _dock = new DockWindow(AppServices.Config, new ConfigDockSurface(AppServices.Config, DockRole.Main), _shell!);
        _dock.ContentRendered += OnFirstDockFrame;
        _dock.Start();
        SyncSecondaryDocks();
        WatchTopBar();
        SyncTopBar();
        SyncMediaNotch();
        SyncSideIndicator();
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        if (AppServices.Config.SyncFolder is not null) AppServices.Sync.Start();
    }

    /// <summary>Follows the top bar's on/off switch (also when a profile brings other bar settings).</summary>
    private void WatchTopBar()
    {
        if (_topBarSettings is not null) _topBarSettings.PropertyChanged -= OnTopBarChanged;
        _topBarSettings = AppServices.Config.TopBar;
        _topBarSettings.PropertyChanged += OnTopBarChanged;
    }

    private void OnTopBarChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TopBarSettings.Enabled)) SyncTopBar();
    }

    /// <summary>Opens or closes the top bar's window; the docks then show or give back the bar's widgets.</summary>
    private void SyncTopBar()
    {
        if (_shell is null || _dock is null || _cleanedUp) return;
        var config = AppServices.Config;
        bool wanted = config.TopBar.Enabled;
        if (wanted == (_topBar is not null)) return;

        if (wanted)
        {
            // The docks give up the bar's widgets first, so that no widget is live on two windows at once.
            DockWindow.MarkBarFailed(false);
            foreach (var dock in DockWindow.All.ToList()) dock.ApplySettings();
            BarDockSurface? surface = null;
            try
            {
                surface = new BarDockSurface(config);
                _topBar = new DockWindow(config, surface, _shell);
                _topBar.Start();
                Log.Info("Top bar opened.");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to open the top bar");
                // Its widgets go back to the main dock; turning the bar off and on tries again.
                DockWindow.MarkBarFailed(true);
                try { _topBar?.CloseDock(); } catch (Exception closeError) { Log.Error(closeError, "Failed to close the top bar"); }
                if (_topBar is null) surface?.Dispose();
                _topBar = null;
            }
        }
        else
        {
            _topBar!.CloseDock();
            _topBar = null;
            Log.Info("Top bar closed.");
        }
        // The bar's widgets move between the bar and the dock.
        foreach (var dock in DockWindow.All.ToList()) dock.ApplySettings();
    }

    /// <summary>Opens or closes the media notch with its setting.</summary>
    private void SyncMediaNotch()
    {
        if (_shell is null || _dock is null || _cleanedUp) return;
        bool wanted = AppServices.Config.MediaNotch;
        if (wanted == (_mediaNotch is not null)) return;
        if (wanted)
        {
            try
            {
                _mediaNotch = new Notch.MediaNotchWindow(_shell);
                Log.Info("Media notch opened.");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to open the media notch");
                try { _mediaNotch?.CloseNotch(); } catch (Exception closeError) { Log.Error(closeError, "Failed to close the media notch"); }
                _mediaNotch = null;
            }
        }
        else
        {
            _mediaNotch!.CloseNotch();
            _mediaNotch = null;
            Log.Info("Media notch closed.");
        }
    }

    /// <summary>Opens or closes the volume and brightness indicator with its setting.</summary>
    private void SyncSideIndicator()
    {
        if (_shell is null || _dock is null || _cleanedUp) return;
        bool wanted = AppServices.Config.VolumeIndicator;
        // An earlier run that hid Windows' volume indicator and could not bring it back (a crash) is undone here.
        if (!wanted || !AppServices.Config.HideWindowsVolumeOsd) Native.VolumeOsd.Restore(evenIfNotHiddenHere: true);
        if (wanted == (_sideIndicator is not null)) return;
        if (wanted)
        {
            try
            {
                _sideIndicator = new Notch.SideIndicatorWindow(_shell);
                Log.Info("Volume indicator opened.");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to open the volume indicator");
                try { _sideIndicator?.CloseIndicator(); } catch (Exception closeError) { Log.Error(closeError, "Failed to close the volume indicator"); }
                _sideIndicator = null;
            }
        }
        else
        {
            _sideIndicator!.CloseIndicator();
            _sideIndicator = null;
            Log.Info("Volume indicator closed.");
        }
    }

    private void OnFirstDockFrame(object? sender, EventArgs e)
    {
        if (sender is Window window) window.ContentRendered -= OnFirstDockFrame;
        // Counted from the process start, so loading the runtime is included (a cold start after sign-in).
        TimeSpan sinceProcessStart;
        try { sinceProcessStart = DateTime.Now - Process.GetCurrentProcess().StartTime; }
        catch { sinceProcessStart = _startupClock.Elapsed; }
        AppInfo.StartupTime = sinceProcessStart;
        Log.Info($"First dock frame {sinceProcessStart.TotalMilliseconds:0} ms after process start ({_startupClock.ElapsedMilliseconds} ms in DockHub's own startup); " +
                 $"services created: {string.Join(", ", AppServices.CreatedServices())}.");
        PerfMonitor.Start();
        if (_measureFile is { } file) StartupMeasurement.Run(Dispatcher, file, sinceProcessStart, _startupClock.Elapsed, ExitApplication);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
        => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
        {
            if (_cleanedUp) return;
            SyncSecondaryDocks();
            AppServices.Automations.Queue();
        });

    /// <summary>Opens a dock on every display other than the main one, or closes them all.</summary>
    private void SyncSecondaryDocks()
    {
        if (_shell is null || _dock is null) return;
        var config = AppServices.Config;
        string mainDevice = Native.MonitorHelper.GetPreferred(config.MonitorDevice).DeviceName;
        var wanted = config.ShowOnAllDisplays
            ? Native.MonitorHelper.GetAll()
                .Select(m => m.DeviceName)
                .Where(d => !string.Equals(d, mainDevice, StringComparison.OrdinalIgnoreCase))
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool changed = false;
        foreach (var device in _secondaryDocks.Keys.Where(d => !wanted.Contains(d)).ToList())
        {
            _secondaryDocks[device].CloseDock();
            _secondaryDocks.Remove(device);
            changed = true;
        }

        foreach (var device in wanted.Where(d => !_secondaryDocks.ContainsKey(d)))
        {
            DockWindow? dock = null;
            DockSurface? surface = null;
            try
            {
                DockWindow.MarkDisplayFailed(device, false);
                surface = new DisplayDockSurface(config, device);
                dock = new DockWindow(config, surface, _shell, device);
                _secondaryDocks[device] = dock;
                dock.Start();
                changed = true;
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Failed to create dock on {device}");
                // Its widgets go back to the main dock; the next display change tries again.
                DockWindow.MarkDisplayFailed(device, true);
                _secondaryDocks.Remove(device);
                try { dock?.CloseDock(); } catch (Exception closeError) { Log.Error(closeError, $"Failed to close the dock on {device}"); }
                // A dock that failed to be built doesn't close; its surface stops listening here.
                if (dock is null) surface?.Dispose();
                changed = true;
            }
        }

        // Running apps are split between displays only while several docks exist.
        if (changed)
            foreach (var dock in DockWindow.All.ToList())
                dock.ApplySettings();
    }

    private HotkeyService? _hotkeys;
    private WinNumberHotkeys? _winNumbers;

    /// <summary>Configurable global shortcuts (null before startup finishes).</summary>
    public HotkeyService? Hotkeys => _hotkeys;

    /// <summary>Actions available to global shortcuts; later features add theirs here.</summary>
    private readonly Dictionary<string, Action> _hotkeyHandlers = new();

    public void RegisterHotkeyHandler(string actionId, Action handler) => _hotkeyHandlers[actionId] = handler;

    public bool HasHotkeyHandler(string actionId) => _hotkeyHandlers.ContainsKey(actionId);

    private void StartKeyboardShortcuts()
    {
        var config = AppServices.Config;
        RegisterHotkeyHandler(HotkeyActions.ToggleDock, DockWindow.ToggleAllDocks);
        RegisterHotkeyHandler(HotkeyActions.FocusDock, DockWindow.FocusMainDock);
        RegisterHotkeyHandler(HotkeyActions.NextProfile, AppServices.Profiles.SwitchToNext);
        RegisterHotkeyHandler(HotkeyActions.ClipboardHistory, Widgets.ClipboardWidget.RequestOpen);
        RegisterHotkeyHandler(HotkeyActions.OpenSettings, () => ShowSettings());
        RegisterHotkeyHandler(HotkeyActions.PinApp, () => ShowAppPicker());
        RegisterHotkeyHandler(HotkeyActions.ToggleAutoHide, () => config.AutoHide = !config.AutoHide);
        RegisterHotkeyHandler(HotkeyActions.ToggleMute, AppServices.Audio.ToggleMute);
        RegisterHotkeyHandler(HotkeyActions.VolumeUp, () => AppServices.Audio.StepVolume(0.05f));
        RegisterHotkeyHandler(HotkeyActions.VolumeDown, () => AppServices.Audio.StepVolume(-0.05f));
        RegisterHotkeyHandler(HotkeyActions.ToggleMicrophone, AppServices.Microphone.ToggleMute);
        RegisterHotkeyHandler(HotkeyActions.OpenLauncher, Dock.LauncherWindow.Toggle);
        RegisterHotkeyHandler(HotkeyActions.EditDock, DockWindow.ToggleEditMainDock);
        RegisterHotkeyHandler(HotkeyActions.DesktopWidgets, DesktopWidgets.ToggleRaised);
        RegisterHotkeyHandler(HotkeyActions.ControlCenter, Dock.ControlCenterWindow.Toggle);
        RegisterHotkeyHandler(HotkeyActions.StageManager, Dock.StageManager.Toggle);
        RegisterHotkeyHandler(HotkeyActions.FocusMode, FocusMode.Toggle);
        foreach (var (id, action) in CustomDock.Shell.WindowManager.Shortcuts)
            RegisterHotkeyHandler(id, () => CustomDock.Shell.WindowManager.Snap(action));
        _hotkeys = new HotkeyService(config, _hotkeyHandlers);
        CustomDock.Shell.WindowManager.SyncDragZones();
        SceneService.RegisterShortcuts();

        _winNumbers = new WinNumberHotkeys(DockWindow.InvokeAppShortcut, DockWindow.ShowShortcutNumbers);
        UpdateWinNumberHotkeys();
    }

    /// <summary>Win+number is only taken over when DockHub replaces the taskbar.</summary>
    private void UpdateWinNumberHotkeys()
    {
        var config = AppServices.Config;
        if (config.TaskbarMode == TaskbarMode.Replace && config.WinNumberHotkeys) _winNumbers?.Enable();
        else _winNumbers?.Disable();
    }

    private void ApplyTaskbarMode()
    {
        if (_shell is null) return;
        if (AppServices.Config.TaskbarMode == TaskbarMode.Replace)
            _shell.Taskbar.Hide();
        else
            _shell.Taskbar.Restore();
    }

    private void OnConfigChanged(object? sender, PropertyChangedEventArgs e)
    {
        var config = AppServices.Config;
        switch (e.PropertyName)
        {
            case nameof(AppConfig.Theme) or nameof(AppConfig.LiquidGlass) or nameof(AppConfig.ThemeTint) or nameof(AppConfig.ThemeAccent):
                ThemeManager.Apply(config.Theme);
                break;
            case nameof(AppConfig.AutoThemeByHours) or nameof(AppConfig.AutoThemeLightAt) or nameof(AppConfig.AutoThemeDarkAt):
                ThemeManager.RecheckAuto();
                break;
            case nameof(AppConfig.TaskbarMode):
                if (_revertingTaskbarMode) break;
                if (!ConfirmTaskbarModeRestart(config.TaskbarMode))
                {
                    // Cancelled: put the previous mode back without asking again.
                    _revertingTaskbarMode = true;
                    config.TaskbarMode = config.TaskbarMode == TaskbarMode.Replace ? TaskbarMode.ShowBoth : TaskbarMode.Replace;
                    _revertingTaskbarMode = false;
                    break;
                }
                // System tray is only taken over when replacing taskbar; reinitialize shell services.
                AppServices.ConfigService.SaveNow();
                RestartApplication();
                break;
            case nameof(AppConfig.StartWithWindows):
                StartupManager.Set(config.StartWithWindows);
                break;
            case nameof(AppConfig.ExplorerPinMenu):
                ExplorerPinMenu.Set(config.ExplorerPinMenu);
                break;
            case nameof(AppConfig.ShowVolumeIcon):
            case nameof(AppConfig.ShowNetworkIcon):
            case nameof(AppConfig.ShowBatteryIcon):
                TrayIconView.NotifySystemIconsChanged();
                foreach (var dock in DockWindow.All.ToList()) dock.ApplySettings();
                break;
            case nameof(AppConfig.Motion):
                ApplyMotionLevel();
                break;
            case nameof(AppConfig.TextScale):
                TextScale.Update();
                break;
            case nameof(AppConfig.StageManager):
                Dock.StageManager.Sync();
                break;
            case nameof(AppConfig.ControlCenterPinned):
            case nameof(AppConfig.ControlCenterShown):
            case nameof(AppConfig.ControlCenterTiles):
            case nameof(AppConfig.Automations):
            case nameof(AppConfig.FocusModeWithTimer):
            case nameof(AppConfig.FocusBlockedApps):
            case nameof(AppConfig.FocusBlockedSites):
            case nameof(AppConfig.FocusKeepNotifications):
            case nameof(AppConfig.FocusHideDock):
            case nameof(AppConfig.FocusSound):
            case nameof(AppConfig.FocusSoundVolume):
            case nameof(AppConfig.FocusSoundManual):
            case nameof(AppConfig.FocusWeeklyGoal):
            case nameof(AppConfig.ZoneLayouts):
                break;
            case nameof(AppConfig.Scenes):
                SceneService.RegisterShortcuts();
                break;
            case nameof(AppConfig.DragZonesOff):
                CustomDock.Shell.WindowManager.SyncDragZones();
        SceneService.RegisterShortcuts();
                break;
            case nameof(AppConfig.ScreenTime):
                AppServices.ScreenTime.Apply(AppServices.Config.ScreenTime);
                break;
            case nameof(AppConfig.NotchApi):
            case nameof(AppConfig.NotchApiPort):
                UpdateActivityApi();
                break;
            case nameof(AppConfig.NotchLyricsOff):
            case nameof(AppConfig.ThemeName):
                break;
            case nameof(AppConfig.NotchNoAppActivities):
                if (AppServices.Config.NotchNoAppActivities) ActivityHub.Clear();
                break;
            case nameof(AppConfig.ControlCenterLeft):
            case nameof(AppConfig.ControlCenterTop):
                break;
            case nameof(AppConfig.LiquidRefraction):
                foreach (var dock in DockWindow.All.ToList()) dock.ApplySettings();
                break;
            case nameof(AppConfig.AlignWidgetWidths):
                Controls.WidgetCard.AlignWidths = config.AlignWidgetWidths;
                foreach (var dock in DockWindow.All.ToList()) dock.ApplySettings();
                break;
            case nameof(AppConfig.RunningAppsAllDesktops):
                if (_shell is not null) _shell.RunningApps.IncludeAllDesktops = config.RunningAppsAllDesktops;
                break;

            case nameof(AppConfig.Language):
                if (ConfirmDialog.Show(L.T("Restart DockHub?"), L.T("The new language is used after a restart."), "", _settings,
                        new DialogButton("later", L.T("Later"), IsCancel: true),
                        new DialogButton("restart", L.T("Restart now"), DialogButtonKind.Primary)) == "restart")
                {
                    AppServices.ConfigService.SaveNow();
                    RestartApplication();
                }
                break;
            case nameof(AppConfig.CheckForUpdates):
                if (config.CheckForUpdates) AppServices.Updates.Start(); else AppServices.Updates.Stop();
                break;
            case nameof(AppConfig.IncludePrereleases):
                break;
            case nameof(AppConfig.Magnification):
                foreach (var dock in DockWindow.All.ToList()) dock.UpdateMagnifier();
                break;
            case nameof(AppConfig.DockSounds):
                break;
            case nameof(AppConfig.IconPack):
                Services.IconPackService.Reload();
                foreach (var dock in DockWindow.All.ToList()) dock.ApplySettings();
                break;
            case nameof(AppConfig.WinNumberHotkeys):
                UpdateWinNumberHotkeys();
                break;
            case nameof(AppConfig.Hotkeys):
                break;
            case nameof(AppConfig.PinnedTrayIcons):
                break;
            case nameof(AppConfig.SyncFolder):
                AppServices.Sync.Start();
                break;
            case nameof(AppConfig.MediaNotch):
                SyncMediaNotch();
                break;
            case nameof(AppConfig.VolumeIndicator):
                SyncSideIndicator();
                break;
            case nameof(AppConfig.HideWindowsVolumeOsd):
                if (!AppServices.Config.HideWindowsVolumeOsd) Native.VolumeOsd.Restore();
                break;
            case nameof(AppConfig.TopBar):
                // Replaced by a profile: follow the new switch and settings.
                WatchTopBar();
                SyncTopBar();
                foreach (var dock in DockWindow.All.ToList()) dock.ApplySettings();
                break;
            case nameof(AppConfig.ShowOnAllDisplays):
            case nameof(AppConfig.MonitorDevice):
                // Close a secondary dock on the new main display before the main dock moves there.
                SyncSecondaryDocks();
                foreach (var dock in DockWindow.All.ToList()) dock.ApplySettings();
                break;
            default:
                // Edge, size, shape and the rest reach each dock through its own surface (DockSurface.Changed).
                if (e.PropertyName is { } name && ConfigDockSurface.Properties.Contains(name)) break;
                foreach (var dock in DockWindow.All.ToList()) dock.ApplySettings();
                break;
        }
    }

    /// <summary>Maps the animation setting (or Windows' "Animation effects") to the level all animations use.</summary>
    private static void ApplyMotionLevel()
    {
        Controls.Motion.Level = AppServices.Config.Motion switch
        {
            MotionPreference.Full => Controls.MotionLevel.Full,
            MotionPreference.Reduced => Controls.MotionLevel.Reduced,
            MotionPreference.Off => Controls.MotionLevel.Off,
            _ => SystemParameters.ClientAreaAnimation ? Controls.MotionLevel.Full : Controls.MotionLevel.Reduced,
        };
    }

    private bool _revertingTaskbarMode;

    /// <summary>Switching the taskbar mode restarts DockHub; make sure that's what the user wants.</summary>
    private bool ConfirmTaskbarModeRestart(TaskbarMode newMode)
    {
        string message = newMode == TaskbarMode.Replace
            ? L.T("DockHub will restart and hide the Windows taskbar. It comes back whenever DockHub exits.")
            : L.T("DockHub will restart and show the Windows taskbar next to the dock.");
        return ConfirmDialog.Show(L.T("Restart DockHub?"), message, "", _settings,
            new DialogButton("cancel", L.T("Cancel"), IsCancel: true),
            new DialogButton("restart", L.T("Restart"), DialogButtonKind.Primary)) == "restart";
    }

    public const string InstallWidgetArgument = "--install-widget";

    // "Later" on the update card waits for the next start of DockHub; a newer release found meanwhile asks again.
    private string? _updateCardDismissed;

    /// <summary>
    /// A newer release: the card in the middle of the screen (unless a game or a presentation is full screen, or the
    /// user put this one off until the next start). The dock's Update button shows either way.
    /// </summary>
    private void OnUpdateAvailable(ReleaseInfo release)
    {
        if (_updateCardDismissed == release.Tag || UpdatePromptWindow.IsOpen) return;
        if (_shell?.Fullscreen.Any == true) return;
        UpdatePromptWindow.Show(release, () => _updateCardDismissed = release.Tag);
    }

    /// <summary>The installer starts the new version with this after an in-app update.</summary>
    public const string UpdatedArgument = "--updated";


    private static string? PinArgumentPath(string[] args) => ArgumentValue(args, ExplorerPinMenu.PinArgument);

    /// <summary>The value after <paramref name="name"/> on the command line ("--pin C:\app.exe").</summary>
    /// <summary>
    /// "DockHub.exe activity ...": hands the request to the running DockHub. Exit code 0 when it was handed over, 1 when
    /// the request is wrong (the reason goes to the console it was started from), 2 when DockHub isn't running.
    /// </summary>
    private static int SendActivity(string[] args)
    {
        AttachConsole(-1);
        try
        {
            var request = ActivityRequest.FromArguments(args);
            if (request.Problem() is { } problem) throw new FormatException(problem);
            if (!SingleInstance.IsRunning())
            {
                Console.Error.WriteLine("DockHub isn't running.");
                return 2;
            }
            if (!RequestQueue.Activities.EnqueueLine(request.ToJson().ToJsonString()) || !SingleInstance.SignalActivity())
            {
                Console.Error.WriteLine("Couldn't reach DockHub.");
                return 2;
            }
            return 0;
        }
        catch (FormatException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);

    private static string? ArgumentValue(string[] args, string name)
    {
        int index = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return index >= 0 && index + 1 < args.Length && !string.IsNullOrWhiteSpace(args[index + 1]) ? args[index + 1] : null;
    }

    /// <summary>Opens the widget gallery and asks before installing each .dockwidget package opened in File Explorer.</summary>
    private void ProcessWidgetPackages()
    {
        var packages = RequestQueue.WidgetPackages.Dequeue().Where(File.Exists).ToList();
        if (packages.Count == 0) return;
        ShowSettings("gallery");
        foreach (var package in packages)
            _settings?.InstallWidgetPackage(package);
    }

    /// <summary>Appends "pin" requests from Explorer to the end of pinned applications.</summary>
    private void ProcessPinRequests()
    {
        var requests = ExplorerPinMenu.Dequeue();
        if (requests.Count == 0) return;

        var service = AppServices.ConfigService;
        var pinnedKeys = AppServices.Config.Items
            .Where(i => i.Kind == DockItemKind.App)
            .Select(AppKeys.ForItem)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        int added = 0;
        foreach (var path in requests)
        {
            if (!File.Exists(path)) continue;
            var item = DockItem.App(path);
            if (!pinnedKeys.Add(AppKeys.ForItem(item))) continue; // already pinned
            service.AddItem(item, DockItemsIndex.EndOfApps());
            added++;
        }

        _dock?.Reveal();
        if (added == 0)
            _tray?.ShowBalloon(AppInfo.Name, "This application is already pinned.");
        Log.Info($"{added} application(s) pinned from Explorer.");
    }

    public void ShowSettings(string? page = null, string? itemId = null)
    {
        if (_settings is null)
        {
            _settings = new SettingsWindow();
            _settings.Closed += (_, _) => _settings = null;
            _settings.Show();
        }

        if (page is not null)
            _settings.NavigateTo(page, itemId);

        if (_settings.WindowState == WindowState.Minimized)
            _settings.WindowState = WindowState.Normal;
        _settings.Activate();
    }

    /// <param name="targetGroupId">Folder to add the picked apps to; null pins them to the dock.</param>
    public void ShowWelcome() => new WelcomeWindow().Show();

    public void ShowAppPicker(string? targetGroupId = null)
    {
        if (_appPicker is null)
        {
            _appPicker = new AppPickerWindow();
            _appPicker.Closed += (_, _) => _appPicker = null;
            _appPicker.Show();
        }
        _appPicker.SetTarget(targetGroupId);
        _appPicker.Activate();
    }

    public void RevealDock() => _dock?.Reveal();

    public void RestartApplication()
    {
        Log.Info("Restarting application.");
        Cleanup();
        _singleInstance?.Dispose();
        _singleInstance = null;
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false });
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to restart");
        }
        Shutdown();
    }

    /// <summary>The local notch API, while its setting is on.</summary>
    public ActivityApiServer ActivityApi { get; } = new();

    private void UpdateActivityApi()
    {
        var config = AppServices.Config;
        if (!config.NotchApi)
        {
            ActivityApi.Stop();
            return;
        }
        int port = config.NotchApiPort is >= 1024 and <= 65535 ? config.NotchApiPort.Value : ActivityApiServer.DefaultPort;
        if (ActivityApi.Running && ActivityApi.Port == port) return;
        ActivityApiServer.Token(); // made before the first app asks for it
        ActivityApi.Start(port);
    }

    public void ExitApplication()
    {
        Cleanup();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ActivityApi.Stop();
        AppServices.ScreenTime.Save();
        CustomDock.Plugins.PluginHost.StopAll();
        Cleanup();
        base.OnExit(e);
    }

    private void Cleanup()
    {
        if (_cleanedUp) return;
        _cleanedUp = true;
        if (!_running)
        {
            // Second instance / --exit / --restore-taskbar: nothing to clean up.
            _singleInstance?.Dispose();
            return;
        }

        SafeRestoreTaskbar();
        FocusSounds.StopNow();
        FocusStats.Save();
        CrashRecovery.End();
        _idleMemory?.Stop();
        PerfMonitor.Stop();
        try
        {
            _settings?.Close();
            _appPicker?.Close();
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            foreach (var dock in _secondaryDocks.Values) dock.CloseDock();
            _secondaryDocks.Clear();
            _mediaNotch?.CloseNotch();
            _mediaNotch = null;
            _sideIndicator?.CloseIndicator();
            _sideIndicator = null;
            _topBar?.CloseDock();
            _topBar = null;
            DesktopWidgets.Stop();
            Dock.StageManager.Stop();
            _dock?.CloseDock();
            AppServices.ConfigService.SaveNow();
            // A change not shared yet (sync writes two seconds after a change) is shared before DockHub goes.
            if (AppServices.SyncStarted) AppServices.Sync.Flush();
            if (_shell?.Tray is { } shellTray && _trayIconsChangedHandler is not null)
            {
                shellTray.TrayIcons.CollectionChanged -= _trayIconsChangedHandler;
                _trayIconsChangedHandler = null;
            }
            _shell?.Dispose();
            _winNumbers?.Dispose();
            _hotkeys?.Dispose();
            CustomDock.Shell.WindowManager.Stop();
            AppServices.DisposeServices();
            NotificationService.Cleanup();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error during shutdown");
        }

        _tray?.Dispose();
        _singleInstance?.Dispose();
        Log.Info("DockHub shut down.");
    }
}
