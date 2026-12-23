using System.Text.Json.Nodes;
using DockHub.Core.Settings;
using DockHub.Core.Windowing;

namespace DockHub.Core.Tests;

public class SharedConfigTests
{
    private static SharedConfig Fixture() => new(JsonNode.Parse(File.ReadAllText(TempHome.Fixture("config-windows.json")))!.AsObject());

    [Fact]
    public void Reads_1x_settings_by_their_1x_names()
    {
        var c = Fixture();
        Assert.Equal(2, c.FileVersion);
        Assert.Equal(ThemePreference.System, c.Theme);
        Assert.Equal(BackdropKind.Transparent, c.Backdrop);
        Assert.Equal(0.3, c.TintOpacity);
        Assert.Equal(DockSize.Large, c.Size);
        Assert.Equal(DockEdge.Left, c.Edge);
        Assert.Equal(DockLayout.Attached, c.Layout);
        Assert.Equal(30, c.Magnification);
        Assert.Equal(MotionPreference.Reduced, c.Motion);
        Assert.Equal(UiLanguage.Turkish, c.Language);
        Assert.Equal(TaskbarMode.ShowBoth, c.TaskbarMode);
        Assert.True(c.AutoHide);
        Assert.True(c.AssistantEnabled);
    }

    [Fact]
    public void Missing_settings_mean_1x_defaults()
    {
        var c = new SharedConfig(new JsonObject());
        Assert.Equal(ThemePreference.Dark, c.Theme);
        Assert.Equal(BackdropKind.Blur, c.Backdrop);
        Assert.Equal(0.55, c.TintOpacity);
        Assert.Equal(16, c.Magnification);
        Assert.Equal(TaskbarMode.Replace, c.TaskbarMode);
        Assert.False(c.AssistantEnabled);
        Assert.True(c.HideOnFullscreen);
        Assert.True(c.PreviewPeek);
        Assert.Empty(c.Items);
    }

    [Fact]
    public void Scenes_and_automations_are_1xs_and_one_changes_alone()
    {
        var root = JsonNode.Parse("""
            {"scenes":[{"id":"s1","name":"Work","apps":[{"path":"C:\\code.exe","place":"LeftHalf"}],"others":"Minimize"},
                       {"id":"s2","name":"New","others":"Teleport","later":1}],
             "automations":[{"id":"r1","name":"Dark","trigger":{"kind":"at","text":"20:00"},"actions":[{"kind":"theme","number":1}]}]}
            """)!.AsObject();
        var c = new SharedConfig(root);
        var scene = Assert.Single(c.Scenes);
        Assert.Equal(DockHub.Core.Scenes.ScenePlace.LeftHalf, scene.Apps[0].Place);
        scene.Name = "Works";
        c.SaveScene(scene);
        Assert.Equal("Works", root["scenes"]![0]!["name"]!.GetValue<string>());
        Assert.Equal("LeftHalf", root["scenes"]![0]!["apps"]![0]!["place"]!.GetValue<string>());
        Assert.Equal(1, root["scenes"]![1]!["later"]!.GetValue<int>());
        Assert.Equal("20:00", Assert.Single(c.Automations).Trigger.Text);
        c.RemoveAutomation("r1");
        Assert.False(root.ContainsKey("automations"));
    }

    [Fact]
    public void Focus_defaults_are_written_as_1x_writes_them()
    {
        var root = new JsonObject();
        var c = new SharedConfig(root);
        Assert.Equal((40, 300), (c.FocusSoundVolume, c.FocusWeeklyGoal));
        c.FocusSoundVolume = 60;
        c.FocusSoundVolume = 40;
        Assert.Equal(0, root["focusSoundVolume"]!.GetValue<int>());
        c.FocusBlockedApps = ["steam"];
        c.FocusBlockedApps = [];
        Assert.False(root.ContainsKey("focusBlockedApps"));
        Assert.False(c.ScreenTime);
    }

