using System.Text.Json.Nodes;
using DockHub.Core.Input;
using DockHub.Core.Settings;
using DockHub.Core.Shell;

namespace DockHub.Core.Tests;

public class ControlCenterTests
{
    [Fact]
    public void No_saved_list_is_1xs_default_order()
    {
        var tiles = new SharedConfig(new JsonObject()).ControlCenterTiles;
        Assert.Equal(ControlCenterLayout.Default, tiles.Select(t => t.Id));
        Assert.All(tiles, t => Assert.True(t.Visible));
    }

    [Fact]
    public void A_1x_list_keeps_its_order_and_hidden_tiles()
    {
        var root = JsonNode.Parse("""{ "controlCenterTiles": ["media", "!sound", "bogus", "media", "connectivity", 3] }""")!.AsObject();
        var tiles = new SharedConfig(root).ControlCenterTiles;
        Assert.Equal(["media", "sound", "connectivity", "networks", "display", "power", "shortcuts"], tiles.Select(t => t.Id));
        Assert.False(tiles[1].Visible);
        Assert.True(tiles[3].Visible);
    }

    [Fact]
    public void Shown_draws_visible_tiles_this_version_knows()
    {
        var tiles = ControlCenterLayout.Resolve(["power", "!media", "display", "connectivity"]);
        var shown = ControlCenterLayout.Shown(tiles, new HashSet<string> { "connectivity", "power", "media", "sound" });
        Assert.Equal(["power", "connectivity", "sound"], shown);
    }

    [Fact]
    public void Shortcut_is_1xs()
    {
        var action = HotkeyActions.All.Single(a => a.Id == HotkeyActions.ControlCenter);
        Assert.Equal("control-center", action.Id);
        Assert.Equal("Win+Alt+C", action.DefaultShortcut);
    }
}
