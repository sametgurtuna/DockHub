using System.Text.Json.Nodes;
using DockHub.Core.Input;
using DockHub.Core.Settings;

namespace DockHub.Core.Tests;

public class HotkeyTests
{
    [Theory]
    [InlineData("Win+Alt+T", Hotkey.Win | Hotkey.Alt, 'T')]
    [InlineData("Ctrl+Alt+D", Hotkey.Control | Hotkey.Alt, 'D')]
    [InlineData("ctrl + alt + right", Hotkey.Control | Hotkey.Alt, 0x27)]
    [InlineData("Win+Alt+Space", Hotkey.Win | Hotkey.Alt, 0x20)]
    [InlineData("Ctrl+Alt+Shift+Left", Hotkey.Control | Hotkey.Alt | Hotkey.Shift, 0x25)]
    [InlineData("Ctrl+Alt+Enter", Hotkey.Control | Hotkey.Alt, 0x0D)]
    [InlineData("Win+1", Hotkey.Win, '1')]
    [InlineData("Ctrl+D5", Hotkey.Control, '5')]
    [InlineData("Alt+F12", Hotkey.Alt, 0x7B)]
    [InlineData("Ctrl+NumPad3", Hotkey.Control, 0x63)]
    public void Reads_1x_shortcuts(string text, uint modifiers, uint key)
    {
        var hotkey = Hotkey.Parse(text);
        Assert.NotNull(hotkey);
        Assert.Equal(modifiers, hotkey.Modifiers);
        Assert.Equal(key, hotkey.VirtualKey);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("T")]
    [InlineData("Shift+T")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Ctrl+Banana")]
    public void Refuses_what_is_no_shortcut(string? text) => Assert.Null(Hotkey.Parse(text));

    [Theory]
    [InlineData("Win+Alt+T")]
    [InlineData("Win+Ctrl+Alt+Shift+F5")]
    [InlineData("Ctrl+Alt+Left")]
    [InlineData("Alt+Space")]
    [InlineData("Ctrl+7")]
    public void Writes_what_it_reads(string text) => Assert.Equal(text, Hotkey.Parse(text)!.ToString());

    [Fact]
    public void Window_shortcuts_have_1xs_defaults_and_actions()
    {
        var c = new SharedConfig(new JsonObject());
        Assert.Equal("Ctrl+Alt+Left", c.HotkeyFor(HotkeyActions.SnapLeft)?.ToString());
        Assert.Equal("Ctrl+Alt+Shift+Right", c.HotkeyFor(HotkeyActions.SnapNextDisplay)?.ToString());
        Assert.Equal(DockHub.Core.Windowing.SnapAction.BottomRight, HotkeyActions.SnapOf(HotkeyActions.SnapBottomRight));
        Assert.Null(HotkeyActions.SnapOf(HotkeyActions.ToggleDock));
        // Every default reads back as itself, and no two actions share one.
        var defaults = HotkeyActions.All.Select(a => a.DefaultShortcut).OfType<string>().ToList();
        Assert.All(defaults, d => Assert.Equal(d, Hotkey.Parse(d)?.ToString()));
        Assert.Equal(defaults.Count, defaults.Distinct().Count());
    }

    [Fact]
    public void Missing_means_default_and_empty_means_off()
    {
        var root = new JsonObject { ["hotkeys"] = new JsonObject { ["toggle-dock"] = "", ["focus-dock"] = "Ctrl+Alt+F" } };
        var c = new SharedConfig(root);
        Assert.Null(c.HotkeyFor(HotkeyActions.ToggleDock));
        Assert.Equal("Ctrl+Alt+F", c.HotkeyFor(HotkeyActions.FocusDock)?.ToString());
        Assert.Null(c.HotkeyFor(HotkeyActions.OpenSettings));

        var fresh = new SharedConfig(new JsonObject());
        Assert.Equal("Ctrl+Alt+D", fresh.HotkeyFor(HotkeyActions.ToggleDock)?.ToString());
        Assert.Equal("Win+Alt+T", fresh.HotkeyFor(HotkeyActions.FocusDock)?.ToString());
        Assert.True(fresh.WinNumberHotkeys);
    }

    [Fact]
    public void Setting_one_keeps_the_others_and_says_so_once()
    {
        var root = new JsonObject { ["hotkeys"] = new JsonObject { ["snap-left"] = "Ctrl+Alt+Left" } };
        var c = new SharedConfig(root);
        var changes = new List<string>();
        c.Changed += changes.Add;
        c.SetHotkey(HotkeyActions.ToggleDock, null);
        c.SetHotkey(HotkeyActions.ToggleDock, null);
        c.SetHotkey(HotkeyActions.OpenSettings, Hotkey.Parse("Win+Alt+S"));
        Assert.Equal("", root["hotkeys"]!["toggle-dock"]!.GetValue<string>());
        Assert.Equal("Win+Alt+S", root["hotkeys"]!["open-settings"]!.GetValue<string>());
        Assert.Equal("Ctrl+Alt+Left", root["hotkeys"]!["snap-left"]!.GetValue<string>());
        Assert.Equal(["hotkeys", "hotkeys"], changes);

        c.ResetHotkey(HotkeyActions.ToggleDock);
        Assert.Equal("Ctrl+Alt+D", c.HotkeyFor(HotkeyActions.ToggleDock)?.ToString());
        Assert.False(((JsonObject)root["hotkeys"]!).ContainsKey("toggle-dock"));
    }
}
