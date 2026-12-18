using DockHub.Core.Apps;
using DockHub.Core.Design;
using DockHub.Core.Diagnostics;
using DockHub.Core.Motion;
using DockHub.Core.Settings;
using DockHub.Platform;
using DockHub.UI.Design;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace DockHub.Dock;

/// <summary>
/// A group opens as a grid of its apps beyond the dock, as 1.x's group window did: a click starts one (or brings it
/// forward when it runs) and closes the grid. The grid is a flyout, so it draws outside the dock's small window.
/// </summary>
internal sealed partial class DockWindow
{
    private const double GroupCell = 84;
    private const double GroupIconSize = 40;

    private Flyout? _groupFlyout;

    /// <summary>The group open now (measurement), or null.</summary>
    public string? OpenGroupName { get; private set; }

    private void OpenGroup(DockItemView item)
    {
        if (item.Node is not { } node) return;
        var children = node.Children.Where(c => c.Kind == DockItemKind.App && !string.IsNullOrWhiteSpace(c.Path)).ToList();
        if (children.Count == 0)
        {
            Hop(item, 1);
            return;
        }
        App.Current.EnsureControlResources();
        HideLabel();
        _groupFlyout?.Hide();

        var flyout = new Flyout { ShouldConstrainToRootBounds = false };
        flyout.Content = GroupGrid(item, node, children, flyout);
        _groupFlyout = flyout;
        OpenGroupName = node.GroupName ?? node.Name ?? "";

        _noActivate = false;
        WindowStyles.SetActivatable(Hwnd, true);
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_groupFlyout, flyout))
            {
                _groupFlyout = null;
                OpenGroupName = null;
            }
            _noActivate = true;
            WindowStyles.SetActivatable(Hwnd, false);
            EndHover();
        };
        try
        {
            flyout.ShowAt(_hitArea, new FlyoutShowOptions { Position = GroupPoint(item), Placement = GroupPlacement });
            Log.Info($"group opened: {children.Count} apps");
        }
        catch (Exception e)
        {
            Log.Error("group", e);
            _groupFlyout = null;
            OpenGroupName = null;
            _noActivate = true;
            WindowStyles.SetActivatable(Hwnd, false);
        }
    }

    /// <summary>Measurement: opens the first group on the dock; false if there is none.</summary>
    public bool OpenFirstGroup()
    {
        var group = _items.FirstOrDefault(i => i.Kind == ItemKind.Group && !double.IsNaN(i.Pos.Value));
        if (group is null) return false;
        OpenGroup(group);
        return _groupFlyout is not null;
    }

    public void CloseGroup() => _groupFlyout?.Hide();

    /// <summary>Away from the screen edge.</summary>
    private FlyoutPlacementMode GroupPlacement => Edge switch
    {
        DockEdge.Top => FlyoutPlacementMode.Bottom,
        DockEdge.Left => FlyoutPlacementMode.Right,
        DockEdge.Right => FlyoutPlacementMode.Left,
        _ => FlyoutPlacementMode.Top,
    };

    /// <summary>The middle of the item's side away from the edge, in the hit area's coordinates.</summary>
    private Point GroupPoint(DockItemView item)
    {
        var m = Metrics;
        var (w, h) = WindowDip;
        var (ax, ay) = DockGeometry.Anchor(Edge, w, h);
        double center = item.Pos.Value + item.Offset + item.Length / 2;
        var tip = DockGeometry.Place(Edge, center, 0, BarCross + m.Thickness + 4, 0);
        return new Point(ax + tip.X - Canvas.GetLeft(_hitArea), ay + tip.Y - Canvas.GetTop(_hitArea));
    }

    private FrameworkElement GroupGrid(DockItemView item, DockItemNode node, List<DockItemNode> children, Flyout flyout)
    {
        int columns = Math.Clamp((int)Math.Ceiling(Math.Sqrt(children.Count)), 2, 5);
        var grid = new Grid { ColumnSpacing = 2, RowSpacing = 2 };
        for (int c = 0; c < Math.Min(columns, children.Count); c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        int rows = (children.Count + columns - 1) / columns;
        for (int r = 0; r < rows; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < children.Count; i++)
        {
            var cell = GroupCellFor(item, node, children[i], flyout);
            Grid.SetColumn(cell, i % columns);
            Grid.SetRow(cell, i / columns);
            grid.Children.Add(cell);
        }

        var panel = new StackPanel { Spacing = 6 };
        string title = node.GroupName ?? node.Name ?? "";
        if (title.Length > 0)
            panel.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = TypeRamp.Title,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(6, 0, 6, 2),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = columns * GroupCell,
            });
        panel.Children.Add(grid);
        return panel;
    }

    private Button GroupCellFor(DockItemView groupItem, DockItemNode group, DockItemNode child, Flyout flyout)
    {
        var running = RunningOfChild(group, child);
        var image = new Image { Width = GroupIconSize, Height = GroupIconSize, Stretch = Stretch.Uniform };
        _ = SetImageAsync(image, child.Path!, (int)Math.Round(GroupIconSize * DpiScale));
        var mark = new Ellipse
        {
            Width = 4,
            Height = 4,
            Fill = Brushes.Of(_palette.Indicator),
            Opacity = running is null ? 0 : 1,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var name = new TextBlock
        {
            Text = (!string.IsNullOrWhiteSpace(child.Name) ? child.Name : NameOfPath(child.Path, running)) ?? "",
            FontSize = TypeRamp.Caption + 1,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 2,
            Width = GroupCell - 12,
        };
        var content = new StackPanel { Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(image);
        content.Children.Add(mark);
        content.Children.Add(name);
        var button = new Button
        {
            Content = content,
            Width = GroupCell,
            Padding = new Thickness(4, 8, 4, 6),
            Background = Brushes.Of(0x00000000),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
        };
        ToolTipService.SetToolTip(button, child.Path);
        button.Click += (_, _) =>
        {
            flyout.Hide();
            if (running is not null && !ShiftDown) PressRunning(groupItem, running);
            else if (ShellLaunch.Start(child.Path!, child.Arguments)) Hop(groupItem, 1);
        };
        return button;
    }

    /// <summary>The running app a group's member stands for, by the same keys as a pin's.</summary>
    private RunningApp? RunningOfChild(DockItemNode group, DockItemNode child)
    {
        if (_running.Apps.Count == 0) return null;
        var keys = KeysOf(group.Id + "/" + child.Id, child);
        return _running.Apps.FirstOrDefault(app => app.Keys.Any(k => keys.Contains(k, StringComparer.OrdinalIgnoreCase)));
    }
}
