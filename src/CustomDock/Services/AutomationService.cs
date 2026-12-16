using System.Diagnostics;
using System.Windows.Threading;
using CustomDock.Core;
using CustomDock.Dock;
using Windows.Networking.Connectivity;

namespace CustomDock.Services;

/// <summary>
/// Runs the automations: gathers what the rules look at (apps, devices, Wi-Fi, battery, displays, focus), checks them
/// when any of it changes and every minute, does the actions and undoes them when a lasting trigger ends.
/// </summary>
public sealed class AutomationService
{
    private readonly AutomationEngine _engine = new();
    private readonly Dictionary<string, List<Action>> _undo = new();
    private readonly HashSet<string> _pressed = new();
    private Func<IReadOnlySet<string>>? _apps;
    private Dispatcher? _dispatcher;
    private bool _checkQueued, _started, _startup = true;
    private IReadOnlyList<string> _bluetooth = Array.Empty<string>();
    private bool _bluetoothBusy;

    private static AppConfig Config => AppServices.Config;

    private static IEnumerable<AutomationRule> Rules => Config.Automations ?? Enumerable.Empty<AutomationRule>();

    /// <summary>A rule just ran (rule name), for the settings page's "last ran" line.</summary>
    public event Action<AutomationRule>? Ran;

    /// <summary>When each rule last ran in this session.</summary>
    public Dictionary<string, DateTime> LastRun { get; } = new();

