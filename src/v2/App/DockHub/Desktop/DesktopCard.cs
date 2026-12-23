using System.Text.Json.Nodes;
using DockHub.Core.Desktop;
using DockHub.Core.Design;
using DockHub.Core.Settings;
using DockHub.UI.Design;
using DockHub.UI.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DockHub.Desktop;

/// <summary>
/// One card on the desktop: a widget, or a stack of them with one in front. Small and medium cards show the widget's
/// dock view, larger; a large card shows its panel. The outer element is placed and lifted, the inner one wiggles.
/// </summary>
internal sealed class DesktopCard
{
    private const double Pad = 14, NaturalHeight = 44;

    private readonly AppHost _host;
    private readonly Border _frame = new();
    private readonly StackPanel _dots = new() { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
    private WidgetView? _view;
    private (string Id, DesktopSize Size, bool Panel)? _built;
    private DateTime? _turnedByHand;

    public DesktopCard(AppHost host, string key, IReadOnlyList<DockItemNode> members)
    {
        _host = host;
        Key = key;
        Members = members;
        Outer.Children.Add(Inner);
        Inner.Children.Add(_frame);
        Inner.Children.Add(_dots);
    }

    public string Key { get; }
    public Grid Outer { get; } = new();
    public Grid Inner { get; } = new();
    public IReadOnlyList<DockItemNode> Members { get; private set; }
    public DockItemNode Front => Members[FrontIndex];
    public int FrontIndex { get; private set; }
    public double X { get; set; } = double.NaN;
    public double Y { get; set; } = double.NaN;
    public double Width { get; private set; }
    public double Height { get; private set; }
    public bool Placed => !double.IsNaN(X) && !double.IsNaN(Y);
    public (double X, double Y, double W, double H) Rect => (X, Y, Width, Height);
    public bool HasPanel => _host.LastWidgetPanel(Front.Id) is not null;

    /// <summary>When a button in the card was last pressed: the tap that did it doesn't open the panel too.</summary>
    public DateTime Pressed { get; private set; }

    public event Action? OpenPanel;

    public void SetMembers(IReadOnlyList<DockItemNode> members)
    {
        Members = members;
        FrontIndex = Math.Max(0, members.ToList().FindIndex(m => m.StackFront));
        Build();
    }

    /// <summary>Draws the front widget (what it last sent); true when the card's size changed.</summary>
    public bool Build(bool restyle = false)
    {
        var palette = _host.Dock.Palette;
        var size = DesktopCells.Parse(Front.DesktopSize);
        var last = _host.LastWidgetView(Front.Id);
        var panel = size == DesktopSize.Large ? _host.LastWidgetPanel(Front.Id) : null;
        double width = last?.Width ?? 120;
        var (w, h) = size == DesktopSize.Natural ? (width + 2 * Pad, NaturalHeight + Pad) : DesktopCells.SizeOf(size);
        bool changed = w != Width || h != Height;
        (Width, Height) = (w, h);
        Outer.Width = Inner.Width = w;
        Outer.Height = Inner.Height = h;

        var built = (Front.Id, size, panel is not null);
        if (_view is null || _built != built)
        {
            _built = built;
            string id = Front.Id;
            _view = new WidgetView(interactive: true);
            _view.Pressed += (action, text) =>
            {
                Pressed = DateTime.UtcNow;
                if (action == Core.Protocol.View.OpenPanel) OpenPanel?.Invoke();
                else _host.PressWidget(id, action, text);
            };
            if (panel is not null)
            {
                _view.Element.Margin = new Thickness(Pad);
                _frame.Child = new ScrollViewer { Content = _view.Element, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            }
            else _frame.Child = new Viewbox { Child = _view.Element, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        }
        if (_frame.Child is Viewbox box)
        {
            double scale = size == DesktopSize.Natural ? 1 : DesktopCells.Fit(width, NaturalHeight, w - 2 * Pad, h - 2 * Pad);
            _view.Element.Width = width;
            _view.Element.Height = NaturalHeight;
            box.Width = width * scale;
            box.Height = NaturalHeight * scale;
        }
        if ((panel ?? last?.Root) is JsonObject tree) _view.Show(tree, palette);
        else if (restyle) _view.Restyle(palette);
        _frame.Opacity = last is null ? 0.5 : 1;

        var look = _host.Shared.DesktopWidgetLook;
        _frame.CornerRadius = new CornerRadius(_host.Shared.DesktopWidgetCorner);
        _frame.Background = Brushes.Of(look switch
        {
            DesktopWidgetLook.Solid => palette.Surface | 0xFF000000,
            DesktopWidgetLook.Clear => 0x01000000,
            _ => (palette.Surface & 0x00FFFFFF) | 0xB8000000,
        });
        _frame.BorderThickness = new Thickness(look == DesktopWidgetLook.Clear ? 0 : 1);
        _frame.BorderBrush = Brushes.Of(palette.Rim);
        Dots(palette);
        return changed;
    }

    public void Dim() => _frame.Opacity = 0.5;

    public void Turn(int direction)
    {
        if (Members.Count < 2) return;
        _turnedByHand = DateTime.Now;
        TurnTo(StackRules.Turn(FrontIndex, Members.Count, direction));
    }

    /// <summary>A smart stack shows what matters now, unless it was turned by hand a short while ago.</summary>
    public bool Rethink(DateTime now)
    {
        if (Members.Count < 2 || !Members[0].StackSmart) return false;
        int front = StackRules.PickFront(Members.Select(m => StackRules.TimeScore(m.Widget ?? "", now)).ToList(), FrontIndex, now, _turnedByHand);
        if (front == FrontIndex) return false;
        TurnTo(front);
        return true;
    }

    private void TurnTo(int index)
    {
        FrontIndex = index;
        for (int i = 0; i < Members.Count; i++) Members[i].StackFront = i == index;
        Build();
        DockHub.UI.Motion.Appear.Rise(_frame, _host.Dock.Motion, new System.Numerics.Vector2(0, 1));
    }

    private void Dots(Palette palette)
    {
        _dots.Children.Clear();
        if (Members.Count < 2) return;
        for (int i = 0; i < Members.Count; i++)
            _dots.Children.Add(new Border { Width = 5, Height = 5, CornerRadius = new CornerRadius(2.5), Background = Brushes.Of(palette.Text), Opacity = i == FrontIndex ? 1 : 0.35 });
    }

    /// <summary>Whether a tap here is the widget's own button.</summary>
    public bool OnButton(Windows.Foundation.Point inView) => _view?.ActionAt(inView) is not null;

    public FrameworkElement? ViewElement => _view?.Element;
}
