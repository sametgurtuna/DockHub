using DockHub.Core.Automations;
using DockHub.Core.Diagnostics;
using DockHub.Core.Input;
using DockHub.Core.Settings;
using DockHub.Platform;
using Microsoft.UI.Dispatching;
using K = DockHub.Core.Automations.AutomationKinds;

namespace DockHub.Automations;

/// <summary>
/// Runs 1.x's automations: gathers what the rules look at, checks them when it changes and each minute, does their
/// actions and undoes them when a lasting trigger ends. Made only when there is a rule. UI thread.
/// </summary>
internal sealed class AutomationRunner
{
    private readonly AppHost _host;
    private readonly AutomationEngine _engine = new();
    private readonly Dictionary<string, List<Action>> _undo = [];
    private readonly HashSet<string> _pressed = [];
    private readonly DispatcherQueueTimer _minute;
    private IReadOnlyList<string> _devices = Array.Empty<string>();
    private bool _devicesKnown, _devicesBusy, _queued, _watching, _startup = true;

    public AutomationRunner(AppHost host)
    {
        _host = host;
        _minute = host.Ui.CreateTimer();
        _minute.IsRepeating = false;
        _minute.Tick += (_, _) =>
        {
            NextMinute();
            RefreshDevices();
            Queue();
        };
    }

    private IEnumerable<AutomationRule> Active => _host.Shared.Automations.Where(r => !r.Disabled);

    /// <summary>When each rule last ran, since DockHub started.</summary>
    public Dictionary<string, DateTime> LastRun { get; } = [];

    public event Action? Ran;

    /// <summary>The rules changed (and at the start): watch what they need, or nothing.</summary>
    public void Sync()
    {
        bool any = _host.Shared.Automations.Count > 0;
        if (any && !_watching)
        {
            _host.Dock.RunningChanged += Queue;
            _host.Dock.DisplaysChanged += Queue;
            _host.Focus.Changed += Queue;
            NextMinute();
        }
        else if (!any && _watching)
        {
            _host.Dock.RunningChanged -= Queue;
            _host.Dock.DisplaysChanged -= Queue;
            _host.Focus.Changed -= Queue;
            _minute.Stop();
        }
        _watching = any;
        if (Uses(K.DeviceOn, K.DeviceOff)) RefreshDevices();
        else _devicesKnown = false;
        Queue();
    }

    /// <summary>A moment after the next minute begins, so "at 08:30" is seen in its minute.</summary>
    private void NextMinute()
    {
        var now = DateTime.Now;
        _minute.Interval = TimeSpan.FromMilliseconds(60_000 - (now.Second * 1000 + now.Millisecond) + 200);
        _minute.Start();
    }

    private bool Uses(params string[] kinds) =>
        Active.Any(r => kinds.Contains(r.Trigger.Kind) || r.Conditions?.Any(c => kinds.Contains(c.Kind)) == true);

    /// <summary>The rules' shortcuts, for the dock to register.</summary>
    public IEnumerable<(string Name, Hotkey Hotkey, Action Run)> Shortcuts()
    {
        foreach (var rule in Active)
        {
            if (rule.Trigger.Kind != K.Shortcut || Hotkey.Parse(rule.Trigger.Text) is not { } hotkey) continue;
            string id = rule.Id;
            yield return ("automation " + rule.Name, hotkey, () => Press(id));
        }
    }

    /// <summary>A rule's shortcut was pressed: checked once with it held, then let go.</summary>
    public void Press(string id)
    {
        _pressed.Add(id);
        Check();
        _pressed.Clear();
        Check();
    }

