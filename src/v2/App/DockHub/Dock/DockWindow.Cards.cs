using DockHub.Core.Design;
using DockHub.UI.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DockHub.Dock;

/// <summary>
/// The cards widgets lie on, as in 1.x: a soft fill with a thin border that lights up under the pointer, in widths
/// that keep a rhythm. In the Seamless style there is no card, only a thin line between neighbors; a widget with a
/// color of its own (a sticky note) keeps it.
/// </summary>
internal sealed partial class DockWindow
{
    /// <summary>However much a widget's text asks for, its card stays shorter than this.</summary>
    private const double MostWidgetLength = 420;

    private DockItemView? _lit;

    private double CardLength(double width) => Cards.Length(width, Metrics.WidgetHeight, Shared.AlignWidgetWidths);

    private Border CardAround(DockItemView item, FrameworkElement content)
    {
        if (item.Card is { } old) old.Child = null;
        double side = Vertical ? 0 : Cards.Pad - 1;
        var card = item.Card = new Border
        {
            Child = content,
            CornerRadius = new CornerRadius(Cards.Corner),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(side, 0, side, 0),
            BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(160) },
        };
        StyleCard(item);
        return card;
    }

    private void StyleCard(DockItemView item)
    {
        if (item.Card is not { } card || item.Kind != ItemKind.Widget) return;
        bool lit = ReferenceEquals(item, _lit), seamless = Shared.SeamlessWidgets;
        uint fill, border;
        if (item.Widget?.Paper is { } paper)
        {
            fill = _palette.Paper(paper);
            if (seamless) fill = (fill & 0x00FFFFFF) | 0xD9000000;
            border = lit ? 0x66FFFFFFu : 0x26FFFFFFu;
        }
        else if (seamless) (fill, border) = (lit ? _palette.Fill : 0x00FFFFFFu, 0x00FFFFFFu);
        else (fill, border) = lit ? (_palette.CardHover, _palette.CardHoverBorder) : (_palette.Card, _palette.CardBorder);
        card.Background = Brushes.Of(fill);
        card.BorderBrush = Brushes.Of(border);
    }

    /// <summary>Seamless: a thin line between two widgets side by side.</summary>
    private void UpdateDividers()
    {
        for (int i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            bool wanted = Shared.SeamlessWidgets && item.Kind == ItemKind.Widget && item.Widget?.Paper is null
                && i + 1 < _items.Count && _items[i + 1].Kind == ItemKind.Widget && _items[i + 1].Widget?.Paper is null;
            if (item.Divider is { } old)
            {
                item.Inner.Children.Remove(old);
                item.Divider = null;
            }
            if (!wanted) continue;
            double inset = Math.Round(Metrics.WidgetHeight * 0.24), beyond = -Metrics.Gap / 2 - 0.5;
            item.Divider = new Border
            {
                Background = Brushes.Of(_palette.Separator),
                Width = Vertical ? double.NaN : 1,
                Height = Vertical ? 1 : double.NaN,
                HorizontalAlignment = Vertical ? HorizontalAlignment.Stretch : HorizontalAlignment.Right,
                VerticalAlignment = Vertical ? VerticalAlignment.Bottom : VerticalAlignment.Stretch,
                Margin = Vertical ? new Thickness(inset, 0, inset, beyond) : new Thickness(0, inset, beyond, inset),
            };
            item.Inner.Children.Add(item.Divider);
        }
    }

    /// <summary>The card under the pointer is a little brighter.</summary>
    private void LightCard(DockItemView? item)
    {
        if (item?.Kind != ItemKind.Widget || !Shared.HoverEffect) item = null;
        if (ReferenceEquals(item, _lit)) return;
        var before = _lit;
        _lit = item;
        if (before is not null) StyleCard(before);
        if (item is not null) StyleCard(item);
    }
}
