using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CustomDock.Core;
using CustomDock.Dock;

namespace CustomDock.Widgets;

/// <summary>
/// A button that opens and closes the control center, for anywhere a widget can go: the dock, the top bar, a folder
/// or the desktop. The panel opens next to it.
/// </summary>
public sealed class ControlCenterWidget : WidgetBase
{
    public const string Icon = "M4,7 H14 M18,7 H20 M16,5 V9 M4,17 H6 M10,17 H20 M8,15 V19";

    public ControlCenterWidget()
    {
        Background = System.Windows.Media.Brushes.Transparent;
        Cursor = Cursors.Hand;
        var (disc, _) = WidgetUi.IconDisc("\\uE9E9", "TextPrimaryBrush");
        Content = new Border { Name = "Layout_icon", Child = disc, Background = System.Windows.Media.Brushes.Transparent };
        ToolTip = L.T("Control center");
        MouseLeftButtonUp += (_, e) =>
        {
            if (DockDragHelper.JustDragged || IsPreview) return;
            e.Handled = true;
            ControlCenterWindow.Toggle(this);
        };
    }

    public override bool OnCompactClick()
    {
        if (!IsPreview) ControlCenterWindow.Toggle(this);
        return true;
    }

    public override void AddContextMenuItems(ItemCollection items)
        => items.Add(DockMenu.Item(L.T("Control center"), "\\uE9E9", () => ControlCenterWindow.Toggle(this)));
}
