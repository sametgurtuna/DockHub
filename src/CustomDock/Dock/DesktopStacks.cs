using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using CustomDock.Controls;
using CustomDock.Core;

namespace CustomDock.Dock;

/// <summary>Desktop widget stacks: joining, leaving, moving and the smart setting (see <see cref="StackRules"/>).</summary>
internal static class DesktopStacks
{
    public static List<DockItem> Members(string? stackId) => stackId is null
        ? new()
        : AppServices.Config.Items.Where(i => i.StackId == stackId && WidgetDisplays.IsOnDesktop(i)).ToList();

    /// <summary>Drops <paramref name="item"/> on <paramref name="target"/>'s card: they share it from now on, the new one in front.</summary>
    public static void Join(DockItem item, DockItem target)
    {
        string id = target.StackId ?? DockItem.NewId();
        target.StackId = id;
        bool smart = Members(id).Any(m => m.StackSmart);
        foreach (var member in Members(id)) member.StackFront = false;
        item.StackId = id;
        item.StackFront = true;
        item.StackSmart = smart;
        item.Surface = DockItem.DesktopSurface;
        item.Display = target.Display;
        item.DesktopX = target.DesktopX;
        item.DesktopY = target.DesktopY;
        item.DesktopSize = target.DesktopSize ?? DesktopCells.Format(DesktopSize.Medium);
        target.DesktopSize ??= item.DesktopSize;
    }

    /// <summary>Takes a widget out of its stack, to the first free spot; a stack of one is no stack.</summary>
    public static void Leave(DockItem item)
    {
        string? id = item.StackId;
        item.StackId = null;
        item.StackFront = false;
        item.StackSmart = false;
        item.DesktopX = item.DesktopY = null;
        var rest = Members(id);
        if (rest.Count == 1)
        {
            rest[0].StackId = null;
            rest[0].StackFront = false;
            rest[0].StackSmart = false;
        }
        else if (rest.Count > 1 && !rest.Any(m => m.StackFront)) rest[0].StackFront = true;
        AppServices.ConfigService.ScheduleSave();
        AppServices.Config.NotifyItemsChanged();
    }

    public static void SetSmart(string stackId, bool smart)
    {
        foreach (var member in Members(stackId)) member.StackSmart = smart;
        AppServices.ConfigService.ScheduleSave();
        AppServices.Config.NotifyItemsChanged();
    }
}

/// <summary>
/// One card on the desktop that holds several widgets: the wheel (or a click on the dots) turns to the next; a smart
/// stack turns by itself. Only the front widget shows.
/// </summary>
internal sealed class DesktopStackView : Grid
{
    private readonly StackPanel _dots = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, -12, 0) };
    private readonly Grid _cards = new();
    private DateTime? _turnedByHand;

    // Each card sits in a frame of its own: the stack hides frames, and the card keeps its own visibility (a widget
    // that has nothing to show hides itself).
    private readonly Dictionary<WidgetItemView, Border> _frames = new();

    public DesktopStackView(string stackId)
    {
        StackId = stackId;
        Children.Add(_cards);
        Children.Add(_dots);
        Background = Brushes.Transparent;
        MouseWheel += (_, e) =>
        {
            // A list that scrolls takes the wheel first; at its end, or over a card without one, the stack turns.
            if (e.Handled || Cards.Count < 2) return;
            e.Handled = true;
            Turn(e.Delta < 0 ? 1 : -1);
        };
    }

    public string StackId { get; }

    public List<WidgetItemView> Cards { get; } = new();

    public int Front { get; private set; }

    /// <summary>Shows exactly these cards, in this order (the one marked in front, in front).</summary>
    public void SetCards(IReadOnlyList<WidgetItemView> cards)
    {
        foreach (var gone in Cards.Where(c => !cards.Contains(c)).ToList())
        {
            if (_frames.Remove(gone, out var frame))
            {
                if (ReferenceEquals(frame.Child, gone)) frame.Child = null;
                _cards.Children.Remove(frame);
            }
        }
        foreach (var card in cards.Where(c => !Cards.Contains(c)))
        {
            if (card.Parent is Panel old) old.Children.Remove(card);
            else if (card.Parent is Border oldFrame) oldFrame.Child = null;
            var frame = new Border { Child = card };
            _frames[card] = frame;
            _cards.Children.Add(frame);
        }
        Cards.Clear();
        Cards.AddRange(cards);
        int front = Cards.FindIndex(c => c.Item.StackFront);
        Show(front < 0 ? 0 : front, animate: false);
    }

    public void Turn(int direction)
    {
        _turnedByHand = DateTime.Now;
        Show(StackRules.Turn(Front, Cards.Count, direction), animate: true);
        Save();
    }

    /// <summary>A smart stack: in front, what matters now (checked once a minute).</summary>
    public void Rethink(DateTime now)
    {
        if (Cards.Count < 2 || !Cards[0].Item.StackSmart) return;
        var scores = Cards.Select(c =>
        {
            try { return c.Widget.Relevance(now); }
            catch { return 0; }
        }).ToList();
        int front = StackRules.PickFront(scores, Front, now, _turnedByHand);
        if (front == Front) return;
        Show(front, animate: true);
        Save();
    }

    private void Save()
    {
        for (int i = 0; i < Cards.Count; i++) Cards[i].Item.StackFront = i == Front;
        AppServices.ConfigService.ScheduleSave();
    }

    private void Show(int front, bool animate)
    {
        Front = Math.Clamp(front, 0, Math.Max(0, Cards.Count - 1));
        for (int i = 0; i < Cards.Count; i++)
        {
            var frame = _frames[Cards[i]];
            bool shown = i == Front;
            frame.Visibility = shown ? Visibility.Visible : Visibility.Hidden;
            if (shown && animate && !Motion.IsReduced)
            {
                var move = new TranslateTransform(0, 14);
                frame.RenderTransform = move;
                move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase() });
                frame.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
            }
        }
        BuildDots();
    }

    private void BuildDots()
    {
        _dots.Children.Clear();
        if (Cards.Count < 2) return;
        for (int i = 0; i < Cards.Count; i++)
        {
            int index = i;
            var dot = new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(0, 2, 0, 2),
                Opacity = i == Front ? 1 : 0.4,
                Cursor = Cursors.Hand,
                ToolTip = Cards[i].Widget.Descriptor.Name,
            };
            dot.SetResourceReference(Border.BackgroundProperty, "TextPrimaryBrush");
            dot.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                _turnedByHand = DateTime.Now;
                Show(index, animate: true);
                Save();
            };
            _dots.Children.Add(dot);
        }
    }
}
