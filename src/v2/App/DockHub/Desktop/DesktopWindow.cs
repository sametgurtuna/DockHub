using System.Numerics;
using DockHub.Core.Design;
using DockHub.Core.Desktop;
using DockHub.Core.Diagnostics;
using DockHub.Core.Motion;
using DockHub.Core.Settings;
using DockHub.Platform;
using DockHub.UI.Design;
using DockHub.UI.Glass;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using VirtualKey = Windows.System.VirtualKey;
using VirtualKeyModifiers = Windows.System.VirtualKeyModifiers;

namespace DockHub.Desktop;

/// <summary>
/// One display's desktop widgets: a see-through window over its work area, under every other window. Its region is only
/// the cards, so clicks beside them reach the desktop's icons. Cards are dragged anywhere, lining up with each other;
/// let go over another card or an icon, one goes to the nearest free spot.
/// </summary>
internal sealed class DesktopWindow
{
    private const double DragThreshold = 6;

    private readonly AppHost _host;
    private readonly DesktopWidgets _owner;
    private readonly Window _window = new();
    private readonly Canvas _root = new();
    private readonly Border _dim = new() { Background = Brushes.Of(0x59000000), Opacity = 0, IsHitTestVisible = false };
    private readonly Canvas _canvas = new();
    private readonly Canvas _guides = new() { IsHitTestVisible = false };
    private readonly Canvas _edit = new();
    private readonly ContentControl _keys = new() { IsTabStop = true, Width = 1, Height = 1, Opacity = 0, UseSystemFocusVisuals = false };
    private readonly Dictionary<string, DesktopCard> _cards = [];
    private readonly nint _hwnd;
    private readonly Win32.SubclassProc _subclass;
    private DisplayInfo _display;
    private double _scale = 1, _width = 1, _height = 1;
    private bool _shown, _closed, _activatable;
    private DesktopCard? _pressed, _dragged, _selected;
    private Windows.Foundation.Point _pressedAt;
    private double _startX, _startY;
    private bool _dragEnded;

