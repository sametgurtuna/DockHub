using System.Globalization;
using System.Text.Json.Serialization;

namespace CustomDock.Core;

/// <summary>
/// "When this happens, if these hold, do that": one trigger, any number of conditions, one or more actions. With
/// <see cref="UndoWhenOver"/> the actions are undone when the trigger stops holding (a profile while a game runs).
/// </summary>
public sealed class AutomationRule
{
    public string Id { get; set; } = DockItem.NewId();

    public string Name { get; set; } = "";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Disabled { get; set; }

    public AutomationState Trigger { get; set; } = new();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AutomationState>? Conditions { get; set; }

    public List<AutomationAction> Actions { get; set; } = new();

    /// <summary>Undo the actions that can be undone when the trigger ends (only for triggers that last).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UndoWhenOver { get; set; }

    /// <summary>Set on rules made from a 1.2 profile rule, so they aren't made twice.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FromProfile { get; set; }
}

/// <summary>Something that holds or doesn't: used as a trigger (when it starts holding) and as a condition.</summary>
public sealed class AutomationState
{
    public string Kind { get; set; } = AutomationKinds.AppOpen;

    /// <summary>An app, a device, a Wi-Fi name, a time ("HH:mm") or a shortcut, depending on the kind.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Text { get; set; }

    /// <summary>The end of an hours range ("HH:mm").</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? To { get; set; }

    /// <summary>A battery level or a number of displays.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Number { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool WeekdaysOnly { get; set; }

    public AutomationState Clone() => (AutomationState)MemberwiseClone();
}

public sealed class AutomationAction
{
    public string Kind { get; set; } = AutomationKinds.OpenApp;

    /// <summary>A profile id, a path, a link, a device name, a power mode or an alert title, depending on the kind.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Text { get; set; }

    /// <summary>A second line (an alert's detail, an app's arguments).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Detail { get; set; }

    /// <summary>A volume (0 to 100), 1/0 for on/off actions, or focus minutes (0 ends focus, -1 until turned off).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Number { get; set; }

    public AutomationAction Clone() => (AutomationAction)MemberwiseClone();
}

public static class AutomationKinds
{
    // States (triggers and conditions).
    public const string Startup = "startup";
    public const string At = "at";
    public const string Hours = "hours";
    public const string AppOpen = "appOpen";
    public const string AppClosed = "appClosed";
    public const string DeviceOn = "deviceOn";
    public const string DeviceOff = "deviceOff";
    public const string WifiOn = "wifiOn";
    public const string WifiOff = "wifiOff";
    public const string BatteryBelow = "batteryBelow";
    public const string PluggedIn = "pluggedIn";
    public const string OnBattery = "onBattery";
    public const string Displays = "displays";
    public const string FocusOn = "focusOn";
    public const string FocusOff = "focusOff";
    public const string Shortcut = "shortcut";

    /// <summary>Trigger kinds, in the order the editor lists them.</summary>
    public static IReadOnlyList<string> Triggers { get; } = new[]
    {
        AppOpen, AppClosed, At, Hours, DeviceOn, DeviceOff, WifiOn, WifiOff, BatteryBelow, PluggedIn, OnBattery,
        Displays, FocusOn, FocusOff, Shortcut, Startup,
    };

    /// <summary>Kinds that can be a condition: those that describe a lasting state.</summary>
    public static IReadOnlyList<string> Conditions { get; } = new[]
    {
        Hours, AppOpen, AppClosed, DeviceOn, DeviceOff, WifiOn, WifiOff, BatteryBelow, PluggedIn, OnBattery, Displays, FocusOn, FocusOff,
    };

    /// <summary>Triggers that last, so their actions can be undone when they end.</summary>
    public static bool Lasts(string kind) => kind is not (At or Shortcut or Startup);

