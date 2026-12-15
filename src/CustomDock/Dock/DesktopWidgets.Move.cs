using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Native;

namespace CustomDock.Dock;

/// <summary>
/// Moving desktop widgets: a dragged card follows the pointer, anywhere on the display (Alt: without lining up with the
/// others); let go over another card or an icon, it goes to the nearest free spot. Dragged onto the dock it becomes a
/// drag and drop, as from the desktop before 1.5.1. In edit mode the selected card moves with the arrow keys.
/// </summary>
internal sealed partial class DesktopWidgetsWindow
{
    private sealed class Moving(FrameworkElement holder, WidgetItemView card, Vector offset, double startX, double startY, Effect? effect)
    {
        public FrameworkElement Holder { get; } = holder;
        public WidgetItemView Card { get; } = card;
        /// <summary>From the card's top left corner to the pointer.</summary>
        public Vector Offset { get; } = offset;
        public double StartX { get; } = startX;
        public double StartY { get; } = startY;
        public Effect? Effect { get; } = effect;
    }

    private readonly Canvas _guides = new() { IsHitTestVisible = false };
    private Moving? _move;
    private FrameworkElement? _selected;

    private void HookMoving()
    {
        PreviewMouseMove += (_, e) =>
        {
            if (_move is null) return;
            e.Handled = true;
            if (e.LeftButton != MouseButtonState.Pressed) EndMove(commit: true);
            else Follow(e.GetPosition(_canvas));
        };
        PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_move is null) return;
            e.Handled = true;
            EndMove(commit: true);
        };
        LostMouseCapture += (_, _) =>
        {
            if (_move is not null) EndMove(commit: true);
        };
        // In edit mode a click picks the card the arrow keys move.
        PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (!_editing || HolderOf(e.OriginalSource as DependencyObject) is not { } holder || ReferenceEquals(holder, _selected)) return;
            _selected = holder;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, BuildEditLayer);
        };
        PreviewKeyDown += (_, e) =>
        {
            if (!_editing || _move is not null) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Tab)
            {
                var all = Holders().Where(h => h.Visibility == Visibility.Visible).ToList();
                if (all.Count == 0) return;
                int index = _selected is null ? -1 : all.IndexOf(_selected);
                int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1;
                _selected = all[((index + step) % all.Count + all.Count) % all.Count];
                BuildEditLayer();
                e.Handled = true;
                return;
            }
            (int dx, int dy) = key switch
            {
                Key.Left => (-1, 0),
                Key.Right => (1, 0),
                Key.Up => (0, -1),
                Key.Down => (0, 1),
                _ => (0, 0),
            };
            if ((dx, dy) == (0, 0) || _selected is null || !Holders().Contains(_selected)) return;
            e.Handled = true;
            double left = Canvas.GetLeft(_selected), top = Canvas.GetTop(_selected);
            if (double.IsNaN(left) || double.IsNaN(top)) return;
            var (x, y) = DesktopLayout.Nudge(left, top, dx, dy, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift),
                _selected.ActualWidth, _selected.ActualHeight, ActualWidth, ActualHeight);
            Canvas.SetLeft(_selected, x);
            Canvas.SetTop(_selected, y);
            Save(_selected, x, y);
            BuildEditLayer();
        };
    }

    /// <summary>
    /// Starts moving <paramref name="card"/> (or the stack it is in) with the pointer; false when it can't be moved here,
    /// and the card is then dragged and dropped instead.
    /// </summary>
    public bool BeginMove(WidgetItemView card, MouseEventArgs e)
    {
        if (_move is not null) return true;
        if (Holder(card.Item) is not { } holder || !ReferenceEquals(holder.Parent, _canvas)) return false;
        double left = Canvas.GetLeft(holder), top = Canvas.GetTop(holder);
        if (double.IsNaN(left) || double.IsNaN(top)) return false;

        _move = new Moving(holder, card, e.GetPosition(_canvas) - new Point(left, top), left, top, holder.Effect);
        if (_editing) _selected = holder;
        _editLayer.Visibility = Visibility.Collapsed;
        Panel.SetZIndex(holder, 100);
        Lift(holder, true);
        if (!CaptureMouse())
        {
            EndMove(commit: false);
            return false;
        }
        return true;
    }

    private void Follow(Point pointer)
    {
        if (_move is not { } move) return;
        if (OverDock())
        {
            HandToDock();
            return;
        }
        var holder = move.Holder;
        double width = holder.ActualWidth, height = holder.ActualHeight;
        var (x, y) = DesktopLayout.Clamp(pointer.X - move.Offset.X, pointer.Y - move.Offset.Y, width, height, ActualWidth, ActualHeight);
        bool free = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_MENU) & 0x8000) != 0;
        var lined = free ? new Alignment(x, y, null, null) : DesktopLayout.Align(x, y, width, height, ActualWidth, ActualHeight, OtherRects(holder));
        (x, y) = DesktopLayout.Clamp(lined.X, lined.Y, width, height, ActualWidth, ActualHeight);
        Canvas.SetLeft(holder, x);
        Canvas.SetTop(holder, y);
        ShowGuides(lined.GuideX, lined.GuideY);
    }

    /// <summary>
    /// Ends a move: committed, the card stays where it was let go (the nearest free spot if something is there);
    /// cancelled, it goes back.
    /// </summary>
    private void EndMove(bool commit)
    {
        if (_move is not { } move) return;
        _move = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        ShowGuides(null, null);
        var holder = move.Holder;
        Lift(holder, false, move.Effect);
        Panel.SetZIndex(holder, 0);

        double x = move.StartX, y = move.StartY;
        if (commit)
        {
            double left = Canvas.GetLeft(holder), top = Canvas.GetTop(holder);
            var taken = IconAreas();
            taken.AddRange(OtherRects(holder));
            (x, y) = DesktopLayout.NearestFree(left, top, holder.ActualWidth, holder.ActualHeight, ActualWidth, ActualHeight, taken);
            SlideTo(holder, left, top, x, y);
            if (x != move.StartX || y != move.StartY) Save(holder, x, y);
            DockDragHelper.MarkDragged(Dispatcher);
        }
        else
        {
            Canvas.SetLeft(holder, x);
            Canvas.SetTop(holder, y);
        }
        if (_editing)
        {
            _editLayer.Visibility = Visibility.Visible;
            Wiggle(holder, true);
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, BuildEditLayer);
        }
    }

    /// <summary>Over the dock: the card goes back to its place and the rest is a drag and drop, which the dock takes.</summary>
    private void HandToDock()
    {
        if (_move is not { } move) return;
        EndMove(commit: false);
        DockDragHelper.Run(move.Card, DockDragHelper.StringData(DockDragHelper.ItemFormat, move.Card.Item.Id));
    }

    private static bool OverDock()
    {
        if (!NativeMethods.GetCursorPos(out var pointer)) return false;
        foreach (var dock in Application.Current.Windows.OfType<DockWindow>())
        {
            if (!dock.IsVisible) continue;
            var hwnd = new WindowInteropHelper(dock).Handle;
            if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out var r)) continue;
            if (pointer.X >= r.Left && pointer.X < r.Right && pointer.Y >= r.Top && pointer.Y < r.Bottom) return true;
        }
        return false;
    }

    /// <summary>Held: a little bigger, with a deeper shadow (neither when motion is reduced).</summary>
    private static void Lift(FrameworkElement holder, bool up, Effect? restore = null)
    {
        if (Motion.IsReduced)
        {
            if (!up) holder.Effect = restore;
            return;
        }
        if (up)
        {
            var scale = new ScaleTransform(1, 1);
            holder.RenderTransformOrigin = new Point(0.5, 0.5);
            holder.RenderTransform = scale;
            Motion.Scale(scale, 1.04, 120);
            holder.Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 8, Direction = 270, Opacity = 0.35, Color = Colors.Black };
        }
        else
        {
            if (holder.RenderTransform is ScaleTransform scale) Motion.Scale(scale, 1, 160);
            holder.Effect = restore;
        }
    }

    /// <summary>To its spot with a little spring (at once when motion is reduced).</summary>
    private static void SlideTo(FrameworkElement holder, double fromX, double fromY, double x, double y)
    {
        Canvas.SetLeft(holder, x);
        Canvas.SetTop(holder, y);
        if (Motion.IsReduced || (fromX == x && fromY == y)) return;
        var ease = new BackEase { Amplitude = 0.25, EasingMode = EasingMode.EaseOut };
        var time = TimeSpan.FromMilliseconds(240);
        holder.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(fromX, x, time) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        holder.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(fromY, y, time) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }

    /// <summary>Stores the corner of a card, or of every widget in its stack.</summary>
    private void Save(FrameworkElement holder, double x, double y)
    {
        if (ItemOf(holder) is not { } item) return;
        var members = item.StackId is null ? new List<DockItem> { item } : DesktopStacks.Members(item.StackId);
        foreach (var member in members)
        {
            member.Display = _device;
            member.DesktopX = x;
            member.DesktopY = y;
        }
        AppServices.ConfigService.ScheduleSave();
    }

    /// <summary>The other cards on this display.</summary>
    private List<(double X, double Y, double W, double H)> OtherRects(FrameworkElement? except) =>
        Holders().Where(h => !ReferenceEquals(h, except) && h.Visibility == Visibility.Visible && h.ActualWidth > 0
                && !double.IsNaN(Canvas.GetLeft(h)) && !double.IsNaN(Canvas.GetTop(h)))
            .Select(h => (Canvas.GetLeft(h), Canvas.GetTop(h), h.ActualWidth, h.ActualHeight)).ToList();

    /// <summary>The card or stack on the canvas that <paramref name="source"/> is part of.</summary>
    private FrameworkElement? HolderOf(DependencyObject? source)
    {
        for (var d = source; d is not null; d = VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d))
        {
            if (d is FrameworkElement element && ReferenceEquals(element.Parent, _canvas) && element is WidgetItemView or DesktopStackView)
                return element;
            if (ReferenceEquals(d, _canvas)) return null;
        }
        return null;
    }

    private void ShowGuides(double? x, double? y)
    {
        _guides.Children.Clear();
        if (x is { } gx) _guides.Children.Add(Guide(gx, 0, 1, ActualHeight));
        if (y is { } gy) _guides.Children.Add(Guide(0, gy, ActualWidth, 1));
    }

    private static Border Guide(double x, double y, double width, double height)
    {
        var line = new Border { Width = width, Height = height, Opacity = 0.8 };
        line.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        Canvas.SetLeft(line, x);
        Canvas.SetTop(line, y);
        return line;
    }

    private static Border SelectionFrame(double left, double top, double width, double height)
    {
        var frame = new Border
        {
            Width = width + 8,
            Height = height + 8,
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(16),
            IsHitTestVisible = false,
        };
        frame.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        Canvas.SetLeft(frame, left - 4);
        Canvas.SetTop(frame, top - 4);
        return frame;
    }
}