    [Fact]
    public void Peek_setting_is_1xs_previewPeek()
    {
        var root = new JsonObject { ["previewPeek"] = false };
        var c = new SharedConfig(root);
        Assert.False(c.PreviewPeek);
        c.PreviewPeek = true;
        Assert.True(root["previewPeek"]!.GetValue<bool>());
    }

    [Fact]
    public void Drag_zones_read_and_write_1xs_keys()
    {
        var root = new JsonObject
        {
            ["zoneLayouts"] = new JsonObject { [@"\\.\DISPLAY1"] = "Thirds", [@"\\.\DISPLAY3"] = "Sideways" },
        };
        var c = new SharedConfig(root);
        var screen = new ScreenBox(0, 0, 1920, 1080);
        var wide = new ScreenBox(0, 0, 3440, 1440);
        Assert.False(c.DragZonesOff);
        Assert.Equal(ZoneLayout.Thirds, c.ZoneLayoutFor(@"\\.\display1", screen));
        Assert.Equal(ZoneLayout.Halves, c.ZoneLayoutFor(@"\\.\DISPLAY2", screen));
        Assert.Equal(ZoneLayout.Wide, c.ZoneLayoutFor(@"\\.\DISPLAY2", wide));
        Assert.Equal(ZoneLayout.Halves, c.ZoneLayoutFor(@"\\.\DISPLAY3", screen));

        var changed = new List<string>();
        c.Changed += changed.Add;
        c.SetZoneLayout(@"\\.\display1", ZoneLayout.Quarters);
        c.SetZoneLayout(@"\\.\DISPLAY1", ZoneLayout.Quarters);
        c.DragZonesOff = true;
        var map = root["zoneLayouts"]!.AsObject();
        Assert.Equal("Quarters", map[@"\\.\DISPLAY1"]!.GetValue<string>());
        Assert.Equal(2, map.Count);
        Assert.True(root["dragZonesOff"]!.GetValue<bool>());
        Assert.Equal(new[] { "zoneLayouts", "dragZonesOff" }, changed);
    }

    [Fact]
    public void Old_and_wrong_values_fall_back_safely()
    {
        var c = new SharedConfig(new JsonObject
        {
            ["version"] = 1,
            ["backdrop"] = "Transparent",
            ["taskbarMode"] = "HideTaskbar",
            ["theme"] = "Purple",
            ["magnification"] = 400,
            ["tintOpacity"] = "0.7",
        });
        Assert.Equal(BackdropKind.Solid, c.Backdrop); // before 0.3, Transparent meant solid
        Assert.Equal(TaskbarMode.Replace, c.TaskbarMode);
        Assert.Equal(ThemePreference.Dark, c.Theme);
        Assert.Equal(40, c.Magnification);
        Assert.Equal(0.7, c.TintOpacity);

        var mica = new SharedConfig(new JsonObject { ["version"] = 2, ["backdrop"] = "mica" });
        Assert.Equal(BackdropKind.Blur, mica.Backdrop);
    }

    [Fact]
    public void Items_keep_fields_this_version_does_not_know()
    {
        var c = Fixture();
        var items = c.Items;
        Assert.Equal(5, items.Count);
        Assert.Equal("This PC", items[0].Name);
        Assert.Equal(DockItemKind.Widget, items[1].Kind);
        Assert.Equal("weather", items[1].Widget);
        Assert.Equal("Ankara", items[1].Settings!["city"]!.GetValue<string>());
        Assert.Equal("Claude", items[4].Children[0].Name);

        items[1].Variant = "forecast";
        Assert.True(items[1].Node["collapseWhenIdle"]!.GetValue<bool>());
        Assert.Equal("forecast", c.Root["items"]![1]!["variant"]!.GetValue<string>());
    }

    [Fact]
    public void Adding_and_removing_items_raises_changed()
    {
        var c = new SharedConfig(new JsonObject());
        var changes = new List<string>();
        c.Changed += changes.Add;
        var app = DockItemNode.App(@"C:\Windows\notepad.exe");
        c.AddItem(app);
        c.AddItem(DockItemNode.Separator(), 0);
        Assert.Equal(DockItemKind.Separator, c.Items[0].Kind);
        Assert.True(c.RemoveItem(app.Id));
        Assert.False(c.RemoveItem("nope"));
        Assert.Equal(["items", "items", "items"], changes);
        Assert.Equal(10, app.Id.Length);
    }