    // Actions.
    public const string Profile = "profile";
    public const string OpenApp = "openApp";
    public const string OpenLink = "openLink";
    public const string Volume = "volume";
    public const string Mute = "mute";
    public const string SoundOutput = "soundOutput";
    public const string PowerMode = "powerMode";
    public const string Theme = "theme";
    public const string StageManager = "stageManager";
    public const string Alert = "alert";
    public const string Focus = "focus";

    public static IReadOnlyList<string> Actions { get; } = new[]
    {
        Profile, Focus, OpenApp, OpenLink, Volume, Mute, SoundOutput, PowerMode, Theme, StageManager, Alert,
    };
}

/// <summary>What the rules are checked against, read fresh each time something changes and every minute.</summary>
public sealed record AutomationSignals
{
    public DateTime Now { get; init; } = DateTime.Now;

    /// <summary>Normalized executable names with a window open ("steam").</summary>
    public IReadOnlySet<string> Apps { get; init; } = new HashSet<string>();

    /// <summary>Names of connected devices (Bluetooth, audio outputs).</summary>
    public IReadOnlyList<string> Devices { get; init; } = Array.Empty<string>();

    /// <summary>The Wi-Fi network this PC is on, or null.</summary>
    public string? Wifi { get; init; }

    public int? Battery { get; init; }

    public bool HasBattery { get; init; }

    public bool Charging { get; init; }

    public int Displays { get; init; } = 1;

    public bool Focus { get; init; }

    /// <summary>Rules whose shortcut was just pressed.</summary>
    public IReadOnlySet<string> Shortcuts { get; init; } = new HashSet<string>();

    /// <summary>True for the first check after DockHub starts.</summary>
    public bool Startup { get; init; }
}

/// <summary>Pure rule logic: what holds, and which rules start or end. The service runs the actions.</summary>
public static class AutomationLogic
{
    public static bool Holds(AutomationState state, AutomationSignals s, string? ruleId = null)
    {
        switch (state.Kind)
        {
            case AutomationKinds.Startup:
                return s.Startup;
            case AutomationKinds.At:
                return ProfileRules.TryParseTime(state.Text, out var at)
                       && DayAllowed(state, s.Now.DayOfWeek)
                       && s.Now.Hour == at.Hours && s.Now.Minute == at.Minutes;
            case AutomationKinds.Hours:
                return InHours(state, s.Now);
            case AutomationKinds.AppOpen:
                return !string.IsNullOrWhiteSpace(state.Text) && s.Apps.Contains(ProfileRules.NormalizeApp(state.Text));
            case AutomationKinds.AppClosed:
                return !string.IsNullOrWhiteSpace(state.Text) && !s.Apps.Contains(ProfileRules.NormalizeApp(state.Text));
            case AutomationKinds.DeviceOn:
                return HasDevice(state.Text, s);
            case AutomationKinds.DeviceOff:
                return !HasDevice(state.Text, s);
            case AutomationKinds.WifiOn:
                return OnWifi(state.Text, s);
            case AutomationKinds.WifiOff:
                return !OnWifi(state.Text, s);
            case AutomationKinds.BatteryBelow:
                return s.HasBattery && !s.Charging && s.Battery is { } level && level <= (state.Number ?? 20);
            case AutomationKinds.PluggedIn:
                return s.HasBattery && s.Charging;
            case AutomationKinds.OnBattery:
                return s.HasBattery && !s.Charging;
            case AutomationKinds.Displays:
                return s.Displays == (state.Number ?? 1);
            case AutomationKinds.FocusOn:
                return s.Focus;
            case AutomationKinds.FocusOff:
                return !s.Focus;
            case AutomationKinds.Shortcut:
                return ruleId is not null && s.Shortcuts.Contains(ruleId);
            default:
                return false;
        }
    }

    public static bool ConditionsHold(AutomationRule rule, AutomationSignals s)
        => rule.Conditions is not { Count: > 0 } conditions || conditions.All(c => Holds(c, s));

    private static bool DayAllowed(AutomationState state, DayOfWeek day)
        => !state.WeekdaysOnly || day is not (DayOfWeek.Saturday or DayOfWeek.Sunday);

