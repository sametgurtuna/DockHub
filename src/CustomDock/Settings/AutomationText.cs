using CustomDock.Core;
using CustomDock.Services;
using K = CustomDock.Core.AutomationKinds;

namespace CustomDock.Settings;

/// <summary>How automations read in Settings: labels, one-line summaries, icons and the ready-made rules.</summary>
public static class AutomationText
{
    public static string TriggerLabel(string kind) => L.T(kind switch
    {
        K.AppOpen => "An app opens",
        K.AppClosed => "An app closes",
        K.At => "It's a set time",
        K.Hours => "Set hours begin",
        K.DeviceOn => "A device connects",
        K.DeviceOff => "A device disconnects",
        K.WifiOn => "This PC joins Wi-Fi",
        K.WifiOff => "This PC leaves Wi-Fi",
        K.BatteryBelow => "The battery falls to a level",
        K.PluggedIn => "The charger is plugged in",
        K.OnBattery => "The charger is unplugged",
        K.Displays => "A number of displays is connected",
        K.FocusOn => "A focus session starts",
        K.FocusOff => "A focus session ends",
        K.Shortcut => "A shortcut is pressed",
        K.Startup => "DockHub starts",
        _ => kind,
    });

    public static string ConditionLabel(string kind) => L.T(kind switch
    {
        K.Hours => "It's between set hours",
        K.AppOpen => "An app is open",
        K.AppClosed => "An app isn't open",
        K.DeviceOn => "A device is connected",
        K.DeviceOff => "A device isn't connected",
        K.WifiOn => "On Wi-Fi",
        K.WifiOff => "Not on Wi-Fi",
        K.BatteryBelow => "The battery is at or below a level",
        K.PluggedIn => "The charger is plugged in",
        K.OnBattery => "Running on battery",
        K.Displays => "A number of displays is connected",
        K.FocusOn => "A focus session is running",
        K.FocusOff => "No focus session is running",
        _ => kind,
    });

    public static string ActionLabel(string kind) => L.T(kind switch
    {
        K.Profile => "Switch to a profile",
        K.OpenApp => "Open an app",
        K.OpenLink => "Open a link or settings page",
        K.Volume => "Set the volume",
        K.Mute => "Mute or unmute",
        K.SoundOutput => "Change the sound output",
        K.PowerMode => "Set the power mode",
        K.Theme => "Switch dark or light mode",
        K.StageManager => "Turn the stage manager on or off",
        K.Alert => "Show an alert in the notch",
        K.Focus => "Focus mode",
        _ => kind,
    });

    public static string Glyph(string kind) => kind switch
    {
        K.AppOpen or K.AppClosed => "",
        K.At or K.Hours => "",
        K.DeviceOn or K.DeviceOff => "",
        K.WifiOn or K.WifiOff => "",
        K.BatteryBelow or K.PluggedIn or K.OnBattery => "",
        K.Displays => "",
        K.FocusOn or K.FocusOff => "",
        K.Shortcut => "",
        K.Startup => "",
        _ => "",
    };

    /// <summary>The trigger's value in words ("steam", "09:00-17:00", "20%").</summary>
    private static string? Value(AutomationState state) => state.Kind switch
    {
        K.Hours => $"{state.Text}-{state.To}" + (state.WeekdaysOnly ? ", " + L.T("weekdays") : ""),
        K.At => state.Text + (state.WeekdaysOnly ? ", " + L.T("weekdays") : ""),
        K.BatteryBelow => $"{state.Number ?? 20}%",
        K.Displays => (state.Number ?? 1) == 1 ? L.T("1 display") : L.T("{0} displays", state.Number ?? 1),
        K.WifiOn or K.WifiOff => string.IsNullOrWhiteSpace(state.Text) ? L.T("any network") : state.Text,
        _ => string.IsNullOrWhiteSpace(state.Text) ? null : state.Text,
    };

    private static string Describe(AutomationState state, bool condition)
    {
        string label = condition ? ConditionLabel(state.Kind) : TriggerLabel(state.Kind);
        return Value(state) is { } value ? $"{label}: {value}" : label;
    }