    [Fact]
    public void Items_move_and_are_added_before_others()
    {
        var c = new SharedConfig(new JsonObject());
        var a = DockItemNode.App("a.exe");
        var b = DockItemNode.App("b.exe");
        var d = DockItemNode.App("d.exe");
        c.AddItem(a);
        c.AddItem(b);
        c.ItemsArray.Add(JsonValue.Create("not an item"));
        c.AddItem(d);
        var changes = new List<string>();
        c.Changed += changes.Add;

        Assert.True(c.MoveItem(d.Id, a.Id));
        Assert.Equal([d.Id, a.Id, b.Id], c.Items.Select(i => i.Id));
        Assert.True(c.MoveItem(d.Id, null, b.Id));
        Assert.Equal([a.Id, b.Id, d.Id], c.Items.Select(i => i.Id));
        Assert.False(c.MoveItem(a.Id, b.Id));
        Assert.False(c.MoveItem("nope", a.Id));
        Assert.True(c.MoveItem(a.Id, null));
        Assert.Equal([b.Id, d.Id, a.Id], c.Items.Select(i => i.Id));
        Assert.Equal(4, c.ItemsArray.Count);

        var e = DockItemNode.App("e.exe");
        c.AddItemBefore(e, d.Id);
        Assert.Equal([b.Id, e.Id, d.Id, a.Id], c.Items.Select(i => i.Id));
        c.AddItemBefore(DockItemNode.App("f.exe"), "gone");
        Assert.Equal("f.exe", c.Items[^1].Path);
        Assert.Equal(5, changes.Count);
    }

    [Fact]
    public void The_display_is_read_and_written_as_1x_does()
    {
        var root = JsonNode.Parse("""{ "monitorDevice": "\\\\.\\DISPLAY2" }""")!.AsObject();
        var c = new SharedConfig(root);
        var changes = new List<string>();
        c.Changed += changes.Add;
        Assert.Equal(@"\\.\DISPLAY2", c.MonitorDevice);
        c.MonitorDevice = @"\\.\display2";
        Assert.Empty(changes);
        c.MonitorDevice = null;
        Assert.Null(c.MonitorDevice);
        Assert.True(root.ContainsKey("monitorDevice"));
        Assert.Equal(["monitorDevice"], changes);

        var fresh = new SharedConfig(new JsonObject());
        fresh.Changed += changes.Add;
        fresh.MonitorDevice = "  ";
        Assert.Null(fresh.MonitorDevice);
        Assert.Single(changes);
    }

    [Fact]
    public void A_new_group_is_written_as_1x_writes_one()
    {
        var group = DockItemNode.Group("Tools", [DockItemNode.App(@"C:\Windows\notepad.exe"), DockItemNode.App(@"C:\Windows\System32\calc.exe", "Calc")]);
        var json = group.Node;
        Assert.Equal("Group", json["kind"]!.GetValue<string>());
        Assert.Equal("Tools", json["groupName"]!.GetValue<string>());
        Assert.Equal("AccentBlueBrush", json["groupAccent"]!.GetValue<string>());
        Assert.Equal(DockItemKind.Group, group.Kind);
        Assert.Equal(2, group.Children.Count);
        Assert.Equal("Calc", group.Children[1].Name);
        Assert.Equal(@"C:\Windows\notepad.exe", group.Children[0].Path);
    }

    [Fact]
    public void Setting_the_same_value_is_not_a_change()
    {
        var c = new SharedConfig(new JsonObject { ["theme"] = "Light" });
        int changes = 0;
        c.Changed += _ => changes++;
        c.Theme = ThemePreference.Light;
        Assert.Equal(0, changes);
        c.Theme = ThemePreference.Dark;
        Assert.Equal(1, changes);
    }
}
