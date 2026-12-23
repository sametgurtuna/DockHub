using DockHub.Core.Design;
using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;
using DockHub.Core.Tray;
using DockHub.Platform;
using DockHub.UI.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace DockHub.Dock;

/// <summary>
/// Other apps' notification area icons at the dock's end, while DockHub has the taskbar's place: the ones the user
/// always wants to see, then an arrow that opens the rest. Clicks go to the app, which shows its own menu.
/// </summary>
internal sealed partial class DockWindow
{
    private const string TrayPrefix = "dockhub-tray:";
    public const string TrayMoreId = "dockhub-tray-more";

    private Flyout? _trayFlyout;

    /// <summary>Tray icons are the main dock's: one place for them, as on the taskbar.</summary>
    private bool HasTray => !IsBar && !IsSecondary;

    private void AddTray(List<(string Id, ItemKind Kind, DockItemNode? Node)> wanted)
    {
        if (!HasTray) return;
        foreach (var icon in _host.Tray.Shown) wanted.Add((TrayPrefix + icon.Key, ItemKind.Tray, null));
        if (_host.Tray.Rest.Count > 0) wanted.Add((TrayMoreId, ItemKind.TrayMore, null));
    }

    /// <summary>The icons changed: new ones and ones that left rebuild the dock's end, a new picture only draws.</summary>
    public void OnTrayChanged(bool sameIcons)
    {
        if (!HasTray) return;
        if (!sameIcons)
        {
            if (_host.Tray.Rest.Count == 0) _trayFlyout?.Hide();
            else if (_trayFlyout is { } open) open.Content = TrayGrid(open);
            SyncItems();
            return;
        }
        foreach (var item in _items)
            if (item.Kind == ItemKind.Tray && item.Content is Grid { Children: [Image image] }) image.Source = _host.Tray.ImageOf(TrayKey(item));
        if (_trayFlyout?.Content is FrameworkElement { Tag: Dictionary<string, Image> images })
            foreach (var (key, image) in images) image.Source = _host.Tray.ImageOf(key);
    }

    private static string TrayKey(DockItemView item) => item.Id[TrayPrefix.Length..];

    private FrameworkElement TrayMark(DockItemView item)
    {
        double size = Math.Round(Metrics.Icon * 0.45);
        var grid = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        grid.Children.Add(new Image { Width = size, Height = size, Stretch = Stretch.Uniform, Source = _host.Tray.ImageOf(TrayKey(item)) });
        return grid;
    }

    private FrameworkElement TrayMoreMark() => new FontIcon
    {
        Glyph = Edge switch { DockEdge.Top => Glyphs.Down, DockEdge.Left => Glyphs.ChevronRight, DockEdge.Right => Glyphs.ChevronLeft, _ => Glyphs.Up },
        FontFamily = IconFont,
        FontSize = Math.Round(Metrics.Icon * 0.28),
        Foreground = Brushes.Of(_palette.Text),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private string? TrayName(DockItemView item) => _host.Tray.NameOf(TrayKey(item));

    private void ClickTray(DockItemView item, TrayButton button)
    {
        string key = TrayKey(item);
        if (ScreenRectOf(item.Id) is { } r) _host.Tray.SetPlace(key, r);
        _host.Tray.Click(key, button);
    }

    /// <summary>The icons that don't fit the user's choice, in a small grid beyond the dock.</summary>
    private void OpenTrayMore(DockItemView item)
    {
        App.Current.EnsureControlResources();
        HideLabel();
        _trayFlyout?.Hide();
        var flyout = new Flyout { ShouldConstrainToRootBounds = false };
        flyout.Content = TrayGrid(flyout);
        _trayFlyout = flyout;
        _noActivate = false;
        WindowStyles.SetActivatable(Hwnd, true);
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_trayFlyout, flyout)) _trayFlyout = null;
            _noActivate = true;
            WindowStyles.SetActivatable(Hwnd, false);
            EndHover();
        };
        try
        {
            flyout.ShowAt(_hitArea, new FlyoutShowOptions { Position = GroupPoint(item), Placement = GroupPlacement });
        }
        catch (Exception e)
        {
            Log.Error("tray icons", e);
            _trayFlyout = null;
            _noActivate = true;
            WindowStyles.SetActivatable(Hwnd, false);
        }
    }

    /// <summary>Measurement: opens the rest of the icons; how many it shows, or -1 without an arrow.</summary>
    public int OpenTrayRest()
    {
        if (_items.Find(i => i.Kind == ItemKind.TrayMore) is not { } item) return -1;
        OpenTrayMore(item);
        return _host.Tray.Rest.Count;
    }

    /// <summary>Measurement: a click on an icon that is on the dock.</summary>
    public void PressTray(string key)
    {
        if (_items.Find(i => i.Id == TrayPrefix + key) is { } item) ClickTray(item, TrayButton.Left);
    }

    public void CloseTrayRest() => _trayFlyout?.Hide();

    private FrameworkElement TrayGrid(Flyout flyout)
    {
        const double cell = 40;
        var icons = _host.Tray.Rest;
        int columns = Math.Clamp((int)Math.Ceiling(Math.Sqrt(icons.Count)), 1, 6);
        var grid = new Grid();
        for (int i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(cell) });
        var images = new Dictionary<string, Image>();
        for (int i = 0; i < icons.Count; i++)
        {
            if (i % columns == 0) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(cell) });
            string key = icons[i].Key;
            var image = new Image { Width = 20, Height = 20, Stretch = Stretch.Uniform, Source = _host.Tray.ImageOf(key) };
            images[key] = image;
            var button = new Button
            {
                Content = image,
                Width = cell - 2,
                Height = cell - 2,
                Padding = new Thickness(0),
                Background = Brushes.Of(0x00000000),
                BorderThickness = new Thickness(0),
            };
            string name = _host.Tray.NameOf(key) ?? "";
            ToolTipService.SetToolTip(button, name);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
            button.Click += (_, _) => _host.Tray.Click(key, TrayButton.Left);
            button.RightTapped += (_, e) =>
            {
                e.Handled = true;
                _host.Tray.Click(key, TrayButton.Right);
            };
            Grid.SetColumn(button, i % columns);
            Grid.SetRow(button, i / columns);
            grid.Children.Add(button);
        }
        var panel = new StackPanel { Spacing = 4, Tag = images };
        panel.Children.Add(grid);
        var choose = new HyperlinkButton { Content = Strings.TrayChoose, Padding = new Thickness(6, 2, 6, 2), FontSize = TypeRamp.Caption + 1 };
        choose.Click += (_, _) =>
        {
            flyout.Hide();
            DockHub.Settings.SettingsWindow.Open(_host, "behavior");
        };
        panel.Children.Add(choose);
        return panel;
    }
}