    public DesktopWindow(AppHost host, DesktopWidgets owner, string device)
    {
        _host = host;
        _owner = owner;
        Device = device;
        App.Current.EnsureControlResources();
        foreach (var layer in new UIElement[] { _dim, _canvas, _guides, _edit, _keys }) _root.Children.Add(layer);
        _window.Content = _root;
        _window.SystemBackdrop = new ClearBackdrop();
        _window.AppWindow.Title = "DockHub desktop widgets";
        _hwnd = Win32Interop.GetWindowFromWindowId(_window.AppWindow.Id);
        var presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.SetBorderAndTitleBar(false, false);
        _window.AppWindow.SetPresenter(presenter);
        _window.AppWindow.HideFromSwitchers();
        WindowStyles.MakeToolWindow(_hwnd);
        _subclass = WndProc;
        Win32.SetWindowSubclass(_hwnd, _subclass, 1, 0);
        WindowStyles.MakeFrameless(_hwnd);
        WindowStyles.MakeSeeThrough(_hwnd);
        WindowStyles.SetCorners(_hwnd, rounded: false);
        WindowStyles.HideBorder(_hwnd);
        _dim.Tapped += (_, _) => _owner.Toggle();
        _dim.RightTapped += (_, e) => EmptyMenu(e.GetPosition(_root));
        _root.KeyDown += OnKey;
        _window.Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated && !_owner.Raised && !_menuOpen) SetActivatable(false);
        };
        Theme();
    }

    public string Device { get; }
    public IReadOnlyCollection<DesktopCard> Cards => _cards.Values;
    public bool HasSmartStack => _cards.Values.Any(c => c.Members.Count > 1 && c.Members[0].StackSmart);

    /// <summary>Where it is, in physical pixels (measurement).</summary>
    public Win32.RECT Rect => _display.WorkArea;

    private IReadOnlyList<DockItemNode> Items => _host.Shared.Items;

    // ---------------------------------------------------------------- What it shows

    public void Sync(IReadOnlyList<IReadOnlyList<DockItemNode>> cards)
    {
        if (Displays.Find(Device) is not { } display) return;
        _display = display;
        Place();
        var keys = cards.Select(c => c[0].StackId is { Length: > 0 } s && c.Count > 1 ? "stack:" + s : c[0].Id).ToList();
        foreach (string gone in _cards.Keys.Except(keys).ToArray())
        {
            if (ReferenceEquals(_selected, _cards[gone])) _selected = null;
            if (ReferenceEquals(_dragged, _cards[gone])) _dragged = null;
            _canvas.Children.Remove(_cards[gone].Outer);
            _cards[gone].Close();
            _cards.Remove(gone);
        }
        for (int i = 0; i < cards.Count; i++)
        {
            if (!_cards.TryGetValue(keys[i], out var card))
            {
                card = new DesktopCard(_host, keys[i], cards[i]);
                _cards[keys[i]] = card;
                _canvas.Children.Add(card.Outer);
                Hook(card);
            }
            card.SetMembers(cards[i]);
        }
        // Placed ones first: a new card then finds the spots left.
        bool found = false;
        foreach (var card in _cards.Values)
        {
            var at = card.Members.FirstOrDefault(m => m.DesktopX is not null && m.DesktopY is not null);
            (card.X, card.Y) = at is null ? (double.NaN, double.NaN) : DesktopLayout.Clamp(at.DesktopX!.Value, at.DesktopY!.Value, card.Width, card.Height, _width, _height);
        }
        foreach (var card in _cards.Values.Where(c => !c.Placed))
        {
            var (x, y) = DesktopLayout.FirstFree(card.Width, card.Height, _width, _height, Taken(card));
            Store(card, x, y);
            found = true;
        }
        foreach (var card in _cards.Values) Move(card);
        if (found) _host.Shared.NotifyDesktopMoved();
        if (!_shown)
        {
            _shown = true;
            _window.AppWindow.Show(false);
            OnStateChanged();
        }
        else Refresh();
    }

    public void Show(string id)
    {
        foreach (var card in _cards.Values)
        {
            if (card.Front.Id != id) continue;
            if (!card.Build()) return;
            KeepInside(card);
            Refresh();
            return;
        }
    }

    public void Dim(string? id)
    {
        foreach (var card in _cards.Values)
            if (id is null || card.Front.Id == id) card.Dim();
    }

    public void Restyle()
    {
        Theme();
        foreach (var card in _cards.Values) card.Build(restyle: true);
        Refresh();
    }

    public void Rethink(DateTime now)
    {
        bool turned = false;
        foreach (var card in _cards.Values) turned |= card.Rethink(now);
        if (turned) _host.Shared.NotifyDesktopMoved();
    }

    private void Theme()
    {
        _root.RequestedTheme = _host.Dock.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        new Kit(_host.Dock.Palette).TintControls(_root);
    }

    // ---------------------------------------------------------------- Where it is

    private void Place()
    {
        var work = _display.WorkArea;
        var rect = new RectInt32(work.Left, work.Top, work.Width, work.Height);
        _window.AppWindow.MoveAndResize(rect);
        // Another DPI makes Windows suggest another size as the window arrives: put it back.
        if (Win32.GetWindowRect(_hwnd, out var now) && (now.Width != work.Width || now.Height != work.Height)) _window.AppWindow.MoveAndResize(rect);
        _scale = Win32.GetDpiForWindow(_hwnd) is var dpi and > 0 ? dpi / 96.0 : 1;
        (_width, _height) = (work.Width / _scale, work.Height / _scale);
        foreach (var layer in new FrameworkElement[] { _dim, _canvas, _guides, _edit }) (layer.Width, layer.Height) = (_width, _height);
    }

    private static readonly nint Topmost = -1, NotTopmost = -2;

    /// <summary>Raised or lowered, editing or not.</summary>
    public void OnStateChanged()
    {
        if (_closed) return;
        bool raised = _owner.Raised;
        const uint keep = Win32.SWP_NOMOVE | Win32.SWP_NOSIZE;
        _dim.OpacityTransition = _host.Dock.MotionOff ? null : new ScalarTransition { Duration = TimeSpan.FromMilliseconds(200) };
        _dim.Opacity = raised ? 1 : 0;
        _dim.IsHitTestVisible = raised;
        if (raised)
        {
            Win32.SetWindowPos(_hwnd, Topmost, 0, 0, 0, 0, keep);
            SetActivatable(true);
            WindowTracker.Activate(_hwnd);
            _keys.Focus(FocusState.Programmatic);
        }
        else
        {
            EndDrag(commit: false);
            _selected = null;
            SetActivatable(false);
            Win32.SetWindowPos(_hwnd, NotTopmost, 0, 0, 0, 0, keep | Win32.SWP_NOACTIVATE);
            Win32.SetWindowPos(_hwnd, Win32.HWND_BOTTOM, 0, 0, 0, 0, keep | Win32.SWP_NOACTIVATE);
        }
        foreach (var card in _cards.Values) Wiggle(card, _owner.Editing);
        Refresh();
    }

    private void SetActivatable(bool on)
    {
        _activatable = on;
        WindowStyles.SetActivatable(_hwnd, on);
    }

    /// <summary>The region and the edit marks follow the cards.</summary>
    private void Refresh()
    {
        BuildEdit();
        if (_owner.Raised || _dragged is not null)
        {
            Win32.SetWindowRgn(_hwnd, 0, true);
            return;
        }
        nint all = Win32.CreateRectRgn(0, 0, 0, 0);
        foreach (var card in _cards.Values.Where(c => c.Placed))
        {
            nint one = Win32.CreateRectRgn((int)Math.Floor(card.X * _scale) - 1, (int)Math.Floor(card.Y * _scale) - 1,
                (int)Math.Ceiling((card.X + card.Width) * _scale) + 1, (int)Math.Ceiling((card.Y + card.Height) * _scale) + 1);
            Win32.CombineRgn(all, all, one, Win32.RGN_OR);
            Win32.DeleteObject(one);
        }
        Win32.SetWindowRgn(_hwnd, all, true);
    }

    private void Move(DesktopCard card, bool slide = false)
    {
        card.Outer.TranslationTransition = slide && !_host.Dock.MotionReduced ? new Vector3Transition { Duration = TimeSpan.FromMilliseconds(240) } : null;
        card.Outer.Translation = new Vector3((float)card.X, (float)card.Y, 0);
    }

    private static void Store(DesktopCard card, double x, double y)
    {
        (card.X, card.Y) = (x, y);
        foreach (var member in card.Members) (member.DesktopX, member.DesktopY) = (x, y);
    }

    private void KeepInside(DesktopCard card)
    {
        if (!card.Placed) return;
        (card.X, card.Y) = DesktopLayout.Clamp(card.X, card.Y, card.Width, card.Height, _width, _height);
        Move(card);
    }

    private List<(double X, double Y, double W, double H)> Others(DesktopCard? except) =>
        _cards.Values.Where(c => !ReferenceEquals(c, except) && c.Placed).Select(c => c.Rect).ToList();

    /// <summary>The other cards and the desktop's icons.</summary>
    private List<(double X, double Y, double W, double H)> Taken(DesktopCard? except)
    {
        var taken = Others(except);
        var work = _display.WorkArea;
        foreach (var r in DesktopIcons.Rects())
            if (r.Right > work.Left && r.Left < work.Right && r.Bottom > work.Top && r.Top < work.Bottom)
                taken.Add(((r.Left - work.Left) / _scale - 4, (r.Top - work.Top) / _scale - 4, r.Width / _scale + 8, r.Height / _scale + 8));
        return taken;
    }

    // ---------------------------------------------------------------- Pointer

    private void Hook(DesktopCard card)
    {
        var e = card.Outer;
        card.OpenPanel += () => OpenPanel(card);
        card.MenuRequested += at => CardMenu(card, at.X >= 0 ? card.Outer.TransformToVisual(_root).TransformPoint(at) : at);
        e.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, a) =>
        {
            var point = a.GetCurrentPoint(_root);
            _dragEnded = false;
            if (TypesInto(a.OriginalSource as DependencyObject))
            {
                // A note is typed into: the window takes the keyboard, still under the others.
                SetActivatable(true);
                WindowTracker.Activate(_hwnd);
                return;
            }
            if (!point.Properties.IsLeftButtonPressed) return;
            (_pressed, _pressedAt, _startX, _startY) = (card, point.Position, card.X, card.Y);
            if (_owner.Editing && !ReferenceEquals(_selected, card))
            {
                _selected = card;
                BuildEdit();
            }
        }), true);
        e.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, a) =>
        {
            if (!ReferenceEquals(_pressed, card)) return;
            var point = a.GetCurrentPoint(_root);
            if (!point.Properties.IsLeftButtonPressed)
            {
                _pressed = null;
                EndDrag(commit: true);
                return;
            }
            double dx = point.Position.X - _pressedAt.X, dy = point.Position.Y - _pressedAt.Y;
            if (_dragged is null)
            {
                if (Math.Abs(dx) < DragThreshold && Math.Abs(dy) < DragThreshold) return;
                StartDrag(card);
                e.CapturePointer(a.Pointer);
            }
            Drag(card, _startX + dx, _startY + dy, lineUp: (a.KeyModifiers & VirtualKeyModifiers.Menu) == 0);
        }), true);
        e.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, a) =>
        {
            _pressed = null;
            if (_dragged is null) return;
            EndDrag(commit: true);
            e.ReleasePointerCapture(a.Pointer);
        }), true);
        e.PointerCaptureLost += (_, _) =>
        {
            if (ReferenceEquals(_dragged, card)) EndDrag(commit: true);
        };
        e.PointerWheelChanged += (_, a) =>
        {
            if (card.Members.Count < 2) return;
            a.Handled = true;
            card.Turn(a.GetCurrentPoint(e).Properties.MouseWheelDelta < 0 ? 1 : -1);
            _host.Shared.NotifyDesktopMoved();
        };
        e.Tapped += (_, a) =>
        {
            if (_dragEnded || _owner.Editing || DateTime.UtcNow - card.Pressed < TimeSpan.FromMilliseconds(200)) return;
            if (card.ViewElement is { } view && card.OnButton(a.GetPosition(view))) return;
            if (DesktopCells.Parse(card.Front.DesktopSize) != DesktopSize.Large) OpenPanel(card);
        };
        e.RightTapped += (_, a) =>
        {
            a.Handled = true;
            CardMenu(card, a.GetPosition(_root));
        };
    }

    private static bool TypesInto(DependencyObject? source)
    {
        for (var d = source; d is not null; d = VisualTreeHelper.GetParent(d))
            if (d is TextBox or Slider) return true;
        return false;
    }

    private void OpenPanel(DesktopCard card)
    {
        if (!card.HasPanel || _owner.Editing) return;
        var work = _display.WorkArea;
        DockHub.Dock.WidgetPanelWindow.Toggle(_host, _host.Dock, card.Front.Id, ScreenRect(card), new RectInt32(work.Left, work.Top, work.Width, work.Height));
    }

    /// <summary>Where a card is on the screen, in physical pixels.</summary>
    public RectInt32 ScreenRect(DesktopCard card) => new(
        _display.WorkArea.Left + (int)Math.Round(card.X * _scale), _display.WorkArea.Top + (int)Math.Round(card.Y * _scale),
        (int)Math.Round(card.Width * _scale), (int)Math.Round(card.Height * _scale));

    // ---------------------------------------------------------------- Dragging

    private void StartDrag(DesktopCard card)
    {
        _dragged = card;
        Canvas.SetZIndex(card.Outer, 10);
        Lift(card, true);
        Refresh();
    }

    private void Drag(DesktopCard card, double x, double y, bool lineUp)
    {
        (x, y) = DesktopLayout.Clamp(x, y, card.Width, card.Height, _width, _height);
        var lined = lineUp ? DesktopLayout.Align(x, y, card.Width, card.Height, _width, _height, Others(card)) : new Alignment(x, y, null, null);
        (card.X, card.Y) = DesktopLayout.Clamp(lined.X, lined.Y, card.Width, card.Height, _width, _height);
        Move(card);
        _guides.Children.Clear();
        if (lined.GuideX is { } gx) _guides.Children.Add(Line(gx, 0, 1, _height));
        if (lined.GuideY is { } gy) _guides.Children.Add(Line(0, gy, _width, 1));
    }

    private Border Line(double x, double y, double w, double h)
    {
        var line = new Border { Width = w, Height = h, Background = Brushes.Of(_host.Dock.Palette.Accent), Opacity = 0.8 };
        Canvas.SetLeft(line, x);
        Canvas.SetTop(line, y);
        return line;
    }

    /// <summary>Committed, the card stays where it was let go (the nearest free spot if something is there); else it goes back.</summary>
    private void EndDrag(bool commit)
    {
        if (_dragged is not { } card) return;
        _dragged = null;
        _pressed = null;
        _dragEnded = true;
        _guides.Children.Clear();
        Canvas.SetZIndex(card.Outer, 0);
        Lift(card, false);
        var (x, y) = commit ? DesktopLayout.NearestFree(card.X, card.Y, card.Width, card.Height, _width, _height, Taken(card)) : (_startX, _startY);
        if (commit) foreach (var member in card.Members) member.Display = Device;
        Store(card, x, y);
        Move(card, slide: true);
        Refresh();
        if (commit) _host.Shared.NotifyDesktopMoved();
    }

    private void Lift(DesktopCard card, bool up)
    {
        if (_host.Dock.MotionReduced) return;
        card.Outer.CenterPoint = new Vector3((float)card.Width / 2, (float)card.Height / 2, 0);
        card.Outer.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(140) };
        card.Outer.Scale = up ? new Vector3(1.04f, 1.04f, 1) : Vector3.One;
    }

    /// <summary>Measurement: a card dragged to a place, as the pointer does it.</summary>
    public (double X, double Y) DragTo(DesktopCard card, double x, double y)
    {
        (_startX, _startY) = (card.X, card.Y);
        StartDrag(card);
        Drag(card, x, y, lineUp: true);
        EndDrag(commit: true);
        return (card.X, card.Y);
    }

    // ---------------------------------------------------------------- Edit mode

    /// <summary>A gentle wiggle while editing, run by the compositor; none with less motion.</summary>
    private void Wiggle(DesktopCard card, bool on)
    {
        card.Inner.IsHitTestVisible = true;
        var visual = ElementCompositionPreview.GetElementVisual(card.Inner);
        visual.StopAnimation("RotationAngleInDegrees");
        visual.RotationAngleInDegrees = 0;
        if (!on || _host.Dock.MotionReduced) return;
        visual.CenterPoint = new Vector3((float)card.Width / 2, (float)card.Height / 2, 0);
        var turn = visual.Compositor.CreateScalarKeyFrameAnimation();
        turn.InsertKeyFrame(0, 0);
        turn.InsertKeyFrame(0.25f, 0.7f);
        turn.InsertKeyFrame(0.75f, -0.7f);
        turn.InsertKeyFrame(1, 0);
        turn.Duration = TimeSpan.FromMilliseconds(300 + Random.Shared.Next(60));
        turn.IterationBehavior = Microsoft.UI.Composition.AnimationIterationBehavior.Forever;
        visual.StartAnimation("RotationAngleInDegrees", turn);
    }

    private void BuildEdit()
    {
        _edit.Children.Clear();
        if (!_owner.Editing || _dragged is not null) return;
        var palette = _host.Dock.Palette;
        var kit = new Kit(palette);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var hint = kit.Text(Strings.DesktopEditHint, TypeRamp.Caption + 1, palette.TextDim);
        hint.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(hint);
        bar.Children.Add(kit.Pill(Strings.AddWidget, () => DockHub.Settings.SettingsWindow.Open(_host, "items")));
        bar.Children.Add(kit.Pill(Strings.Done, () => _owner.SetEditing(false), accent: true));
        var frame = new Border { Child = bar, Padding = new Thickness(14, 8, 10, 8), CornerRadius = new CornerRadius(14), Background = Brushes.Of(palette.Surface), BorderBrush = Brushes.Of(palette.Rim), BorderThickness = new Thickness(1) };
        frame.Measure(new Windows.Foundation.Size(_width, _height));
        Canvas.SetLeft(frame, Math.Max(0, (_width - frame.DesiredSize.Width) / 2));
        Canvas.SetTop(frame, 12);
        _edit.Children.Add(frame);

        foreach (var card in _cards.Values.Where(c => c.Placed))
        {
            if (ReferenceEquals(card, _selected))
            {
                var ring = new Border { Width = card.Width + 8, Height = card.Height + 8, CornerRadius = new CornerRadius(_host.Shared.DesktopWidgetCorner + 4), BorderThickness = new Thickness(2), BorderBrush = Brushes.Of(palette.Accent), IsHitTestVisible = false };
                Canvas.SetLeft(ring, card.X - 4);
                Canvas.SetTop(ring, card.Y - 4);
                _edit.Children.Add(ring);
            }
            var remove = kit.Disc(Glyphs.Close, 22, palette.Surface | 0xFF000000, palette.Text);
            // A stack goes as a whole; one widget leaves it from its menu.
            remove.Tapped += (_, _) => Remove(card.Members);
            Badge(remove, card.X - 9, card.Y - 9, Strings.Remove);
            var handle = kit.Disc("\uE740", 22, palette.Surface | 0xFF000000, palette.Text);
            Badge(handle, card.X + card.Width - 13, card.Y + card.Height - 13, Strings.DesktopResize);
            HookResize(card, handle);
        }

        void Badge(FrameworkElement element, double x, double y, string name)
        {
            ToolTipService.SetToolTip(element, name);
            Canvas.SetLeft(element, Math.Clamp(x, 0, Math.Max(0, _width - 22)));
            Canvas.SetTop(element, Math.Clamp(y, 0, Math.Max(0, _height - 22)));
            _edit.Children.Add(element);
        }
    }

    private void HookResize(DesktopCard card, FrameworkElement handle)
    {
        bool sizing = false;
        handle.PointerPressed += (_, a) => sizing = handle.CapturePointer(a.Pointer);
        handle.PointerMoved += (_, a) =>
        {
            if (!sizing) return;
            var p = a.GetCurrentPoint(_root).Position;
            var size = DesktopCells.Nearest(p.X - card.X, p.Y - card.Y, card.HasPanel);
            if (DesktopCells.Parse(card.Front.DesktopSize) == size) return;
            foreach (var member in card.Members) member.DesktopSize = DesktopCells.Format(size);
            card.Build();
            Canvas.SetLeft(handle, card.X + card.Width - 13);
            Canvas.SetTop(handle, card.Y + card.Height - 13);
        };
        handle.PointerReleased += (_, a) =>
        {
            if (!sizing) return;
            sizing = false;
            handle.ReleasePointerCapture(a.Pointer);
            Resized(card);
        };
    }

    private void Resize(DesktopCard card, DesktopSize size)
    {
        foreach (var member in card.Members) member.DesktopSize = DesktopCells.Format(size);
        card.Build();
        Resized(card);
    }

    private void Resized(DesktopCard card)
    {
        var (x, y) = DesktopLayout.Clamp(card.X, card.Y, card.Width, card.Height, _width, _height);
        (x, y) = DesktopLayout.NearestFree(x, y, card.Width, card.Height, _width, _height, Taken(card));
        Store(card, x, y);
        Move(card, slide: true);
        Wiggle(card, _owner.Editing);
        Refresh();
        _host.Shared.NotifyDesktopMoved();
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            if (_dragged is not null) EndDrag(commit: false);
            else if (_owner.Editing) _owner.SetEditing(false);
            else if (_owner.Raised) _owner.Toggle();
            return;
        }
        if (!_owner.Editing) return;
        bool shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (e.Key == VirtualKey.Tab)
        {
            var all = _cards.Values.ToList();
            if (all.Count == 0) return;
            int at = _selected is null ? -1 : all.IndexOf(_selected);
            _selected = all[((at + (shift ? -1 : 1)) % all.Count + all.Count) % all.Count];
            e.Handled = true;
            BuildEdit();
            return;
        }
        (int dx, int dy) = e.Key switch { VirtualKey.Left => (-1, 0), VirtualKey.Right => (1, 0), VirtualKey.Up => (0, -1), VirtualKey.Down => (0, 1), _ => (0, 0) };
        if ((dx, dy) == (0, 0) || _selected is not { } card) return;
        e.Handled = true;
        var (x, y) = DesktopLayout.Nudge(card.X, card.Y, dx, dy, shift, card.Width, card.Height, _width, _height);
        Store(card, x, y);
        Move(card);
        BuildEdit();
        _host.Shared.NotifyDesktopMoved();
    }

    // ---------------------------------------------------------------- Menus

    private bool _menuOpen;

    private void Remove(IReadOnlyList<DockItemNode> members)
    {
        foreach (var member in members.ToArray()) _host.Shared.RemoveItem(member.Id);
    }

    private void Changed(Action change)
    {
        change();
        _host.Shared.NotifyItemsChanged();
    }

    private void EmptyMenu(Windows.Foundation.Point at)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(Item(_owner.Editing ? Strings.Done : Strings.DesktopEdit, () => _owner.SetEditing(!_owner.Editing)));
        menu.Items.Add(Item(Strings.AddWidget, () => DockHub.Settings.SettingsWindow.Open(_host, "items")));
        Open(menu, at);
    }

    private void CardMenu(DesktopCard card, Windows.Foundation.Point at)
    {
        // A right-click in an HTML widget is told by the page and may be seen here as well.
        if (_menuOpen) return;
        var node = card.Front;
        var menu = new MenuFlyout();
        string type = node.Widget ?? "";
        var variants = _host.WidgetVariantsOf(type);
        if (variants.Count > 1)
            menu.Items.Add(Radio(Strings.Variant, variants.Select(v => (_host.WidgetVariantName(type, v), v == (node.Variant ?? variants[0]), (Action)(() => Changed(() => node.Variant = v))))));
        var now = DesktopCells.Parse(node.DesktopSize);
        var sizes = new List<(DesktopSize Size, string Label)> { (DesktopSize.Small, Strings.Small), (DesktopSize.Medium, Strings.Medium) };
        if (card.HasPanel) sizes.Add((DesktopSize.Large, Strings.Large));
        menu.Items.Add(Radio(Strings.Size, sizes.Select(s => (s.Label, s.Size == now, (Action)(() => Resize(card, s.Size))))));

        var others = _cards.Values.Where(c => !ReferenceEquals(c, card)).ToList();
        if (others.Count > 0)
        {
            var stack = new MenuFlyoutSubItem { Text = Strings.DesktopStackWith };
            foreach (var other in others)
                stack.Items.Add(Item(_host.WidgetName(other.Front.Widget ?? "?"), () => Changed(() => DesktopStacks.Join(Items, Live(node), Live(other.Front)))));
            menu.Items.Add(stack);
        }
        if (card.Members.Count > 1)
        {
            menu.Items.Add(Item(Strings.DesktopNextInStack, () =>
            {
                card.Turn(1);
                _host.Shared.NotifyDesktopMoved();
            }));
            var smart = new ToggleMenuFlyoutItem { Text = Strings.DesktopSmartStack, IsChecked = node.StackSmart };
            smart.Click += (_, _) => Changed(() =>
            {
                foreach (var member in card.Members) member.StackSmart = smart.IsChecked;
            });
            menu.Items.Add(smart);
            menu.Items.Add(Item(Strings.DesktopLeaveStack, () => Changed(() => DesktopStacks.Leave(Items, node))));
        }
        var displays = Displays.All();
        if (displays.Count > 1)
            menu.Items.Add(Radio(Strings.ShowOn, displays.Select((d, i) => (Strings.DisplayNumber(i + 1, d.Primary), string.Equals(d.Device, Device, StringComparison.OrdinalIgnoreCase), (Action)(() => Changed(() =>
            {
                foreach (var member in card.Members)
                {
                    member.Display = d.Device;
                    member.DesktopX = member.DesktopY = null;
                }
            }))))));
        if (card.Web is { } page)
        {
            foreach (var (id, label) in page.Menu) menu.Items.Add(Item(label, () => page.PressMenu(id)));
            menu.Items.Add(Item(Strings.L("Reload"), page.Reload));
            menu.Items.Add(Item(Strings.L("Settings"), () => DockHub.Settings.SettingsWindow.OpenWebWidget(_host, node.Id)));
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item(Strings.MoveToDock, () => Changed(() => DesktopStacks.ToDock(Items, node))));
        menu.Items.Add(Item(_owner.Editing ? Strings.Done : Strings.DesktopEdit, () => _owner.SetEditing(!_owner.Editing)));
        menu.Items.Add(Item(Strings.Remove, () =>
        {
            DesktopStacks.Leave(Items, node);
            Remove(new[] { node });
        }));
        Open(menu, at);
    }

    private DockItemNode Live(DockItemNode node) => Items.FirstOrDefault(i => i.Id == node.Id) ?? node;

    private void Open(MenuFlyout menu, Windows.Foundation.Point at)
    {
        _menuOpen = true;
        SetActivatable(true);
        menu.Closed += (_, _) =>
        {
            _menuOpen = false;
            if (!_owner.Raised) SetActivatable(false);
        };
        try
        {
            menu.ShowAt(_root, new FlyoutShowOptions { Position = at });
        }
        catch (Exception e)
        {
            Log.Error("desktop widget menu", e);
            _menuOpen = false;
        }
    }

    private static MenuFlyoutItem Item(string text, Action click)
    {
        var item = new MenuFlyoutItem { Text = text };
        item.Click += (_, _) => click();
        return item;
    }

    private static MenuFlyoutSubItem Radio(string text, IEnumerable<(string Label, bool On, Action Choose)> choices)
    {
        var sub = new MenuFlyoutSubItem { Text = text };
        foreach (var (label, on, choose) in choices)
        {
            var item = new RadioMenuFlyoutItem { Text = label, GroupName = text, IsChecked = on };
            item.Click += (_, _) => choose();
            sub.Items.Add(item);
        }
        return sub;
    }

    // ---------------------------------------------------------------- The window itself

    private const uint WM_WINDOWPOSCHANGING = 0x0046;
    private const nint SPI_SETWORKAREA = 0x2F;

    private nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint data)
    {
        switch (msg)
        {
            case Win32.WM_NCCALCSIZE when wParam != 0:
                return 0;
            case Win32.WM_MOUSEACTIVATE when !_activatable:
                return Win32.MA_NOACTIVATE;
            case Win32.WM_ERASEBKGND:
                if (WindowStyles.EraseTransparent(hwnd, wParam)) return 1;
                break;
            case Win32.WM_DWMCOMPOSITIONCHANGED:
                WindowStyles.MakeSeeThrough(hwnd);
                break;
            case WM_WINDOWPOSCHANGING when !_owner.Raised && lParam != 0:
                // Under every other window, whatever a click or an activation asks for.
                WindowStyles.KeepAtBottom(lParam);
                break;
            case Win32.WM_SETTINGCHANGE when wParam == SPI_SETWORKAREA:
                _host.Ui.TryEnqueue(() =>
                {
                    if (!_closed) _owner.Sync();
                });
                break;
        }
        return Win32.DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        foreach (var card in _cards.Values) card.Close();
        try { _window.Close(); }
        catch (Exception e) { Log.Warn("desktop widgets didn't close: " + e.Message); }
    }
}
