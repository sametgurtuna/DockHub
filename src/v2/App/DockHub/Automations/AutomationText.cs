using DockHub.Core.Automations;
using DockHub.Core.Settings;
using DockHub.Platform;
using K = DockHub.Core.Automations.AutomationKinds;

namespace DockHub.Automations;

/// <summary>How automations read in Settings: labels, one-line summaries, icons and the ready-made rules.</summary>
internal static class AutomationText
{
    public static string TriggerLabel(string kind) => Strings.L(kind switch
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

    public static string ConditionLabel(string kind) => Strings.L(kind switch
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

    public static string ActionLabel(string kind) => Strings.L(kind switch
    {
        K.Profile => "Switch to a workspace",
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
        K.AppOpen or K.AppClosed => "\uE71D",
        K.At or K.Hours => "\uE823",
        K.DeviceOn or K.DeviceOff => "\uE702",
        K.WifiOn or K.WifiOff => "\uE701",
        K.BatteryBelow or K.PluggedIn or K.OnBattery => "\uE83F",
        K.Displays => "\uE7F4",
        K.FocusOn or K.FocusOff => "\uE916",
        K.Shortcut => "\uE765",
        K.Startup => "\uE768",
        _ => "\uE945",
    };

    /// <summary>The trigger's value in words ("steam", "09:00-17:00", "20%").</summary>
    private static string? Value(AutomationState state) => state.Kind switch
    {
        K.Hours => $"{state.Text}-{state.To}" + (state.WeekdaysOnly ? ", " + Strings.L("weekdays") : ""),
        K.At => state.Text + (state.WeekdaysOnly ? ", " + Strings.L("weekdays") : ""),
        K.BatteryBelow => $"{state.Number ?? 20}%",
        K.Displays => (state.Number ?? 1) == 1 ? Strings.L("1 display") : Strings.L("{0} displays", state.Number ?? 1),
        K.WifiOn or K.WifiOff => string.IsNullOrWhiteSpace(state.Text) ? Strings.L("any network") : state.Text,
        _ => string.IsNullOrWhiteSpace(state.Text) ? null : state.Text,
    };

    private static string Describe(AutomationState state, bool condition)
    {
        string label = condition ? ConditionLabel(state.Kind) : TriggerLabel(state.Kind);
        return Value(state) is { } value ? $"{label}: {value}" : label;
    }

    private static string Describe(AutomationAction action, AppHost host)
    {
        string? value = action.Kind switch
        {
            K.Profile => AutomationRunner.WorkspaceOf(host, action.Text)?.Name ?? Strings.L("a workspace that is gone"),
            K.Volume => $"{action.Number ?? 50}%",
            K.Mute => Strings.L(action.Number == 0 ? "Unmute" : "Mute"),
            K.PowerMode => Enum.TryParse<PowerMode>(action.Text, out var mode) ? Strings.L(PowerName(mode)) : null,
            K.Theme => Strings.L(action.Number == 0 ? "Light" : "Dark"),
            K.StageManager => Strings.L(action.Number == 0 ? "Off" : "On"),
            K.Focus => FocusChoice(action.Number ?? -1),
            _ when string.IsNullOrWhiteSpace(action.Text) => null,
            K.OpenApp => System.IO.Path.GetFileName(action.Text.Trim().TrimEnd('\\')),
            _ => action.Text,
        };
        string label = ActionLabel(action.Kind);
        return value is null ? label : $"{label}: {value}";
    }

    public static string PowerName(PowerMode mode) => mode switch
    {
        PowerMode.BestEfficiency => "Best power efficiency",
        PowerMode.BestPerformance => "Best performance",
        _ => "Balanced",
    };

    public static string FocusChoice(int minutes) => minutes switch
    {
        0 => Strings.L("End focus"),
        < 0 => Strings.L("Until I turn it off"),
        _ => Strings.L("For {0} minutes", minutes),
    };

    /// <summary>"When …, only if …: do … (undone when it ends)".</summary>
    public static string Summary(AutomationRule rule, AppHost host)
    {
        var parts = new List<string> { Describe(rule.Trigger, condition: false) };
        if (rule.Conditions is { Count: > 0 } conditions)
            parts.Add(Strings.L("only if") + " " + string.Join(", ", conditions.Select(c => Describe(c, condition: true))));
        parts.Add(string.Join(", ", rule.Actions.Select(a => Describe(a, host))));
        var text = string.Join(" → ", parts);
        if (rule.UndoWhenOver && K.Lasts(rule.Trigger.Kind)) text += " " + Strings.L("(undone when it ends)");
        if (rule.Disabled) text = Strings.L("Off") + " · " + text;
        return text;
    }

    public static string Name(AutomationRule rule, AppHost host)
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
                new AutomationAction { Kind = K.Alert, Text = Strings.L("Battery at 20%"), Detail = Strings.L("Switched to best power efficiency.") },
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
