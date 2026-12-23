using DockHub.Core.Windowing;

namespace DockHub.Core.Input;

/// <summary>
/// A global keyboard shortcut such as "Win+Alt+T": modifiers as RegisterHotKey takes them, plus a virtual key. Written
/// and read in 1.x's text form, so a shortcut set in either version works in the other.
/// </summary>
public sealed record Hotkey(uint Modifiers, uint VirtualKey)
{
    public const uint Alt = 0x0001, Control = 0x0002, Shift = 0x0004, Win = 0x0008;

    // The key names 1.x writes (WPF's Key names), with their virtual keys.
    private static readonly Dictionary<string, uint> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20, ["Enter"] = 0x0D, ["Return"] = 0x0D, ["Tab"] = 0x09, ["Escape"] = 0x1B, ["Esc"] = 0x1B,
        ["Back"] = 0x08, ["Backspace"] = 0x08, ["Delete"] = 0x2E, ["Insert"] = 0x2D, ["Home"] = 0x24, ["End"] = 0x23,
        ["PageUp"] = 0x21, ["Prior"] = 0x21, ["PageDown"] = 0x22, ["Next"] = 0x22,
        ["Left"] = 0x25, ["Up"] = 0x26, ["Right"] = 0x27, ["Down"] = 0x28,
        ["OemPlus"] = 0xBB, ["OemComma"] = 0xBC, ["OemMinus"] = 0xBD, ["OemPeriod"] = 0xBE,
        ["OemQuestion"] = 0xBF, ["Oem2"] = 0xBF, ["OemTilde"] = 0xC0, ["Oem3"] = 0xC0,
        ["OemOpenBrackets"] = 0xDB, ["Oem4"] = 0xDB, ["OemPipe"] = 0xDC, ["Oem5"] = 0xDC,
        ["OemCloseBrackets"] = 0xDD, ["Oem6"] = 0xDD, ["OemQuotes"] = 0xDE, ["Oem7"] = 0xDE, ["OemSemicolon"] = 0xBA, ["Oem1"] = 0xBA,
        ["Multiply"] = 0x6A, ["Add"] = 0x6B, ["Subtract"] = 0x6D, ["Decimal"] = 0x6E, ["Divide"] = 0x6F,
        ["PrintScreen"] = 0x2C, ["Snapshot"] = 0x2C, ["Pause"] = 0x13, ["Scroll"] = 0x91,
    };

    /// <summary>Null for empty text (a shortcut turned off), an unknown key, or a key without Ctrl, Alt or Win.</summary>
    public static Hotkey? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        uint modifiers = 0;
        uint? key = null;
        foreach (var part in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= Control; break;
                case "alt": modifiers |= Alt; break;
                case "shift": modifiers |= Shift; break;
                case "win" or "windows": modifiers |= Win; break;
                default:
                    if (key is not null || KeyOf(part) is not { } vk) return null;
                    key = vk;
                    break;
            }
        }
        // Shift alone would take normal typing away.
        return key is { } k && (modifiers & (Control | Alt | Win)) != 0 ? new Hotkey(modifiers, k) : null;
    }

    private static uint? KeyOf(string name)
    {
        if (name.Length == 1 && char.IsAsciiLetter(name[0])) return char.ToUpperInvariant(name[0]);
        if (name.Length == 1 && char.IsAsciiDigit(name[0])) return name[0];
        // WPF names digits D0..D9 and the keypad's NumPad0..NumPad9.
        if (name.Length == 2 && (name[0] is 'D' or 'd') && char.IsAsciiDigit(name[1])) return name[1];
        if (name.StartsWith("NumPad", StringComparison.OrdinalIgnoreCase) && name.Length == 7 && char.IsAsciiDigit(name[6]))
            return 0x60u + (uint)(name[6] - '0');
        if ((name[0] is 'F' or 'f') && int.TryParse(name.AsSpan(1), out int f) && f is >= 1 and <= 24) return 0x70u + (uint)(f - 1);
        return Named.TryGetValue(name, out var vk) ? vk : null;
    }

    public override string ToString()
    {
        var parts = new List<string>();
        if ((Modifiers & Win) != 0) parts.Add("Win");
        if ((Modifiers & Control) != 0) parts.Add("Ctrl");
        if ((Modifiers & Alt) != 0) parts.Add("Alt");
        if ((Modifiers & Shift) != 0) parts.Add("Shift");
        parts.Add(NameOf(VirtualKey));
        return string.Join("+", parts);
    }

    private static string NameOf(uint vk) => vk switch
    {
        >= 'A' and <= 'Z' => ((char)vk).ToString(),
        >= '0' and <= '9' => ((char)vk).ToString(),
        >= 0x60 and <= 0x69 => "NumPad" + (vk - 0x60),
        >= 0x70 and <= 0x87 => "F" + (vk - 0x6F),
        _ => Named.FirstOrDefault(p => p.Value == vk).Key ?? $"0x{vk:X2}",
    };
}