    /// <summary>Inside "from Text to To"; a range passing midnight belongs to the day it started.</summary>
    public static bool InHours(AutomationState state, DateTime now)
    {
        if (!ProfileRules.TryParseTime(state.Text, out var from) || !ProfileRules.TryParseTime(state.To, out var to) || from == to) return false;
        var day = now.TimeOfDay >= from || from < to ? now.DayOfWeek : now.AddDays(-1).DayOfWeek;
        if (!DayAllowed(state, day)) return false;
        var t = now.TimeOfDay;
        return from < to ? t >= from && t < to : t >= from || t < to;
    }

    private static bool HasDevice(string? name, AutomationSignals s)
        => !string.IsNullOrWhiteSpace(name) && s.Devices.Any(d => d.Contains(name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>On the named network, or on any Wi-Fi when no name is given.</summary>
    private static bool OnWifi(string? name, AutomationSignals s)
        => s.Wifi is { } wifi && (string.IsNullOrWhiteSpace(name) || string.Equals(wifi, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The 1.2 profile rules as automations: one while an app runs, one for hours, one for displays.</summary>
    public static List<AutomationRule> FromProfile(DockProfile profile)
    {
        var rules = new List<AutomationRule>();
        AutomationAction Switch() => new() { Kind = AutomationKinds.Profile, Text = profile.Id };
        if (!string.IsNullOrWhiteSpace(profile.AutoApp))
            rules.Add(new AutomationRule
            {
                Name = $"{profile.Name}: {profile.AutoApp}",
                Trigger = new AutomationState { Kind = AutomationKinds.AppOpen, Text = ProfileRules.NormalizeApp(profile.AutoApp) },
                Actions = { Switch() },
                UndoWhenOver = true,
                FromProfile = profile.Id,
            });
        if (profile.HasTimeRule)
            rules.Add(new AutomationRule
            {
                Name = $"{profile.Name}: {profile.AutoTimeFrom}-{profile.AutoTimeTo}",
                Trigger = new AutomationState { Kind = AutomationKinds.Hours, Text = profile.AutoTimeFrom, To = profile.AutoTimeTo, WeekdaysOnly = profile.AutoWeekdaysOnly },
                Actions = { Switch() },
                UndoWhenOver = true,
                FromProfile = profile.Id,
            });
        if (profile.AutoDisplayCount is { } displays)
            rules.Add(new AutomationRule
            {
                Name = $"{profile.Name}: {displays}",
                Trigger = new AutomationState { Kind = AutomationKinds.Displays, Number = displays },
                Actions = { Switch() },
                FromProfile = profile.Id,
            });
        return rules;
    }

    /// <summary>Moves every profile's rules into <paramref name="rules"/> and clears them on the profile. True if anything moved.</summary>
    public static bool MigrateProfiles(IEnumerable<DockProfile> profiles, List<AutomationRule> rules)
    {
        bool moved = false;
        foreach (var profile in profiles)
        {
            var made = FromProfile(profile);
            if (made.Count == 0) continue;
            rules.AddRange(made);
            profile.AutoApp = null;
            profile.AutoTimeFrom = null;
            profile.AutoTimeTo = null;
            profile.AutoWeekdaysOnly = false;
            profile.AutoDisplayCount = null;
            moved = true;
        }
        return moved;
    }

    /// <summary>A problem with the rule that keeps it from running, or null.</summary>
    public static string? Problem(AutomationRule rule)
    {
        if (rule.Actions.Count == 0) return "Add something to do.";
        var t = rule.Trigger;
        switch (t.Kind)
        {
            case AutomationKinds.At when !ProfileRules.TryParseTime(t.Text, out _):
                return "Enter a time such as 08:30.";
            case AutomationKinds.Hours when !ProfileRules.TryParseTime(t.Text, out _) || !ProfileRules.TryParseTime(t.To, out _):
                return "Enter both times, such as 09:00 and 17:30.";
            case AutomationKinds.AppOpen or AutomationKinds.AppClosed or AutomationKinds.DeviceOn or AutomationKinds.DeviceOff
                when string.IsNullOrWhiteSpace(t.Text):
                return "Enter a name.";
            case AutomationKinds.Shortcut when HotkeyText(t.Text) is null:
                return "Enter a shortcut such as Ctrl+Alt+G.";
        }
        foreach (var action in rule.Actions)
        {
            switch (action.Kind)
            {
                case AutomationKinds.Profile when string.IsNullOrWhiteSpace(action.Text):
                    return "Choose a profile.";
                case AutomationKinds.OpenLink when !IsAllowedLink(action.Text):
                    return "Links must start with https://, http:// or ms-settings:.";
                case AutomationKinds.OpenApp or AutomationKinds.SoundOutput or AutomationKinds.Alert or AutomationKinds.PowerMode
                    when string.IsNullOrWhiteSpace(action.Text):
                    return "Fill in every action.";
            }
        }
        return null;
    }

    /// <summary>Web links and Windows settings pages; nothing that runs a program.</summary>
    public static bool IsAllowedLink(string? text)
        => Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "ms-settings";

    /// <summary>The shortcut's text if it looks like one (modifiers and a key), else null. Parsing to keys happens in the shell.</summary>
    public static string? HotkeyText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length >= 2 ? string.Join("+", parts) : null;
    }

    public static string Clock(TimeSpan time) => time.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
}

/// <summary>What happened to a rule in one check.</summary>
public enum AutomationStep { Start, End }

/// <summary>
/// Remembers which triggers held last time, so a rule starts once when its trigger begins and ends once when it
/// stops. The first time a rule is seen only lasting rules that undo start (a profile while an app that is already
/// open runs); the others wait for a change, so a restart doesn't repeat "when Steam opens, open Discord".
/// </summary>
public sealed class AutomationEngine
{
    private readonly Dictionary<string, bool> _held = new();
    private readonly HashSet<string> _running = new();

    /// <summary>Rules started and not ended yet (their actions may be undone).</summary>
    public IReadOnlySet<string> Running => _running;

    public List<(AutomationRule Rule, AutomationStep Step)> Check(IEnumerable<AutomationRule> rules, AutomationSignals signals)
    {
        var steps = new List<(AutomationRule, AutomationStep)>();
        var seen = new HashSet<string>();
        foreach (var rule in rules)
        {
            seen.Add(rule.Id);
            if (rule.Disabled || AutomationLogic.Problem(rule) is not null)
            {
                if (_running.Remove(rule.Id) && rule.UndoWhenOver) steps.Add((rule, AutomationStep.End));
                _held.Remove(rule.Id);
                continue;
            }

            bool now = AutomationLogic.Holds(rule.Trigger, signals, rule.Id);
            bool known = _held.TryGetValue(rule.Id, out bool before);
            _held[rule.Id] = now;
            bool undoes = rule.UndoWhenOver && AutomationKinds.Lasts(rule.Trigger.Kind);

            bool rising = now && (known ? !before : undoes || rule.Trigger.Kind is AutomationKinds.Startup or AutomationKinds.Shortcut);
            if (rising && AutomationLogic.ConditionsHold(rule, signals))
            {
                steps.Add((rule, AutomationStep.Start));
                if (undoes) _running.Add(rule.Id);
            }
            else if (!now && known && before && _running.Remove(rule.Id))
            {
                steps.Add((rule, AutomationStep.End));
            }
        }

        // Deleted rules forget their state (their undo is the service's job).
        foreach (var id in _held.Keys.Where(id => !seen.Contains(id)).ToList()) _held.Remove(id);
        _running.RemoveWhere(id => !seen.Contains(id));
        return steps;
    }

    /// <summary>Forgets a rule's state, so an edited rule is checked as new.</summary>
    public void Forget(string id)
    {
        _held.Remove(id);
        _running.Remove(id);
    }
}
