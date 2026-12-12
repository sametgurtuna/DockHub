using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Dock;
using CustomDock.Native;
using CustomDock.Services;

namespace CustomDock.Settings;

/// <summary>Settings › Windows and scenes: the drag zone layout of each display and the desktop scenes.</summary>
public partial class SettingsWindow
{
    private static readonly (ZoneLayout Layout, string Name)[] ZoneLayoutNames =
    {
        (ZoneLayout.Halves, "Two halves"),
        (ZoneLayout.Thirds, "Three columns"),
        (ZoneLayout.Quarters, "Four corners"),
        (ZoneLayout.Wide, "Wide center (1/4, 1/2, 1/4)"),
    };

    private void LoadZoneLayouts()
    {
        ZoneLayoutRows.Children.Clear();
        foreach (var monitor in MonitorHelper.GetAll())
        {
            var screen = Box.FromEdges(monitor.Bounds.Left, monitor.Bounds.Top, monitor.Bounds.Right, monitor.Bounds.Bottom);
            var current = _config.GetZoneLayout(monitor.DeviceName, screen);
            var combo = new ComboBox { Width = 230 };
            foreach (var (layout, name) in ZoneLayoutNames)
                combo.Items.Add(new ComboBoxItem { Content = L.T(name), Tag = layout, IsSelected = layout == current });
            string device = monitor.DeviceName;
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is ComboBoxItem { Tag: ZoneLayout layout }) _config.SetZoneLayout(device, layout);
            };
            ZoneLayoutRows.Children.Add(new SettingRow
            {
                Glyph = "",
                Header = L.T("Zones on {0}", monitor.DisplayName),
                Description = L.T("{0} × {1} pixels", screen.Width, screen.Height),
                Content = combo,
            });
        }
    }

    // ------------------------------------------------------------------ Scenes

    private static readonly (ScenePlace Place, string Name)[] ScenePlaceNames =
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

    private static readonly (SceneOthers Others, string Name)[] SceneOthersNames =
    {
        (SceneOthers.Leave, "Leave other windows"),
        (SceneOthers.Minimize, "Minimize other windows"),
        (SceneOthers.Close, "Close other windows"),
    };

    private bool _scenesWatched;

    private void OnSaveSceneClick(object sender, RoutedEventArgs e)
    {
        var scene = SceneService.Capture(L.T("Scene {0}", SceneService.All.Count + 1));
        if (scene.Apps.Count == 0)
        {
            ConfirmDialog.Show(L.T("No windows to save"), L.T("Open the apps of the scene first, put them where you want them, then save."),
                "\uE946", this, new DialogButton("ok", "OK", DialogButtonKind.Primary, IsCancel: true));
            return;
        }
        SceneService.Save(scene);
    }

    private void LoadScenes()
    {
        if (!_scenesWatched)
        {
            _scenesWatched = true;
            System.ComponentModel.PropertyChangedEventHandler changed = (_, e) =>
            {
                if (e.PropertyName == nameof(AppConfig.Scenes)) Dispatcher.BeginInvoke(LoadScenes);
            };
            _config.PropertyChanged += changed;
            Closed += (_, _) => _config.PropertyChanged -= changed;
        }
        SceneRows.Children.Clear();
        foreach (var scene in SceneService.All) SceneRows.Children.Add(SceneCard(scene));
    }

    /// <summary>A copy of a scene to change: saving a new object tells the config (and the shortcuts) it changed.</summary>
    private static Scene Copy(Scene scene) => new()
    {
        Id = scene.Id, Name = scene.Name, Others = scene.Others, Hotkey = scene.Hotkey,
        Apps = scene.Apps.Select(a => new SceneApp
        {
            Path = a.Path, Arguments = a.Arguments, Display = a.Display, Place = a.Place, X = a.X, Y = a.Y, Width = a.Width, Height = a.Height,
        }).ToList(),
    };

    private FrameworkElement SceneCard(Scene scene)
    {
        var panel = new StackPanel();
        var card = new Border
        {
            Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1), Child = panel,
        };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "SurfaceBorderBrush");

        // Name, Open and Delete.
        var header = new DockPanel { LastChildFill = true };
        var delete = new Button { Content = "\uE74D", Width = 32, Height = 32, Margin = new Thickness(6, 0, 0, 0), ToolTip = L.T("Delete") };
        delete.SetResourceReference(FontFamilyProperty, "IconFont");
        delete.Click += (_, _) => SceneService.Delete(scene.Id);
        DockPanel.SetDock(delete, System.Windows.Controls.Dock.Right);
        var open = new Button { Content = L.T("Open"), Margin = new Thickness(8, 0, 0, 0) };
        open.SetResourceReference(StyleProperty, "AccentButton");
        open.Click += (_, _) => { if (SceneService.Find(scene.Id) is { } current) SceneService.Open(current); };
        DockPanel.SetDock(open, System.Windows.Controls.Dock.Right);
        var name = new TextBox { Text = scene.Name, MinHeight = 32, VerticalContentAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
        name.LostFocus += (_, _) =>
        {
            string text = name.Text.Trim();
            if (text.Length == 0 || text == scene.Name) return;
            var changed = Copy(scene);
            changed.Name = text;
            SceneService.Save(changed);
        };
        header.Children.Add(delete);
        header.Children.Add(open);
        header.Children.Add(name);
        panel.Children.Add(header);

        // Other windows and the shortcut.
        var options = new WrapPanel { Margin = new Thickness(0, 10, 0, 4) };
        var others = new ComboBox { Width = 220, Margin = new Thickness(0, 0, 12, 6) };
        foreach (var (value, label) in SceneOthersNames)
            others.Items.Add(new ComboBoxItem { Content = L.T(label), Tag = value, IsSelected = value == scene.Others });
        others.SelectionChanged += (_, _) =>
        {
            if (others.SelectedItem is not ComboBoxItem { Tag: SceneOthers value } || value == scene.Others) return;
            var changed = Copy(scene);
            changed.Others = value;
            SceneService.Save(changed);
        };
        options.Children.Add(others);
        var hotkey = new HotkeyBox { Gesture = HotkeyGesture.Parse(scene.Hotkey), Margin = new Thickness(0, 0, 0, 6), ToolTip = L.T("Shortcut that opens the scene") };
        hotkey.GestureChanged += gesture =>
        {
            var changed = Copy(scene);
            changed.Hotkey = gesture?.ToString();
            SceneService.Save(changed);
        };
        options.Children.Add(hotkey);
        panel.Children.Add(options);
        if (App.Instance.Hotkeys?.FailedExtra.Contains($"scene {scene.Name}") == true)
            panel.Children.Add(Muted(L.T("This shortcut is already used by another app; choose a different one."), "DangerBrush"));

        // The apps and their places.
        for (int i = 0; i < scene.Apps.Count; i++)
        {
            int index = i;
            var app = scene.Apps[i];
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            var remove = new Button { Content = "\uE711", Width = 28, Height = 28, Margin = new Thickness(6, 0, 0, 0), ToolTip = L.T("Remove") };
            remove.SetResourceReference(FontFamilyProperty, "IconFont");
            remove.SetResourceReference(StyleProperty, "IconButton");
            remove.Click += (_, _) =>
            {
                var changed = Copy(scene);
                changed.Apps.RemoveAt(index);
                SceneService.Save(changed);
            };
            DockPanel.SetDock(remove, System.Windows.Controls.Dock.Right);
            var place = new ComboBox { Width = 200 };
            foreach (var (value, label) in ScenePlaceNames)
                place.Items.Add(new ComboBoxItem { Content = L.T(label), Tag = value, IsSelected = value == app.Place });
            place.SelectionChanged += (_, _) =>
            {
                if (place.SelectedItem is not ComboBoxItem { Tag: ScenePlace value } || value == app.Place) return;
                var changed = Copy(scene);
                changed.Apps[index].Place = value;
                SceneService.Save(changed);
            };
            DockPanel.SetDock(place, System.Windows.Controls.Dock.Right);
            var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            title.Children.Add(new TextBlock { Text = ItemRow.AppDisplayName(app.Path), TextTrimming = TextTrimming.CharacterEllipsis });
            title.Children.Add(Muted(DisplayLabel(app.Display) ?? Path.GetFileName(app.Path), "TextTertiaryBrush"));
            row.Children.Add(remove);
            row.Children.Add(place);
            row.Children.Add(title);
            panel.Children.Add(row);
        }
        if (scene.Apps.Count == 0) panel.Children.Add(Muted(L.T("No apps: save the desktop again with the apps open."), "TextTertiaryBrush"));
        return card;
    }

    private static string? DisplayLabel(string? device) =>
        device is null ? null : MonitorHelper.GetAll().FirstOrDefault(m => string.Equals(m.DeviceName, device, StringComparison.OrdinalIgnoreCase))?.DisplayName;

    private static TextBlock Muted(string text, string brush)
    {
        var block = new TextBlock { Text = text, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }
}
