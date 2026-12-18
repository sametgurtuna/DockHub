using System.Text.Json.Nodes;
using DockHub.Core.Settings;

namespace DockHub.Core.Tests;

public class TopBarTests
{
    [Fact]
    public void Off_with_1xs_defaults_when_missing()
    {
        var bar = new SharedConfig(new JsonObject()).TopBar;
        Assert.False(bar.Enabled);
        Assert.Equal(DockEdge.Top, bar.Edge);
        Assert.Equal(DockSize.Small, bar.Size);
        Assert.Equal(DockLayout.Attached, bar.Layout);
        Assert.False(bar.AutoHide);
        Assert.True(bar.ShowClock);
    }

    [Fact]
    public void Reads_and_writes_1xs_object_and_keeps_unknown_fields()
    {
        var root = JsonNode.Parse("""{ "topBar": { "enabled": true, "edge": "bottom", "size": "Medium", "backdrop": "Solid", "showClock": false } }""")!.AsObject();
        var shared = new SharedConfig(root);
        var names = new List<string>();
        shared.Changed += names.Add;
        var bar = shared.TopBar;
        Assert.True(bar.Enabled);
        Assert.Equal(DockEdge.Bottom, bar.Edge);
        Assert.Equal(DockSize.Medium, bar.Size);
        Assert.False(bar.ShowClock);

        bar.AutoHide = true;
        bar.AutoHide = true;
        bar.Enabled = false;
        Assert.Equal(["topBar.autoHide", "topBar.enabled"], names);
        Assert.Equal("Solid", root["topBar"]!["backdrop"]!.GetValue<string>());
        Assert.False(root["topBar"]!["enabled"]!.GetValue<bool>());
    }

    [Fact]
    public void The_bars_own_glass_is_1xs_backdrop_and_null_follows_the_dock()
    {
        var root = JsonNode.Parse("""{ "topBar": { "enabled": true, "backdrop": "Solid" } }""")!.AsObject();
        var shared = new SharedConfig(root);
        var names = new List<string>();
        shared.Changed += names.Add;
        Assert.Equal(BackdropKind.Solid, shared.TopBar.Backdrop);
        Assert.Equal(GlassKind.Color, Migration1x.GlassFor(shared.TopBar.Backdrop!.Value));

        shared.TopBar.Backdrop = BackdropKind.Acrylic;
        Assert.Equal("Acrylic", root["topBar"]!["backdrop"]!.GetValue<string>());
        // Back to the dock's: written as null, as 1.x and the Mac do.
        shared.TopBar.Backdrop = null;
        Assert.True(root["topBar"]!.AsObject().ContainsKey("backdrop"));
        Assert.Null(root["topBar"]!["backdrop"]);
        Assert.Null(shared.TopBar.Backdrop);
        shared.TopBar.Backdrop = null;
        Assert.Equal(["topBar.backdrop", "topBar.backdrop"], names);

        // Unknown or old names: 1.x's "Mica" was its blur; anything else follows the dock.
        Assert.Equal(BackdropKind.Blur, new SharedConfig(JsonNode.Parse("""{ "topBar": { "backdrop": "Mica" } }""")!.AsObject()).TopBar.Backdrop);
        Assert.Null(new SharedConfig(JsonNode.Parse("""{ "topBar": { "backdrop": "Plasma" } }""")!.AsObject()).TopBar.Backdrop);
        Assert.Null(new SharedConfig(JsonNode.Parse("""{ "topBar": { } }""")!.AsObject()).TopBar.Backdrop);
        var empty = new SharedConfig(JsonNode.Parse("{}")!.AsObject());
        var none = new List<string>();
        empty.Changed += none.Add;
        empty.TopBar.Backdrop = null;
        Assert.Empty(none);
    }

    [Fact]
    public void Setting_a_field_makes_the_object()
    {
        var root = new JsonObject();
        new SharedConfig(root).TopBar.Enabled = true;
        Assert.True(root["topBar"]!["enabled"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData(DockEdge.Top, DockEdge.Bottom, DockEdge.Top)]
    [InlineData(DockEdge.Top, DockEdge.Top, DockEdge.Bottom)]
    [InlineData(DockEdge.Left, DockEdge.Left, DockEdge.Right)]
    public void The_bar_gives_way_to_the_dock(DockEdge bar, DockEdge dock, DockEdge used) =>
        Assert.Equal(used, TopBarSettings.EdgeFor(bar, dock));

    [Fact]
    public void Widgets_show_where_1x_put_them()
    {
        var app = DockItemNode.App(@"C:\a.exe");
        var dockWidget = DockItemNode.NewWidget("clock", null);
        var barWidget = DockItemNode.NewWidget("weather", null);
        barWidget.Surface = WidgetPlacement.BarSurface;
        var desktop = DockItemNode.NewWidget("notes", null);
        desktop.Surface = "Desktop";

        Assert.True(WidgetPlacement.ShowsOn(app, DockRole.Main, barOn: true));
        Assert.False(WidgetPlacement.ShowsOn(app, DockRole.Bar, barOn: true));
        Assert.True(WidgetPlacement.ShowsOn(dockWidget, DockRole.Main, barOn: true));
        Assert.False(WidgetPlacement.ShowsOn(barWidget, DockRole.Main, barOn: true));
        Assert.True(WidgetPlacement.ShowsOn(barWidget, DockRole.Bar, barOn: true));
        // The bar off: its widgets come to the dock.
        Assert.True(WidgetPlacement.ShowsOn(barWidget, DockRole.Main, barOn: false));
        Assert.False(WidgetPlacement.ShowsOn(desktop, DockRole.Main, barOn: true));
        Assert.False(WidgetPlacement.ShowsOn(desktop, DockRole.Bar, barOn: true));
    }
}

public class BarClockTests
{
    private static readonly DateTime Afternoon = new(2026, 12, 18, 14, 5, 42, 500);

    [Fact]
    public void Time_follows_1xs_format()
    {
        var culture = System.Globalization.CultureInfo.GetCultureInfo("en-US");
        Assert.Equal("14:05", Core.Shell.BarClock.Time(Afternoon, "TwentyFourHour", culture));
        Assert.Equal("2:05 PM", Core.Shell.BarClock.Time(Afternoon, "TwelveHour", culture));
        // Windows' own pattern may put a narrow no-break space before PM.
        Assert.Equal("2:05 PM", Core.Shell.BarClock.Time(Afternoon, "System", culture).Replace('\u202F', ' '));
        Assert.Equal("14:05", Core.Shell.BarClock.Time(Afternoon, "System", System.Globalization.CultureInfo.GetCultureInfo("tr-TR")));
    }

    [Fact]
    public void Date_is_short_in_the_cultures_order()
    {
        Assert.Equal("Fri Dec 18", Core.Shell.BarClock.Date(Afternoon, System.Globalization.CultureInfo.GetCultureInfo("en-US")));
        Assert.Equal("Fri 18 Dec", Core.Shell.BarClock.Date(Afternoon, System.Globalization.CultureInfo.GetCultureInfo("en-GB")));
        Assert.Equal("Cum 18 Ara", Core.Shell.BarClock.Date(Afternoon, System.Globalization.CultureInfo.GetCultureInfo("tr-TR")));
    }

    [Fact]
    public void Next_look_is_just_after_the_minute() =>
        Assert.Equal(TimeSpan.FromMilliseconds(17_530), Core.Shell.BarClock.UntilNextMinute(Afternoon));
}
