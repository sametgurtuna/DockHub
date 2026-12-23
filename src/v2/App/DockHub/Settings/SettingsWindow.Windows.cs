using DockHub.Core.Design;
using DockHub.Core.Input;
using DockHub.Core.Scenes;
using DockHub.Core.Windowing;
using DockHub.Platform;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DockHub.Settings;

/// <summary>1.x's Settings › Windows and scenes: drag zones, the stage manager and the desktop scenes.</summary>
internal sealed partial class SettingsWindow
{
    private static readonly (ScenePlace Place, string Name)[] ScenePlaces =
    {
        (ScenePlace.Saved, "Where it was saved"),
        (ScenePlace.Maximized, "Maximized"),
        (ScenePlace.LeftHalf, "Left half"),
        (ScenePlace.RightHalf, "Right half"),
        (ScenePlace.LeftThird, "Left third"),
        (ScenePlace.MiddleThird, "Middle third"),
        (ScenePlace.RightThird, "Right third"),
        (ScenePlace.LeftTwoThirds, "Left two thirds"),
        (ScenePlace.RightTwoThirds, "Right two thirds"),
        (ScenePlace.TopLeft, "Top left corner"),
        (ScenePlace.TopRight, "Top right corner"),
        (ScenePlace.BottomLeft, "Bottom left corner"),
        (ScenePlace.BottomRight, "Bottom right corner"),
        (ScenePlace.Center, "Centered"),
    };

    private string? _sceneNote;

    private void WindowsPage(StackPanel p)
    {
        p.Children.Add(Header(Strings.L("Windows and scenes")));
        // 1.x's drag zones: on or off, and a layout for each display.
        p.Children.Add(_kit.Heading(Strings.Dragging));
        p.Children.Add(Row(Strings.DragZones, Strings.DragZonesHint, Toggle(!Shared.DragZonesOff, on => Shared.DragZonesOff = !on)));
        var displays = Displays.All();
        for (int i = 0; i < displays.Count; i++)
        {
            var display = displays[i];
            var screen = ScreenBox.FromEdges(display.Bounds.Left, display.Bounds.Top, display.Bounds.Right, display.Bounds.Bottom);
            string device = display.Device;
            p.Children.Add(Row(Strings.ZonesOn(Strings.DisplayNumber(i + 1, display.Primary)), Strings.Pixels(screen.Width, screen.Height),
                Choice(Shared.ZoneLayoutFor(device, screen), [
                    (ZoneLayout.Halves, Strings.TwoHalves), (ZoneLayout.Thirds, Strings.ThreeColumns),
                    (ZoneLayout.Quarters, Strings.FourCorners), (ZoneLayout.Wide, Strings.WideCenter)],
                    v => Shared.SetZoneLayout(device, v))));
        }
        p.Children.Add(_kit.Heading(Strings.L("Stage manager")));
        p.Children.Add(Row(Strings.L("Stage manager"), Strings.L("The app in front stays on the screen, the others wait in a strip on the left edge."),
            Toggle(Shared.StageManager, on => Shared.StageManager = on)));

        p.Children.Add(_kit.Heading(Strings.L("Scenes")));
        p.Children.Add(Row(Strings.L("Save this desktop as a scene"),
            Strings.L("Keeps the open apps, their displays and places. Opening the scene later starts what isn't running and puts every window back. Also from the Start menu's search: type scene."),
            Button(Strings.L("Save"), () =>
            {
                var scene = _host.Scenes.Capture(Strings.L("Scene {0}", Shared.Scenes.Count + 1));
                _sceneNote = scene.Apps.Count == 0 ? Strings.L("Open the apps of the scene first, put them where you want them, then save.") : null;
                if (scene.Apps.Count > 0) Write(() => Shared.SaveScene(scene));
                Build();
            })));
        if (_sceneNote is not null) p.Children.Add(_kit.Note(_sceneNote));
        foreach (var scene in Shared.Scenes) p.Children.Add(SceneCard(scene));
    }

    private Border SceneCard(Scene scene)
    {
        void Save() => Write(() => Shared.SaveScene(scene));
        var name = TextField(scene.Name, v =>
        {
            if (v.Trim().Length == 0) return;
            scene.Name = v.Trim();
            Shared.SaveScene(scene);
        });
        var open = Button(Strings.L("Open"), () => _host.Scenes.Open(scene.Id));
        var remove = IconButton(Glyphs.Remove, Strings.Remove, true, () =>
        {
            Write(() => Shared.RemoveScene(scene.Id));
            Build();
        });
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { name, open, remove } };

        var others = Choice(scene.Others, new[]
        {
            (SceneOthers.Leave, Strings.L("Leave other windows")),
            (SceneOthers.Minimize, Strings.L("Minimize other windows")),
            (SceneOthers.Close, Strings.L("Close other windows")),
        }, v => { scene.Others = v; Shared.SaveScene(scene); });
        var hotkey = RecordButton(() => Hotkey.Parse(scene.Hotkey), h => { scene.Hotkey = h?.ToString(); Shared.SaveScene(scene); });
        ToolTipService.SetToolTip(hotkey, Strings.L("Shortcut that opens the scene"));
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { others, hotkey } };

        var card = new StackPanel { Spacing = 8, Children = { head, line } };
        foreach (var app in scene.Apps)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = _kit.Text(Path.GetFileNameWithoutExtension(app.Path));
            ToolTipService.SetToolTip(label, app.Path);
            var place = Choice(app.Place, ScenePlaces.Select(s => (s.Place, Strings.L(s.Name))).ToArray(), v => { app.Place = v; Shared.SaveScene(scene); });
            var drop = IconButton(Glyphs.Close, Strings.Remove, scene.Apps.Count > 1, () =>
            {
                scene.Apps.Remove(app);
                Save();
                Build();
            });
            Grid.SetColumn(place, 1);
            Grid.SetColumn(drop, 2);
            row.Children.Add(label);
            row.Children.Add(place);
            row.Children.Add(drop);
            card.Children.Add(row);
        }
        return _kit.Card(card);
    }
}
