using System.Text.Json.Nodes;
using DockHub.Core.Settings;

namespace DockHub.Core.Tests;

/// <summary>1.x's docks on every display: which dock shows an item, and the two settings.</summary>
public class DisplayDockTests
{
    private const string Second = @"\\.\DISPLAY2";
    private const string Third = @"\\.\DISPLAY3";
    private static readonly string[] Docks = [Second];

    private static DockItemNode Widget(string? display = null, string? surface = null) =>
        new(new JsonObject { ["id"] = "w", ["kind"] = "Widget", ["widget"] = "clock" }) { Display = display, Surface = surface };

    private static DockItemNode App() => DockItemNode.App(@"C:\Windows\notepad.exe");

    [Fact]
    public void Apps_show_on_every_dock_but_the_bar()
    {
        Assert.True(WidgetPlacement.ShowsOn(App(), DockRole.Main, false, null, Docks));
        Assert.True(WidgetPlacement.ShowsOn(App(), DockRole.Main, false, Second, Docks));
        Assert.False(WidgetPlacement.ShowsOn(App(), DockRole.Bar, true, null, Docks));
    }

    [Fact]
    public void A_widget_shows_on_its_displays_dock_only_while_that_dock_exists()
    {
        Assert.True(WidgetPlacement.ShowsOn(Widget(Second), DockRole.Main, false, Second, Docks));
        Assert.False(WidgetPlacement.ShowsOn(Widget(Second), DockRole.Main, false, null, Docks));
        // Its display has no dock (unplugged, or the setting is off): the main dock.
        Assert.True(WidgetPlacement.ShowsOn(Widget(Third), DockRole.Main, false, null, Docks));
        Assert.True(WidgetPlacement.ShowsOn(Widget(Second), DockRole.Main, false, null, []));
        Assert.True(WidgetPlacement.ShowsOn(Widget(), DockRole.Main, false, null, Docks));
        Assert.False(WidgetPlacement.ShowsOn(Widget(), DockRole.Main, false, Second, Docks));
        Assert.True(WidgetPlacement.ShowsOn(Widget(Second.ToLowerInvariant()), DockRole.Main, false, Second, Docks));
    }

    [Fact]
    public void Bar_and_desktop_widgets_keep_their_places()
    {
        Assert.True(WidgetPlacement.ShowsOn(Widget(Second, "bar"), DockRole.Bar, true, null, Docks));
        Assert.False(WidgetPlacement.ShowsOn(Widget(Second, "bar"), DockRole.Main, true, Second, Docks));
        // A bar widget while the bar is off: the main dock, whatever its display.
        Assert.True(WidgetPlacement.ShowsOn(Widget(Second, "bar"), DockRole.Main, false, null, Docks));
        Assert.False(WidgetPlacement.ShowsOn(Widget(Second, "bar"), DockRole.Main, false, Second, Docks));
        Assert.False(WidgetPlacement.ShowsOn(Widget(Second, "desktop"), DockRole.Main, false, Second, Docks));
    }

    [Fact]
    public void The_settings_are_1x_settings()
    {
        var c = new SharedConfig(new JsonObject());
        Assert.False(c.ShowOnAllDisplays);
        Assert.True(c.RunningAppsOnOwnDisplay);
        var from1x = new SharedConfig(new JsonObject { ["showOnAllDisplays"] = true, ["runningAppsOnOwnDisplay"] = false });
        Assert.True(from1x.ShowOnAllDisplays);
        Assert.False(from1x.RunningAppsOnOwnDisplay);
        var item = Widget(Second);
        Assert.Equal(Second, item.Node["display"]?.GetValue<string>());
        item.Display = null;
        Assert.False(item.Node.ContainsKey("display"));
    }
}
