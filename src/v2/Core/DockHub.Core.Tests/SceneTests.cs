using System.Text.Json;
using DockHub.Core.Automations;
using DockHub.Core.Focus;
using DockHub.Core.Scenes;
using DockHub.Core.Settings;
using DockHub.Core.Windowing;

namespace DockHub.Core.Tests;

public class SceneTests
{
    private static readonly ScreenBox Work = new(0, 0, 1920, 1032);

    [Fact]
    public void Named_places_resolve_to_their_part_of_the_screen()
    {
        Assert.Null(SceneMath.Resolve(new SceneApp { Place = ScenePlace.Maximized }, Work));
        Assert.Equal(new ScreenBox(0, 0, 960, 1032), SceneMath.Resolve(new SceneApp { Place = ScenePlace.LeftHalf }, Work));
        Assert.Equal(new ScreenBox(640, 0, 640, 1032), SceneMath.Resolve(new SceneApp { Place = ScenePlace.MiddleThird }, Work));
        Assert.Equal(new ScreenBox(640, 0, 1280, 1032), SceneMath.Resolve(new SceneApp { Place = ScenePlace.RightTwoThirds }, Work));
        Assert.Equal(new ScreenBox(960, 516, 960, 516), SceneMath.Resolve(new SceneApp { Place = ScenePlace.BottomRight }, Work));
    }

    [Fact]
    public void A_saved_place_scales_with_the_screen_and_stays_on_it()
    {
        var app = new SceneApp { Place = ScenePlace.Saved, X = 0.25, Y = 0.1, Width = 0.5, Height = 0.5 };
        Assert.Equal(new ScreenBox(480, 103, 960, 516), SceneMath.Resolve(app, Work));
        Assert.Equal(new ScreenBox(1920 + 640, 144, 1280, 720), SceneMath.Resolve(app, new ScreenBox(1920, 0, 2560, 1440)));
        var wild = new SceneApp { Place = ScenePlace.Saved, X = 0.9, Y = -1, Width = 3, Height = 0.5 };
        var box = SceneMath.Resolve(wild, Work)!.Value;
        Assert.True(box.X >= 0 && box.Y >= 0 && box.Right <= Work.Right && box.Bottom <= Work.Bottom);
    }

    [Fact]
    public void Capturing_finds_named_places_and_keeps_the_rest_as_shares()
    {
        var half = new SceneApp();
        SceneMath.Capture(half, new ScreenBox(-7 + 7, 0, 958, 1030), Work, maximized: false);
        Assert.Equal(ScenePlace.LeftHalf, half.Place);

        var max = new SceneApp();
        SceneMath.Capture(max, Work, Work, maximized: true);
        Assert.Equal(ScenePlace.Maximized, max.Place);

        var free = new SceneApp();
        SceneMath.Capture(free, new ScreenBox(300, 200, 700, 500), Work, maximized: false);
        Assert.Equal(ScenePlace.Saved, free.Place);
        Assert.Equal(new ScreenBox(300, 200, 700, 500), SceneMath.Resolve(free, Work));
    }

    [Fact]
    public void Each_app_takes_its_own_window_and_missing_ones_are_started()
    {
        var apps = new[]
        {
            new SceneApp { Path = @"C:\Program Files\Code\Code.exe" },
            new SceneApp { Path = @"C:\Program Files\Code\Code.exe" },
            new SceneApp { Path = @"C:\Apps\spotify.exe" },
            new SceneApp { Path = @"C:\Apps\slack.exe" },
        };
        var windows = new[] { @"c:/program files/code/code.exe", null, @"C:\Apps\Spotify.exe", @"C:\Program Files\Code\Code.exe" };
        Assert.Equal(new[] { 0, 3, 2, -1 }, SceneMath.Assign(apps, windows));
    }

    [Theory]
    [InlineData("", 2)]
    [InlineData("scene", 2)]
    [InlineData("sahne ders", 1)]
    [InlineData("Scene: oyun", 1)]
    [InlineData("work", 1)]
    [InlineData("nothing", 0)]
    public void The_launcher_finds_scenes_by_name(string query, int count)
    {
        var scenes = new[] { new Scene { Name = "Ders (work)" }, new Scene { Name = "Oyun" } };
        Assert.Equal(count, SceneMath.Find(scenes, query).Count());
    }

    [Fact]
    public void A_scene_survives_the_config_file()
    {
        var scene = new Scene
        {
            Name = "Work", Others = SceneOthers.Minimize, Hotkey = "Ctrl+Alt+1",
            Apps = { new SceneApp { Path = @"C:\a.exe", Place = ScenePlace.RightHalf, Display = @"\\.\DISPLAY2" } },
        };
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
        string json = JsonSerializer.Serialize(scene, options);
        Assert.Contains("\"others\":\"Minimize\"", json);
        Assert.DoesNotContain("arguments", json);
        var back = JsonSerializer.Deserialize<Scene>(json, options)!;
        Assert.Equal("Work", back.Name);
        Assert.Equal(ScenePlace.RightHalf, back.Apps[0].Place);
        Assert.Equal(@"\\.\DISPLAY2", back.Apps[0].Display);
        Assert.Equal(scene.Id, back.Id);
    }
}

public class SceneWidgetTests
{
    private static DockItemNode Desktop(string id, double? x, double? y, string? size = "medium") => new(new System.Text.Json.Nodes.JsonObject { ["id"] = id, ["kind"] = "Widget" })
    {
        Widget = "clock", Surface = WidgetPlacement.DesktopSurface, DesktopX = x, DesktopY = y, DesktopSize = size,
    };

    [Fact]
    public void Captures_only_placed_desktop_widgets()
    {
        var items = new List<DockItemNode> { Desktop("a", 10, 20), DockItemNode.NewWidget("clock"), Desktop("b", null, null) };
        var captured = SceneMath.CaptureWidgets(items);
        Assert.Single(captured);
        Assert.Equal("a", captured[0].ItemId);
        Assert.Equal("medium", captured[0].Size);
    }

    [Fact]
    public void Applying_puts_widgets_back_and_skips_removed_ones()
    {
        var item = Desktop("a", 10, 20);
        var saved = SceneMath.CaptureWidgets(new[] { item });
        item.DesktopX = 500;
        item.DesktopSize = "large";
        saved.Add(new SceneWidget { ItemId = "gone", X = 1, Y = 1 });
        Assert.True(SceneMath.ApplyWidgets(saved, new[] { item }));
        Assert.Equal(10, item.DesktopX);
        Assert.Equal("medium", item.DesktopSize);
        Assert.False(SceneMath.ApplyWidgets(saved, new[] { item }));
    }

    [Fact]
    public void Old_scenes_have_no_widgets()
    {
        var scene = JsonSerializer.Deserialize<Scene>("{\"Name\":\"Work\",\"Apps\":[]}")!;
        Assert.Null(scene.Widgets);
    }
}
