using System.Windows.Input;

namespace CustomDock.Core;

/// <summary>A global keyboard shortcut such as "Ctrl+Alt+D" (modifiers in RegisterHotKey form plus a virtual key).</summary>
public sealed record HotkeyGesture(uint Modifiers, uint VirtualKey)
{
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_WIN = 0x0008;

    public static HotkeyGesture? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        uint modifiers = 0;
        Key? key = null;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= MOD_CONTROL; break;
                case "alt": modifiers |= MOD_ALT; break;
                case "shift": modifiers |= MOD_SHIFT; break;
                case "win" or "windows": modifiers |= MOD_WIN; break;
                default:
                    if (key is not null) return null;
                    if (raw.Length == 1 && char.IsDigit(raw[0])) key = Key.D0 + (raw[0] - '0');
                    else if (Enum.TryParse<Key>(raw, ignoreCase: true, out var parsed)) key = parsed;
                    else return null;
                    break;
            }
        }
        if (key is not { } k || modifiers == 0) return null;
        uint vk = (uint)KeyInterop.VirtualKeyFromKey(k);
        return vk == 0 ? null : new HotkeyGesture(modifiers, vk);
    }

    public static HotkeyGesture? FromKeys(ModifierKeys modifiers, Key key)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin or Key.None or Key.System) return null;
        uint mods = 0;
        if (modifiers.HasFlag(ModifierKeys.Control)) mods |= MOD_CONTROL;
        if (modifiers.HasFlag(ModifierKeys.Alt)) mods |= MOD_ALT;
        if (modifiers.HasFlag(ModifierKeys.Shift)) mods |= MOD_SHIFT;
        if (modifiers.HasFlag(ModifierKeys.Windows)) mods |= MOD_WIN;
        // A shortcut needs Ctrl, Alt or Win; Shift alone would hijack normal typing.
        if ((mods & (MOD_CONTROL | MOD_ALT | MOD_WIN)) == 0) return null;
        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        return vk == 0 ? null : new HotkeyGesture(mods, vk);
    }

    public override string ToString()
    {
        var parts = new List<string>();
        if ((Modifiers & MOD_WIN) != 0) parts.Add("Win");
        if ((Modifiers & MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((Modifiers & MOD_ALT) != 0) parts.Add("Alt");
        if ((Modifiers & MOD_SHIFT) != 0) parts.Add("Shift");
        var key = KeyInterop.KeyFromVirtualKey((int)VirtualKey);
        parts.Add(key is >= Key.D0 and <= Key.D9 ? ((char)('0' + (key - Key.D0))).ToString() : key.ToString());
        return string.Join("+", parts);
    }
}

/// <summary>An action that can be bound to a global shortcut.</summary>
public sealed record HotkeyAction(string Id, string Name, string Description, string? DefaultGesture);

public static class HotkeyActions
{
    public const string ToggleDock = "toggle-dock";
    public const string FocusDock = "focus-dock";
    public const string OpenSettings = "open-settings";
    public const string PinApp = "pin-app";
    public const string ToggleAutoHide = "toggle-auto-hide";
    public const string ToggleMute = "toggle-mute";
    public const string VolumeUp = "volume-up";
    public const string VolumeDown = "volume-down";
    public const string NextProfile = "next-profile";
    public const string ClipboardHistory = "clipboard-history";
    public const string ToggleMicrophone = "toggle-microphone";
    public const string OpenLauncher = "open-launcher";
    public const string EditDock = "edit-dock";
    public const string DesktopWidgets = "desktop-widgets";
    public const string ControlCenter = "control-center";
    public const string StageManager = "stage-manager";
    public const string FocusMode = "focus-mode";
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

    public static IReadOnlyList<HotkeyAction> All { get; } = new[]
    {
        new HotkeyAction(ToggleDock, "Show the dock", "Brings the dock up (or hides it when auto-hide is on).", "Ctrl+Alt+D"),
        new HotkeyAction(OpenLauncher, "Open the quick launcher", "Search apps, settings and commands, or calculate.", "Win+Alt+Space"),
        new HotkeyAction(FocusDock, "Move focus to the dock", "Use the arrow keys, Enter and the menu key on the dock.", "Win+Alt+T"),
        new HotkeyAction(OpenSettings, "Open DockHub settings", "", null),
        new HotkeyAction(PinApp, "Pin an application", "Opens the app picker.", null),
        new HotkeyAction(ToggleAutoHide, "Toggle auto-hide", "", null),
        new HotkeyAction(ToggleMute, "Mute or unmute", "Default audio output.", null),
        new HotkeyAction(ToggleMicrophone, "Mute or unmute the microphone", "Default recording device.", null),
        new HotkeyAction(VolumeUp, "Volume up", "", null),
        new HotkeyAction(VolumeDown, "Volume down", "", null),
        new HotkeyAction(NextProfile, "Switch to the next profile", "", null),
        new HotkeyAction(ClipboardHistory, "Clipboard history", "Opens the first Clipboard widget on the dock.", null),
        new HotkeyAction(DesktopWidgets, "Show desktop widgets", "Brings the widgets on the desktop over the windows; press it again to send them back.", "Win+Alt+W"),
        new HotkeyAction(ControlCenter, "Open the control center", "Wi-Fi, Bluetooth, sound, brightness and the other quick settings.", "Win+Alt+C"),
        new HotkeyAction(StageManager, "Turn the stage manager on or off", "The app in front stays on the screen, the others wait in a strip on the left edge.", null),
        new HotkeyAction(FocusMode, "Turn focus mode on or off", "Pauses the apps and sites you chose and holds notifications.", null),
        new HotkeyAction(EditDock, "Edit the dock", "Move, remove and resize dock items in place; press it again to finish.", null),
        new HotkeyAction(SnapLeft, "Window to the left", "Left half; press again for a third, then two thirds.", "Ctrl+Alt+Left"),
        new HotkeyAction(SnapRight, "Window to the right", "Right half; press again for a third, then two thirds.", "Ctrl+Alt+Right"),
        new HotkeyAction(SnapMaximize, "Maximize the window", "", "Ctrl+Alt+Up"),
        new HotkeyAction(SnapCenter, "Center the window", "Press again to put it back where it was.", "Ctrl+Alt+Down"),
        new HotkeyAction(SnapTopLeft, "Window to the top left corner", "", "Ctrl+Alt+U"),
        new HotkeyAction(SnapTopRight, "Window to the top right corner", "", "Ctrl+Alt+I"),
        new HotkeyAction(SnapBottomLeft, "Window to the bottom left corner", "", "Ctrl+Alt+J"),
        new HotkeyAction(SnapBottomRight, "Window to the bottom right corner", "", "Ctrl+Alt+K"),
        new HotkeyAction(SnapToggleMaximize, "Maximize or restore the window", "", "Ctrl+Alt+Enter"),
        new HotkeyAction(SnapNextDisplay, "Window to the next display", "Keeps its place and size on the other screen.", "Ctrl+Alt+Shift+Right"),
        new HotkeyAction(SnapPreviousDisplay, "Window to the previous display", "Keeps its place and size on the other screen.", "Ctrl+Alt+Shift+Left"),
    };

    public static HotkeyAction? Find(string id) => All.FirstOrDefault(a => a.Id == id);
}