    private static string Describe(AutomationAction action, IReadOnlyList<DockProfile> profiles)
    {
        string? value = action.Kind switch
        {
            K.Profile => profiles.FirstOrDefault(p => p.Id == action.Text)?.Name ?? L.T("a deleted profile"),
            K.Volume => $"{action.Number ?? 50}%",
            K.Mute => L.T(action.Number == 0 ? "Unmute" : "Mute"),
            K.PowerMode => Enum.TryParse<PowerMode>(action.Text, out var mode) ? L.T(PowerModeOverlays.EnglishName(mode)) : null,
            K.Theme => L.T(action.Number == 0 ? "Light" : "Dark"),
            K.StageManager => L.T(action.Number == 0 ? "Off" : "On"),
            K.Focus => FocusChoice(action.Number ?? -1),
            _ when string.IsNullOrWhiteSpace(action.Text) => null,
            K.OpenApp => System.IO.Path.GetFileName(action.Text.Trim().TrimEnd('\\')),
            _ => action.Text,
        };
        string label = ActionLabel(action.Kind);
        return value is null ? label : $"{label}: {value}";
    }

    public static string FocusChoice(int minutes) => minutes switch
    {
        0 => L.T("End focus"),
        < 0 => L.T("Until I turn it off"),
        _ => L.T("For {0} minutes", minutes),
    };

    /// <summary>"When …, only if …: do … (undone when it ends)".</summary>
    public static string Summary(AutomationRule rule, IReadOnlyList<DockProfile> profiles)
    {
        var parts = new List<string> { Describe(rule.Trigger, condition: false) };
        if (rule.Conditions is { Count: > 0 } conditions)
            parts.Add(L.T("only if") + " " + string.Join(", ", conditions.Select(c => Describe(c, condition: true))));
        parts.Add(string.Join(", ", rule.Actions.Select(a => Describe(a, profiles))));
        var text = string.Join(" → ", parts);
        if (rule.UndoWhenOver && K.Lasts(rule.Trigger.Kind)) text += " " + L.T("(undone when it ends)");
        if (rule.Disabled) text = L.T("Off") + " · " + text;
        return text;
    }

    public static string Name(AutomationRule rule, IReadOnlyList<DockProfile> profiles)
        => string.IsNullOrWhiteSpace(rule.Name) ? Describe(rule.Trigger, condition: false) : rule.Name;

    /// <summary>Ready-made rules to start from.</summary>
    public static IEnumerable<(string Name, Func<AutomationRule> Make)> Templates()
    {
        yield return ("Game mode", () => new AutomationRule
        {
            Trigger = new AutomationState { Kind = K.AppOpen, Text = "steam" },
            Actions = { new AutomationAction { Kind = K.PowerMode, Text = nameof(PowerMode.BestPerformance) } },
            UndoWhenOver = true,
        });
        yield return ("Work hours", () => new AutomationRule
        {
            Trigger = new AutomationState { Kind = K.Hours, Text = "09:00", To = "17:30", WeekdaysOnly = true },
            Actions = { new AutomationAction { Kind = K.Profile } },
            UndoWhenOver = true,
        });
        yield return ("Headphones in", () => new AutomationRule
        {
            Trigger = new AutomationState { Kind = K.DeviceOn, Text = "Headphones" },
            Actions = { new AutomationAction { Kind = K.Volume, Number = 30 } },
            UndoWhenOver = true,
        });
        yield return ("Save battery", () => new AutomationRule
        {
            Trigger = new AutomationState { Kind = K.BatteryBelow, Number = 20 },
            Actions =
            {
                new AutomationAction { Kind = K.PowerMode, Text = nameof(PowerMode.BestEfficiency) },
                new AutomationAction { Kind = K.Alert, Text = L.T("Battery at 20%"), Detail = L.T("Switched to best power efficiency.") },
            },
            UndoWhenOver = true,
        });
        yield return ("Evening dark mode", () => new AutomationRule
        {
            Trigger = new AutomationState { Kind = K.At, Text = "20:00" },
            Actions = { new AutomationAction { Kind = K.Theme, Number = 1 } },
        });
        yield return ("Focus quiet", () => new AutomationRule
        {
            Trigger = new AutomationState { Kind = K.FocusOn },
            Actions = { new AutomationAction { Kind = K.Mute, Number = 1 } },
            UndoWhenOver = true,
        });
    }
}