    /// <summary>Something changed: checked a moment later, once for a burst of changes.</summary>
    public void Queue()
    {
        if (_queued || !_watching && _undo.Count == 0) return;
        _queued = true;
        _host.Ui.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _queued = false;
            Check();
        });
    }

    /// <summary>Does a rule's actions now, to try them; nothing is undone later.</summary>
    public Task RunNowAsync(AutomationRule rule) => DoAsync(rule, keepUndo: false);

    /// <summary>Undoes what a rule did and forgets it, before it is changed or removed.</summary>
    public void Reset(string id)
    {
        Undo(id);
        _engine.Forget(id);
    }

    private void Check()
    {
        // Until the devices are known, "connected" can't be told from "not connected".
        if (Uses(K.DeviceOn, K.DeviceOff) && !_devicesKnown) return;
        AutomationSignals signals;
        try
        {
            signals = Signals();
        }
        catch (Exception e)
        {
            Log.Error("automation signals", e);
            return;
        }
        _startup = false;
        foreach (var (rule, step) in _engine.Check(_host.Shared.Automations, signals))
        {
            if (step == AutomationStep.Start) _ = DoAsync(rule, rule.UndoWhenOver && K.Lasts(rule.Trigger.Kind));
            else Undo(rule.Id);
        }
    }

    private AutomationSignals Signals()
    {
        var power = Platform.Power.Read();
        return new AutomationSignals
        {
            Now = DateTime.Now,
            Apps = _host.Dock.RunningApps.SelectMany(a => a.Windows).Select(w => w.Exe).OfType<string>().Select(AppRules.NormalizeApp).ToHashSet(),
            Devices = _devices,
            Wifi = Uses(K.WifiOn, K.WifiOff) ? Radios.WifiName() : null,
            Battery = power.BatteryPercent,
            HasBattery = power.BatteryPercent is not null,
            Charging = !power.OnBattery,
            Displays = Displays.All().Count,
            Focus = _host.Focus.Active || _host.Focus.TimerRuns,
            Shortcuts = _pressed.ToHashSet(),
            Startup = _startup,
        };
    }

    /// <summary>Connected Bluetooth devices and sound outputs, read in the background only while a rule asks.</summary>
    private async void RefreshDevices()
    {
        if (_devicesBusy || !Uses(K.DeviceOn, K.DeviceOff)) return;
        _devicesBusy = true;
        try
        {
            var names = (await PairedDevices.ListAsync()).Where(d => d.Connected).Select(d => d.Name).ToList();
            names.AddRange((await AudioOutputs.ListAsync()).Select(o => o.Name));
            bool changed = !_devicesKnown || !names.SequenceEqual(_devices);
            _devices = names;
            _devicesKnown = true;
            if (changed) Queue();
        }
        catch (Exception e)
        {
            Log.Warn("automation devices: " + e.Message);
        }
        finally
        {
            _devicesBusy = false;
        }
    }

    private async Task DoAsync(AutomationRule rule, bool keepUndo)
    {
        Log.Info("automation: " + rule.Name);
        var undo = new List<Action>();
        if (keepUndo)
        {
            Undo(rule.Id);
            _undo[rule.Id] = undo;
        }
        foreach (var action in rule.Actions)
        {
            try
            {
                if (await RunAsync(_host, action) is not { } back) continue;
                // It ended while this ran: undone at once.
                if (keepUndo && !(_undo.TryGetValue(rule.Id, out var mine) && ReferenceEquals(mine, undo))) back();
                else undo.Add(back);
            }
            catch (Exception e)
            {
                Log.Error($"automation action {action.Kind}", e);
            }
        }
        LastRun[rule.Id] = DateTime.Now;
        Ran?.Invoke();
    }

    private void Undo(string id)
    {
        if (!_undo.Remove(id, out var undo)) return;
        for (int i = undo.Count - 1; i >= 0; i--)
        {
            try { undo[i](); }
            catch (Exception e) { Log.Error("undoing an automation", e); }
        }
    }

    /// <summary>
    /// The workspace a "profile" action names: a workspace's id, or a 1.x profile whose name a workspace has. 2.0 has
    /// workspaces where 1.x had profiles, and a rule made in 1.x goes on working once a workspace has that name.
    /// </summary>
    public static Workspace? WorkspaceOf(AppHost host, string? id)
    {
        if (id is null) return null;
        if (host.V2.Workspaces.FirstOrDefault(w => w.Id == id) is { } workspace) return workspace;
        string? name = (host.Shared.Root["profiles"] as System.Text.Json.Nodes.JsonArray)?.OfType<System.Text.Json.Nodes.JsonObject>()
            .FirstOrDefault(p => p.GetString("id") == id)?.GetString("name");
        return name is null ? null : host.V2.Workspaces.FirstOrDefault(w => string.Equals(w.Name, name, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>Does one action; returns how to undo it, or null for one that can't be undone or changed nothing.</summary>
    public static async Task<Action?> RunAsync(AppHost host, AutomationAction action)
    {
        switch (action.Kind)
        {
            case K.Profile:
            {
                if (WorkspaceOf(host, action.Text) is not { } target)
                {
                    Log.Warn("automation: no workspace for profile " + action.Text);
                    return null;
                }
                string? before = host.V2.ActiveWorkspace;
                if (before == target.Id || !host.Workspaces.Switch(target.Id) || before is null) return null;
                // Back only if nothing else switched since.
                return () =>
                {
                    if (host.V2.ActiveWorkspace == target.Id) host.Workspaces.Switch(before);
                };
            }
            case K.OpenApp when !string.IsNullOrWhiteSpace(action.Text):
                ShellLaunch.Start(action.Text.Trim(), action.Detail);
                return null;
            case K.OpenLink when AutomationLogic.IsAllowedLink(action.Text):
                ShellLaunch.Start(action.Text!.Trim());
                return null;
            case K.Volume when action.Number is { } volume && Volume.Level is { } level:
                Volume.Set(Math.Clamp(volume, 0, 100) / 100f);
                return () => Volume.Set(level);
            case K.Mute when Volume.Level is not null:
            {
                bool before = Volume.Muted;
                Volume.SetMuted(action.Number != 0);
                return () => Volume.SetMuted(before);
            }
            case K.SoundOutput when !string.IsNullOrWhiteSpace(action.Text):
            {
                var outputs = await AudioOutputs.ListAsync();
                var target = outputs.FirstOrDefault(o => o.Name.Contains(action.Text.Trim(), StringComparison.OrdinalIgnoreCase));
                var before = outputs.FirstOrDefault(o => o.Default);
                if (target is null || target.Default || !AudioOutputs.SetDefault(target.Id) || before is null) return null;
                return () => AudioOutputs.SetDefault(before.Id);
            }
            case K.PowerMode when Enum.TryParse<PowerMode>(action.Text, out var mode):
            {
                var before = PowerModes.Current();
                if (before == mode || !PowerModes.TrySet(mode) || before is not { } was) return null;
                return () => PowerModes.TrySet(was);
            }
            case K.Theme:
            {
                bool before = host.Dock.IsDark, dark = action.Number != 0;
                if (before == dark) return null;
                Assistant.AssistantToolRunner.SetDark(host, dark);
                return () => Assistant.AssistantToolRunner.SetDark(host, before);
            }
            case K.StageManager:
            {
                bool before = host.Shared.StageManager;
                host.Shared.StageManager = action.Number != 0;
                return () => host.Shared.StageManager = before;
            }
            case K.Focus:
            {
                int minutes = action.Number ?? -1;
                if (minutes == 0)
                {
                    host.Focus.End();
                    return null;
                }
                if (host.Focus.Manual) return null;
                host.Focus.Begin(minutes > 0 ? TimeSpan.FromMinutes(minutes) : null);
                return host.Focus.End;
            }
            case K.Alert when !string.IsNullOrWhiteSpace(action.Text):
                host.Notch?.ShowMessage("\uE7E7", action.Text.Trim(), action.Detail?.Trim() ?? "");
                return null;
            default:
                return null;
        }
    }
}
