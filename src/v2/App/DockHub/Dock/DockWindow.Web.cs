using DockHub.Core.Design;
using DockHub.Core.Settings;
using DockHub.UI.Design;
using DockHub.Web;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace DockHub.Dock;

/// <summary>HTML widgets on the dock: the page takes clicks and the wheel itself, the dock still follows the pointer over it.</summary>
internal sealed partial class DockWindow
{
    private void HookWeb(DockItemView item)
    {
        // The page marks its pointer events as handled; the dock only looks (it stays out while hidden by itself).
        item.Container.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) => Hover(MainOf(e.GetCurrentPoint(_root).Position))), true);
        item.Container.AddHandler(UIElement.PointerEnteredEvent, new PointerEventHandler((_, e) => Hover(MainOf(e.GetCurrentPoint(_root).Position))), true);
        item.Container.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler((_, _) => EndHover()), true);
        item.Web!.MenuRequested += at =>
        {
            if (!_menuOpen) ShowMenu(item.Web.Element.TransformToVisual(_hitArea).TransformPoint(at), item);
        };
    }

    /// <summary>The page; on a side edge only a compact one fits, any other shows as an icon with its name.</summary>
    private void ShowWeb(DockItemView item, WebWidgetView web)
    {
        bool page = !Vertical || web.IsCompact;
        item.Container.IsHitTestVisible = page;
        if (page)
        {
            web.Element.Height = Math.Min(WebWidgetView.PageHeight, Metrics.WidgetHeight);
            web.Element.HorizontalAlignment = HorizontalAlignment.Center;
            web.Element.VerticalAlignment = VerticalAlignment.Center;
            // Moved only when it isn't there: a web view starts drawing again after each move.
            if (item.Card is null || !ReferenceEquals(item.Card.Child, web.Element)) item.Replace(CardAround(item, web.Element));
            return;
        }
        item.Replace(CardAround(item, new FontIcon
        {
            Glyph = Glyphs.Web,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(Glyphs.FontFamily),
            FontSize = Math.Round(Metrics.WidgetHeight * 0.45),
            Foreground = Brushes.Of(_palette.Text),
        }));
    }

    private void AddWebMenu(MenuFlyout menu, WebWidgetView page, DockItemNode node)
    {
        foreach (var (id, label) in page.Menu) menu.Items.Add(Item(label, () => page.PressMenu(id)));
        menu.Items.Add(Item(Strings.L("Reload"), page.Reload));
        menu.Items.Add(Item(Strings.L("Settings"), () => DockHub.Settings.SettingsWindow.OpenWebWidget(_host, node.Id)));
    }
}