    /// <summary>Starts watching (once the shell runs). <paramref name="apps"/> gives the apps with windows open.</summary>
    public void Start(Func<IReadOnlySet<string>> apps)
    {
        if (_started) return;
        _started = true;
        _apps = apps;
        _dispatcher = Dispatcher.CurrentDispatcher;

        var rules = Config.Automations?.ToList() ?? new List<AutomationRule>();
        if (AutomationLogic.MigrateProfiles(Config.Profiles, rules))
        {
            Log.Info("Moved the profile rules into automations");
            Config.Automations = rules;
        }

        AppServices.Clock.MinuteTick += (_, _) => { RefreshBluetooth(); Queue(); };
        FocusSessions.Changed += Queue;
        FocusMode.Changed += Queue;
        AppServices.NetworkStatus.Changed += (_, _) => Queue();
        AppServices.Audio.DevicesChanged += (_, _) => { RefreshBluetooth(); Queue(); };
        Config.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppConfig.Automations)) RulesChanged();
        };
        RulesChanged();
    }

    /// <summary>Called by the shell when apps open or close and when displays change.</summary>
    public void Queue()
    {
        if (!_started || _checkQueued || _dispatcher is null) return;
        _checkQueued = true;
        // Background priority: a dock rebuild that reports a timer off and on again is over before the check.
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _checkQueued = false;
            Check();
        });
    }

    private void RulesChanged()
    {
        if (Rules.Any(r => !r.Disabled && Uses(r, AutomationKinds.BatteryBelow, AutomationKinds.PluggedIn, AutomationKinds.OnBattery)))
        {
            AppServices.PowerMode.EnsureStarted();
            AppServices.PowerMode.Changed -= Queue;
            AppServices.PowerMode.Changed += Queue;
        }
        RefreshBluetooth();
        RegisterShortcuts();
        Queue();
    }

    private static bool Uses(AutomationRule rule, params string[] kinds)
        => kinds.Contains(rule.Trigger.Kind) || rule.Conditions?.Any(c => kinds.Contains(c.Kind)) == true;

    private void RegisterShortcuts()
    {
        if (((App)System.Windows.Application.Current).Hotkeys is not { } hotkeys) return;
        var extra = new List<(string, HotkeyGesture, Action)>();
        foreach (var rule in Rules)
        {
            if (rule.Disabled || rule.Trigger.Kind != AutomationKinds.Shortcut || HotkeyGesture.Parse(rule.Trigger.Text) is not { } gesture) continue;
            var id = rule.Id;
            extra.Add((id, gesture, () => Press(id)));
        }
        hotkeys.SetExtra("automations", extra);
    }

    /// <summary>The shortcut of a rule was pressed: check once with it held, then let it go.</summary>
    private void Press(string ruleId)
    {
        _pressed.Add(ruleId);
        Check();
        _pressed.Clear();
        Check();
    }

    /// <summary>Runs a rule's actions now (the settings page's "Run now"); nothing is undone later.</summary>
    public void RunNow(AutomationRule rule) => Do(rule, keepUndo: false);

    /// <summary>Undoes what a rule did and forgets it, before the rule is changed or deleted.</summary>
    public void Reset(string ruleId)
    {
        Undo(ruleId);
        _engine.Forget(ruleId);
    }

    private void Check()
    {
        if (_apps is null) return;
        AutomationSignals signals;
        try
        {
            signals = Signals();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Automation signals failed");
            return;
        }
        _startup = false;

        foreach (var (rule, step) in _engine.Check(Rules.ToList(), signals))
        {
            if (step == AutomationStep.Start) Do(rule, keepUndo: rule.UndoWhenOver && AutomationKinds.Lasts(rule.Trigger.Kind));
            else Undo(rule.Id);
        }
    }

    private AutomationSignals Signals()
    {
        bool battery = Rules.Any(r => !r.Disabled && Uses(r, AutomationKinds.BatteryBelow, AutomationKinds.PluggedIn, AutomationKinds.OnBattery));
        var power = battery ? AppServices.PowerMode : null;
        return new AutomationSignals
        {
            Now = DateTime.Now,
            Apps = _apps!(),
            Devices = Devices(),
            Wifi = Rules.Any(r => !r.Disabled && Uses(r, AutomationKinds.WifiOn, AutomationKinds.WifiOff)) ? CurrentWifi() : null,
            Battery = power?.BatteryPercent,
            HasBattery = power?.HasBattery == true,
            Charging = power is { OnBattery: false },
            Displays = Native.MonitorHelper.GetAll().Count(),
            Focus = FocusMode.Active || FocusSessions.Active,
            Shortcuts = new HashSet<string>(_pressed),
            Startup = _startup,
        };
    }

    private IReadOnlyList<string> Devices()
    {
        if (!Rules.Any(r => !r.Disabled && Uses(r, AutomationKinds.DeviceOn, AutomationKinds.DeviceOff))) return Array.Empty<string>();
        var names = new List<string>(_bluetooth);
        try
        {
            names.AddRange(AppServices.Audio.Devices.Select(d => d.Name));
        }
        catch
        {
            // Audio is unavailable: Bluetooth names only.
        }
        return names;
    }

    /// <summary>Connected Bluetooth devices, read in the background (only while a rule looks at devices).</summary>
    private async void RefreshBluetooth()
    {
        if (_bluetoothBusy || !Rules.Any(r => !r.Disabled && Uses(r, AutomationKinds.DeviceOn, AutomationKinds.DeviceOff))) return;
        _bluetoothBusy = true;
        try
        {
            var devices = await AppServices.BluetoothDevices.PairedAsync();
            var connected = devices.Where(d => d.Connected).Select(d => d.Name).ToList();
            if (!connected.SequenceEqual(_bluetooth))
            {
                _bluetooth = connected;
                Queue();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Automation: couldn't read Bluetooth devices: {ex.Message}");
        }
        finally
        {
            _bluetoothBusy = false;
        }
    }

    private static string? CurrentWifi()
    {
        try
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            return profile is { IsWlanConnectionProfile: true } ? profile.WlanConnectionProfileDetails?.GetConnectedSsid() : null;
        }
        catch
        {
            return null;
        }
    }

    private void Do(AutomationRule rule, bool keepUndo)
    {
        Log.Info($"Automation: {rule.Name}");
        var undo = new List<Action>();
        foreach (var action in rule.Actions)
        {
            try
            {
                if (Run(action) is { } back) undo.Add(back);
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Automation action {action.Kind} failed");
            }
        }
        if (keepUndo)
        {
            Undo(rule.Id);
            _undo[rule.Id] = undo;
        }
        LastRun[rule.Id] = DateTime.Now;
        Ran?.Invoke(rule);
    }

    private void Undo(string ruleId)
    {
        if (!_undo.Remove(ruleId, out var undo)) return;
        for (int i = undo.Count - 1; i >= 0; i--)
        {
            try { undo[i](); }
            catch (Exception ex) { Log.Error(ex, "Undoing an automation failed"); }
        }
    }

    /// <summary>Does one action; returns how to undo it, or null for actions that can't be undone (also the assistant's tools).</summary>
    public static Action? Run(AutomationAction action)
    {
        switch (action.Kind)
        {
            case AutomationKinds.Profile when action.Text is { } id:
            {
                var before = Config.ActiveProfileId;
                if (!AppServices.Profiles.SwitchAutomatically(id) || before is null) return null;
                // Back only if nothing else switched since.
                return () => { if (Config.ActiveProfileId == id) AppServices.Profiles.SwitchAutomatically(before); };
            }
            case AutomationKinds.OpenApp when !string.IsNullOrWhiteSpace(action.Text):
                AppLauncher.Launch(action.Text.Trim(), action.Detail);
                return null;
            case AutomationKinds.OpenLink when AutomationLogic.IsAllowedLink(action.Text):
                Process.Start(new ProcessStartInfo(action.Text!.Trim()) { UseShellExecute = true });
                return null;
            case AutomationKinds.Volume when action.Number is { } volume:
            {
                var audio = AppServices.Audio;
                int before = audio.VolumePercent;
                audio.VolumePercent = Math.Clamp(volume, 0, 100);
                return () => audio.VolumePercent = before;
            }
            case AutomationKinds.Mute:
            {
                var audio = AppServices.Audio;
                bool before = audio.IsMuted;
                audio.IsMuted = action.Number != 0;
                return () => audio.IsMuted = before;
            }
            case AutomationKinds.SoundOutput when !string.IsNullOrWhiteSpace(action.Text):
            {
                var audio = AppServices.Audio;
                var target = audio.Devices.FirstOrDefault(d => d.Name.Contains(action.Text.Trim(), StringComparison.OrdinalIgnoreCase));
                var before = audio.DefaultDevice?.Id;
                if (target is null || target.Id == before) return null;
                audio.SetDefaultDevice(target.Id);
                return before is null ? null : () => audio.SetDefaultDevice(before);
            }
            case AutomationKinds.PowerMode when Enum.TryParse<PowerMode>(action.Text, out var mode):
            {
                var power = AppServices.PowerMode;
                power.EnsureStarted();
                var before = power.Mode;
                if (!power.TrySet(mode) || before is not { } was || was == mode) return null;
                return () => power.TrySet(was);
            }
            case AutomationKinds.Theme:
            {
                bool before = ThemeManager.IsDark, dark = action.Number != 0;
                if (before == dark) return null;
                ControlCenterWindow.SetDarkMode(dark);
                return () => ControlCenterWindow.SetDarkMode(before);
            }
            case AutomationKinds.StageManager:
            {
                bool before = Config.StageManager;
                Config.StageManager = action.Number != 0;
                return () => Config.StageManager = before;
            }
            case AutomationKinds.Focus:
            {
                int minutes = action.Number ?? -1;
                if (minutes == 0)
                {
                    FocusMode.End();
                    return null;
                }
                if (FocusMode.Manual) return null;
                FocusMode.Begin(minutes > 0 ? TimeSpan.FromMinutes(minutes) : null);
                return FocusMode.End;
            }
            case AutomationKinds.Alert when !string.IsNullOrWhiteSpace(action.Text):
                LiveActivities.Raise(new LiveAlert("", action.Text.Trim(), action.Detail?.Trim() ?? "", TimeSpan.FromSeconds(8), Array.Empty<LiveAction>()));
                return null;
            default:
                return null;
        }
    }
}
