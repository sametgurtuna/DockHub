using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using CustomDock.Core;

namespace CustomDock.Dock;

/// <summary>
/// The name of a dock item, shown in a small rounded label just past the icon on the screen side (above it on a
/// bottom dock, beside it on a side dock) instead of a plain tooltip under the mouse.
/// </summary>
internal static class DockLabel
{
    /// <summary>Room the label's template leaves around it for its shadow (see the DockLabel style).</summary>
    private const double ShadowPad = 10;

    private const double Gap = 6;

    private static readonly object Marker = new();

    /// <summary>Shows <paramref name="text"/> as the item's label; null or empty removes it.</summary>
    public static void Set(FrameworkElement owner, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            owner.ToolTip = null;
            return;
        }
        if (owner.ToolTip is ToolTip { Tag: var tag } existing && ReferenceEquals(tag, Marker))
        {
            existing.Content = text;
            return;
        }
        var tip = new ToolTip
        {
            Content = text,
            Tag = Marker,
            Placement = PlacementMode.Custom,
            CustomPopupPlacementCallback = (popup, target, _) => Place(owner, popup, target),
        };
        tip.SetResourceReference(FrameworkElement.StyleProperty, "DockLabel");
        owner.ToolTip = tip;
        ToolTipService.SetInitialShowDelay(owner, 250);
        ToolTipService.SetBetweenShowDelay(owner, 600);
        ToolTipService.SetShowDuration(owner, int.MaxValue);
    }

    private static CustomPopupPlacement[] Place(FrameworkElement owner, Size popup, Size target)
    {
        double centerX = (target.Width - popup.Width) / 2;
        double centerY = (target.Height - popup.Height) / 2;
        var point = DockWindow.EdgeAt(owner) switch
        {
            DockEdge.Top => new Point(centerX, target.Height + Gap - ShadowPad),
            DockEdge.Left => new Point(target.Width + Gap - ShadowPad, centerY),
            DockEdge.Right => new Point(-popup.Width - Gap + ShadowPad, centerY),
            _ => new Point(centerX, -popup.Height - Gap + ShadowPad),
        };
        return new[] { new CustomPopupPlacement(point, PopupPrimaryAxis.None) };
    }
}
