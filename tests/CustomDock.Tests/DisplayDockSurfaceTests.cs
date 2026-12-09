using System.Text.Json;
using CustomDock.Core;
using CustomDock.Dock;

namespace CustomDock.Tests;

public class DisplayDockSurfaceTests
{
    private const string Device = @"\\.\DISPLAY2";

    [Fact]
    public void A_display_without_its_own_settings_follows_the_main_dock()
    {
        var config = new AppConfig { Edge = DockEdge.Top, AutoHide = true, Layout = DockLayout.Attached };
        using var surface = new DisplayDockSurface(config, Device);
        Assert.Equal(DockRole.Secondary, surface.Role);
        Assert.Equal(DockEdge.Top, surface.Edge);
        Assert.True(surface.AutoHide);
        Assert.Equal(DockLayout.Attached, surface.Layout);
    }

    [Fact]
    public void Setting_through_the_surface_changes_this_display_only()
    {
        var config = new AppConfig { Edge = DockEdge.Bottom };
        using var surface = new DisplayDockSurface(config, Device);
        using var other = new DisplayDockSurface(config, @"\\.\DISPLAY3");
        var changed = new List<string>();
        surface.Changed += changed.Add;

        surface.Edge = DockEdge.Left;
        surface.AutoHide = true;

        Assert.Equal(DockEdge.Bottom, config.Edge);
        Assert.False(config.AutoHide);
        Assert.Equal(DockEdge.Left, surface.Edge);
        Assert.True(surface.AutoHide);
        Assert.Equal(DockEdge.Bottom, other.Edge);
        Assert.Equal(new[] { nameof(DockSurface.Edge), nameof(DockSurface.AutoHide) }, changed);
    }

    [Fact]
    public void A_main_dock_change_moves_only_displays_that_follow_it()
    {
        var config = new AppConfig();
        config.SetDisplayDock(Device, d => d with { Edge = DockEdge.Right });
        using var surface = new DisplayDockSurface(config, Device);
        var changed = new List<string>();
        surface.Changed += changed.Add;

        config.Edge = DockEdge.Top;
        config.AutoHide = true;

        Assert.Equal(DockEdge.Right, surface.Edge);
        Assert.Equal(new[] { nameof(DockSurface.AutoHide) }, changed);
    }

    [Fact]
    public void A_display_with_nothing_of_its_own_is_removed_and_not_saved()
    {
        var config = new AppConfig();
        config.SetDisplayDock(Device, d => d with { Layout = DockLayout.Attached });
        Assert.NotNull(config.DisplayDocks);
        Assert.Contains("\"displayDocks\"", JsonSerializer.Serialize(config, JsonStore.Options));

        config.SetDisplayDock(Device, d => d with { Layout = null });
        Assert.Null(config.DisplayDocks);
        Assert.DoesNotContain("displayDocks", JsonSerializer.Serialize(config, JsonStore.Options));
    }

    [Fact]
    public void Display_layouts_stay_on_each_PC()
        => Assert.Contains("displayDocks", SyncMerge.LocalOnly);
}