/// <summary>Something a global shortcut can do. The ids and default shortcuts are 1.x's.</summary>
public sealed record HotkeyAction(string Id, string? DefaultShortcut);

public static class HotkeyActions
{
    public const string ToggleDock = "toggle-dock";
    public const string FocusDock = "focus-dock";
    public const string OpenSettings = "open-settings";
    public const string ToggleAutoHide = "toggle-auto-hide";
    public const string ControlCenter = "control-center";

    /// <summary>1.x's quick launcher: in 2.0 it opens the Start menu with its search.</summary>
    public const string OpenLauncher = "open-launcher";

    /// <summary>Listens for one spoken sentence. Only registered while voice commands are on (2.0's own setting).</summary>
    public const string Voice = "voice";

    /// <summary>1.x's: the widgets on the desktop over the windows, and back.</summary>
    public const string DesktopWidgets = "desktop-widgets";

    public const string StageManager = "stage-manager";

    public const string FocusMode = "focus-mode";

    /// <summary>1.x's edit mode of the dock: 2.0 moves items without one, so it opens the list of items in the settings.</summary>
    public const string EditDock = "edit-dock";

    // 1.x's window shortcuts.
    public const string SnapLeft = "snap-left";
    public const string SnapRight = "snap-right";
    public const string SnapMaximize = "snap-maximize";
    public const string SnapCenter = "snap-center";
    public const string SnapTopLeft = "snap-top-left";
    public const string SnapTopRight = "snap-top-right";
    public const string SnapBottomLeft = "snap-bottom-left";
    public const string SnapBottomRight = "snap-bottom-right";
    public const string SnapToggleMaximize = "snap-toggle-maximize";
    public const string SnapNextDisplay = "snap-next-display";
    public const string SnapPreviousDisplay = "snap-previous-display";

    /// <summary>The ones 2.0 does so far; 1.x's others are kept in the file for it.</summary>
    public static IReadOnlyList<HotkeyAction> All { get; } = new[]
    {
        new HotkeyAction(ToggleDock, "Ctrl+Alt+D"),
        new HotkeyAction(FocusDock, "Win+Alt+T"),
        new HotkeyAction(OpenSettings, null),
        new HotkeyAction(ToggleAutoHide, null),
        new HotkeyAction(ControlCenter, "Win+Alt+C"),
        new HotkeyAction(SnapLeft, "Ctrl+Alt+Left"),
        new HotkeyAction(SnapRight, "Ctrl+Alt+Right"),
        new HotkeyAction(SnapMaximize, "Ctrl+Alt+Up"),
        new HotkeyAction(SnapCenter, "Ctrl+Alt+Down"),
        new HotkeyAction(SnapTopLeft, "Ctrl+Alt+U"),
        new HotkeyAction(SnapTopRight, "Ctrl+Alt+I"),
        new HotkeyAction(SnapBottomLeft, "Ctrl+Alt+J"),
        new HotkeyAction(SnapBottomRight, "Ctrl+Alt+K"),
        new HotkeyAction(SnapToggleMaximize, "Ctrl+Alt+Enter"),
        new HotkeyAction(SnapNextDisplay, "Ctrl+Alt+Shift+Right"),
        new HotkeyAction(SnapPreviousDisplay, "Ctrl+Alt+Shift+Left"),
        new HotkeyAction(OpenLauncher, "Win+Alt+Space"),
        new HotkeyAction(DesktopWidgets, "Win+Alt+W"),
        new HotkeyAction(StageManager, null),
        new HotkeyAction(FocusMode, null),
        new HotkeyAction(EditDock, null),
        new HotkeyAction(Voice, "Win+Alt+V"),
    };

    /// <summary>What a window shortcut does with the window in front; null for the dock's own actions.</summary>
    public static SnapAction? SnapOf(string action) => action switch
    {
        SnapLeft => SnapAction.Left,
        SnapRight => SnapAction.Right,
        SnapMaximize => SnapAction.Maximize,
        SnapCenter => SnapAction.Center,
        SnapTopLeft => SnapAction.TopLeft,
        SnapTopRight => SnapAction.TopRight,
        SnapBottomLeft => SnapAction.BottomLeft,
        SnapBottomRight => SnapAction.BottomRight,
        SnapToggleMaximize => SnapAction.ToggleMaximize,
        SnapNextDisplay => SnapAction.NextDisplay,
        SnapPreviousDisplay => SnapAction.PreviousDisplay,
        _ => null,
    };
}
