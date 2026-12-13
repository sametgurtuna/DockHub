using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Native;
using CustomDock.Widgets;
using Microsoft.Win32;

namespace CustomDock.Dock;

/// <summary>
/// Widgets on the desktop: under every window, on the display they were put on. A shortcut (or "Show on › Desktop" in
/// a widget's menu) brings them over the windows, with the rest of the screen dimmed; a click on the dimmed part or
/// the shortcut again sends them back. They move by dragging (also from the dock to the desktop and back) and snap to
/// an invisible grid. One transparent window per display holds them; where it shows nothing, clicks go through to the
/// desktop's icons.
/// </summary>
public static class DesktopWidgets
{
    private static readonly Dictionary<string, DesktopWidgetsWindow> s_windows = new(StringComparer.OrdinalIgnoreCase);
    private static bool s_started;
    private static bool s_raised;

    public static bool IsRaised => s_raised;

    private static bool s_editing;

    /// <summary>Edit mode: the widgets come over the windows and wiggle; each has a remove button and a size handle.</summary>
    public static bool IsEditing => s_editing;

    public static void SetEditing(bool editing)
    {
        if (s_editing == editing || (editing && s_windows.Count == 0)) return;
        s_editing = editing;
        if (editing && !s_raised) ToggleRaised();
        foreach (var window in s_windows.Values) window.SetEditing(editing);
        if (!editing && s_raised) ToggleRaised();
    }

    public static void Start()
    {
        if (s_started) return;
        s_started = true;
        AppServices.Config.ItemsChanged += (_, _) => Refresh();
        AppServices.Config.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppConfig.DesktopWidgetLook) or nameof(AppConfig.DesktopWidgetCorner))
                foreach (var window in s_windows.Values) window.RefreshLooks();
        };
        SystemEvents.DisplaySettingsChanged += (_, _) => Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Background, Refresh);
        DockDragHelper.DraggingChanged += dragging =>
        {
            foreach (var window in s_windows.Values) window.SetCatchingDrops(dragging);
        };
        Refresh();
    }

    public static void Stop()
    {
        foreach (var window in s_windows.Values.ToList()) window.CloseWindow();
        s_windows.Clear();
    }

    /// <summary>The shortcut: widgets over the windows, or back under them.</summary>
    public static void ToggleRaised()
    {
        if (s_windows.Count == 0) return;
        s_raised = !s_raised;
        foreach (var window in s_windows.Values) window.SetRaised(s_raised);
    }

    internal static void Lower()
    {
        if (s_editing)
        {
            SetEditing(false);
            return;
        }
        if (!s_raised) return;
        ToggleRaised();
    }

    /// <summary>Desktop widgets by display (a display that isn't connected: the main display).</summary>
    private static void Refresh()
    {
        if (!s_started) return;
        var config = AppServices.Config;
        var monitors = MonitorHelper.GetAll();
        string main = MonitorHelper.GetPreferred(config.MonitorDevice).DeviceName;
        var byDisplay = new Dictionary<string, List<DockItem>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in config.Items.Where(i => i.Kind == DockItemKind.Widget && WidgetDisplays.IsOnDesktop(i)))
        {
            string display = item.Display is { } d && monitors.Any(m => string.Equals(m.DeviceName, d, StringComparison.OrdinalIgnoreCase)) ? d : main;
            if (!byDisplay.TryGetValue(display, out var list)) byDisplay[display] = list = new();
            list.Add(item);
        }

        foreach (var device in s_windows.Keys.Where(k => !byDisplay.ContainsKey(k)).ToList())
        {
            s_windows[device].CloseWindow();
            s_windows.Remove(device);
        }
        foreach (var (device, items) in byDisplay)
        {
            if (monitors.FirstOrDefault(m => string.Equals(m.DeviceName, device, StringComparison.OrdinalIgnoreCase)) is not { } monitor) continue;
            if (!s_windows.TryGetValue(device, out var window))
            {
                window = new DesktopWidgetsWindow(device);
                s_windows[device] = window;
                window.Show();
                if (s_raised) window.SetRaised(true);
                if (s_editing) window.SetEditing(true);
            }
            window.Place(monitor);
            window.Sync(items);
        }
        if (s_windows.Count == 0) s_raised = s_editing = false;
    }
}

/// <summary>One display's desktop widgets (see <see cref="DesktopWidgets"/>).</summary>
internal sealed class DesktopWidgetsWindow : Window, IWidgetHost
{
    private const int WM_WINDOWPOSCHANGING = 0x0046;
    private static readonly Brush Clear = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
    private static readonly Brush DropCatcher = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));

    private readonly string _device;
    private readonly Canvas _canvas = new();
    private readonly Border _dim = new() { Background = new SolidColorBrush(Color.FromArgb(0x59, 0, 0, 0)), Opacity = 0, IsHitTestVisible = false };
    private readonly Dictionary<string, WidgetItemView> _views = new();
    private IntPtr _hwnd;
    private bool _raised;
    private bool _catching;
    private int _interactions;

    public DesktopWidgetsWindow(string device)
    {
        _device = device;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Background = Clear;
        Title = "DockHub desktop widgets";
        UseLayoutRounding = true;
        SetResourceReference(FontFamilyProperty, "UiFont");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        Content = new Grid { Children = { _dim, _canvas, _editLayer } };
        _dim.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var menu = new ContextMenu();
            menu.Items.Add(DockMenu.Check("Edit widgets", _editing, () => DesktopWidgets.SetEditing(!_editing)));
            menu.Items.Add(DockMenu.Item("Add widgets…", "\uE710", () => App.Instance.ShowSettings("gallery")));
            menu.IsOpen = true;
        };
        AllowDrop = true;
        DragOver += OnDragOver;
        Drop += OnDrop;
        MouseLeftButtonDown += (_, e) =>
        {
            // A click on the dimmed screen, not on a widget, sends the widgets back under the windows.
            if (_raised && (ReferenceEquals(e.OriginalSource, _dim) || ReferenceEquals(e.OriginalSource, this) || ReferenceEquals(e.OriginalSource, _canvas)))
                DesktopWidgets.Lower();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) DesktopWidgets.Lower();
        };
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            WindowEffects.MakeToolWindow(_hwnd);
            HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
            SendToBottom();
        };
    }

    // ------------------------------------------------------------------ IWidgetHost

    public DockEdge Edge => DockEdge.Bottom;
    public bool IsVertical => false;
    Window IWidgetHost.Window => this;
    public bool IsPreview => false;
    public bool IsDesktop => true;
    public void BeginInteraction() => _interactions++;
    public void EndInteraction() => _interactions = Math.Max(0, _interactions - 1);

    /// <summary>
    /// Takes the keyboard for a widget that is typed into (a sticky note). Activate alone is often refused while another
    /// app is in front, and the keys would then go to that app.
    /// </summary>
    public void ActivateForInput()
    {
        Activate();
        if (_hwnd != IntPtr.Zero) NativeMethods.SetForegroundWindow(_hwnd);
    }

    // ------------------------------------------------------------------ Layout

    private MonitorInfo? _monitor;

    /// <summary>Covers the display's work area (where the dock doesn't reserve space).</summary>
    public void Place(MonitorInfo monitor)
    {
        _monitor = monitor;
        double scale = monitor.DpiScale;
        Width = monitor.WorkArea.Width / scale;
        Height = monitor.WorkArea.Height / scale;
        if (_hwnd != IntPtr.Zero)
            NativeMethods.SetWindowPos(_hwnd, _raised ? new IntPtr(-1) : NativeMethods.HWND_BOTTOM, monitor.WorkArea.Left, monitor.WorkArea.Top,
                monitor.WorkArea.Width, monitor.WorkArea.Height, NativeMethods.SWP_NOACTIVATE);
        else
        {
            Left = monitor.WorkArea.Left / scale;
            Top = monitor.WorkArea.Top / scale;
        }
    }

    private readonly Dictionary<string, DesktopStackView> _stacks = new();
    private readonly Canvas _editLayer = new() { Visibility = Visibility.Collapsed };
    private Border? _editBar;
    private bool _editing;
    private DispatcherTimer? _smartClock;

    /// <summary>Shows exactly these widgets, each where it was put (new ones in the first free spot), stacks as one card.</summary>
    public void Sync(IReadOnlyList<DockItem> items)
    {
        foreach (var id in _views.Keys.Where(id => items.All(i => i.Id != id)).ToList())
        {
            var view = _views[id];
            if (view.Parent is Panel parent) parent.Children.Remove(view);
            else if (view.Parent is Border frame) frame.Child = null;
            view.Widget.Detach();
            view.Detach();
            _views.Remove(id);
        }
        foreach (var item in items)
        {
            if (_views.ContainsKey(item.Id)) continue;
            if (WidgetRegistry.Find(item.Widget) is not { } descriptor) continue;
            try
            {
                var widget = descriptor.Create(item);
                var view = new WidgetItemView(item, widget, this);
                widget.Attach(this);
                _views[item.Id] = view;
                view.SizeChanged += (_, e) => { if (e.PreviousSize.Width > 0) KeepInside(view); };
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Desktop widget could not be created: {item.Widget}");
            }
        }

        // Stacks: two or more widgets with the same stack; a stack left with one widget is no stack any more.
        var groups = items.Where(i => i.StackId is not null && _views.ContainsKey(i.Id)).GroupBy(i => i.StackId!).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var lone in groups.Where(g => g.Value.Count < 2).ToList())
        {
            lone.Value[0].StackId = null;
            lone.Value[0].StackFront = false;
            groups.Remove(lone.Key);
            AppServices.ConfigService.ScheduleSave();
        }
        foreach (var id in _stacks.Keys.Where(id => !groups.ContainsKey(id)).ToList())
        {
            var stack = _stacks[id];
            stack.SetCards(Array.Empty<WidgetItemView>());
            _canvas.Children.Remove(stack);
            _stacks.Remove(id);
        }

        foreach (var item in items)
        {
            if (!_views.TryGetValue(item.Id, out var view) || item.StackId is not null) continue;
            if (!ReferenceEquals(view.Parent, _canvas))
            {
                if (view.Parent is Panel old) old.Children.Remove(view);
                else if (view.Parent is Border frame) frame.Child = null;
                _canvas.Children.Add(view);
            }
            PlaceView(view, item);
        }
        foreach (var (id, members) in groups)
        {
            if (!_stacks.TryGetValue(id, out var stack))
            {
                stack = new DesktopStackView(id);
                _stacks[id] = stack;
                _canvas.Children.Add(stack);
            }
            stack.SetCards(members.Select(m => _views[m.Id]).ToList());
            PlaceView(stack, members.FirstOrDefault(m => m.DesktopX is not null) ?? members[0]);
        }
        UpdateSmartClock();
        if (_editing) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, BuildEditLayer);
    }

    public void RefreshLooks()
    {
        foreach (var view in _views.Values) view.RefreshLook();
    }

    // ------------------------------------------------------------------ Edit mode

    public void SetEditing(bool editing)
    {
        _editing = editing;
        foreach (var view in _views.Values) view.SetEditing(editing);
        foreach (var holder in Holders()) Wiggle(holder, editing);
        _editLayer.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        if (editing) BuildEditLayer();
        else _editLayer.Children.Clear();
    }

    private IEnumerable<FrameworkElement> Holders() =>
        _canvas.Children.OfType<FrameworkElement>().Where(e => e is WidgetItemView or DesktopStackView).ToList();

    private static DockItem? ItemOf(FrameworkElement holder) =>
        holder is WidgetItemView card ? card.Item : (holder as DesktopStackView)?.Cards.ElementAtOrDefault(((DesktopStackView)holder).Front)?.Item;

    /// <summary>A gentle wiggle, out of step from card to card; a still outline when motion is reduced.</summary>
    private static void Wiggle(FrameworkElement holder, bool on)
    {
        if (!on || Motion.IsReduced)
        {
            holder.RenderTransform = Transform.Identity;
            return;
        }
        if (holder.RenderTransform is RotateTransform) return;
        var turn = new RotateTransform();
        holder.RenderTransformOrigin = new Point(0.5, 0.5);
        holder.RenderTransform = turn;
        var wiggle = new DoubleAnimation(-0.8, 0.8, TimeSpan.FromMilliseconds(130 + Random.Shared.Next(40)))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            BeginTime = TimeSpan.FromMilliseconds(Random.Shared.Next(120)),
        };
        turn.BeginAnimation(RotateTransform.AngleProperty, wiggle);
    }

    /// <summary>The bar at the top (add, done) and, at each card, a remove button and a size handle.</summary>
    private void BuildEditLayer()
    {
        _editLayer.Children.Clear();
        if (!_editing) return;
        _editBar ??= EditBar();
        _editLayer.Children.Add(_editBar);
        _editBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(_editBar, Math.Max(0, (ActualWidth - _editBar.DesiredSize.Width) / 2));
        Canvas.SetTop(_editBar, 12);

        foreach (var view in _views.Values) view.SetEditing(true);
        foreach (var holder in Holders())
        {
            Wiggle(holder, true);
            if (ItemOf(holder) is not { } item || holder.ActualWidth <= 0) continue;
            double left = Canvas.GetLeft(holder), top = Canvas.GetTop(holder);
            if (double.IsNaN(left) || double.IsNaN(top)) continue;

            var remove = Badge("\uE711", L.T("Remove"));
            remove.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                // A stack goes as a whole; take one widget out of it from its menu.
                var members = item.StackId is null ? new List<DockItem> { item } : DesktopStacks.Members(item.StackId);
                foreach (var member in members) AppServices.ConfigService.RemoveItem(member.Id);
            };
            Canvas.SetLeft(remove, left - 9);
            Canvas.SetTop(remove, top - 9);
            _editLayer.Children.Add(remove);

            var card = holder as WidgetItemView ?? (holder as DesktopStackView)?.Cards.ElementAtOrDefault(((DesktopStackView)holder).Front);
            if (card is null) continue;
            var handle = Badge("\uE740", L.T("Drag to resize"));
            handle.Cursor = Cursors.SizeNWSE;
            Canvas.SetLeft(handle, left + holder.ActualWidth - 11);
            Canvas.SetTop(handle, top + holder.ActualHeight - 11);
            handle.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                handle.CaptureMouse();
            };
            handle.MouseMove += (_, e) =>
            {
                if (!handle.IsMouseCaptured) return;
                var p = e.GetPosition(_canvas);
                var size = DesktopCells.Nearest(p.X - left, p.Y - top, card.Widget.HasLargeView);
                if (DesktopCells.Parse(item.DesktopSize) == size) return;
                foreach (var member in item.StackId is null ? new List<DockItem> { item } : DesktopStacks.Members(item.StackId))
                    member.DesktopSize = DesktopCells.Format(size);
                Canvas.SetLeft(handle, left + DesktopCells.SizeOf(size).Width - 11);
                Canvas.SetTop(handle, top + DesktopCells.SizeOf(size).Height - 11);
            };
            handle.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                handle.ReleaseMouseCapture();
                AppServices.ConfigService.ScheduleSave();
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, BuildEditLayer);
            };
            _editLayer.Children.Add(handle);
        }
    }

    private static Border Badge(string glyph, string tip)
    {
        var badge = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Cursor = Cursors.Hand,
            ToolTip = tip,
            Child = WidgetUi.Glyph(glyph, 10),
            BorderThickness = new Thickness(1),
        };
        ((FrameworkElement)badge.Child).HorizontalAlignment = HorizontalAlignment.Center;
        ((FrameworkElement)badge.Child).VerticalAlignment = VerticalAlignment.Center;
        badge.SetResourceReference(Border.BackgroundProperty, "DockSolidBrush");
        badge.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
        return badge;
    }

    private Border EditBar()
    {
        var add = new Button { Content = L.T("Add widgets…"), Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0) };
        add.Click += (_, _) => App.Instance.ShowSettings("gallery");
        var done = new Button { Content = L.T("Done"), Padding = new Thickness(14, 4, 14, 4) };
        done.Click += (_, _) => DesktopWidgets.SetEditing(false);
        var hint = WidgetUi.Text("CaptionText", L.T("Drag widgets to move them, onto each other to stack them."));
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.Margin = new Thickness(0, 0, 14, 0);
        var bar = new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 8, 10, 8),
            BorderThickness = new Thickness(1),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { hint, add, done } },
        };
        bar.SetResourceReference(Border.BackgroundProperty, "DockSolidBrush");
        bar.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
        return bar;
    }

    /// <summary>Smart stacks look again once a minute (only while there is one).</summary>
    private void UpdateSmartClock()
    {
        bool any = _stacks.Values.Any(s => s.Cards.Count > 1 && s.Cards[0].Item.StackSmart);
        if (!any)
        {
            _smartClock?.Stop();
            return;
        }
        if (_smartClock is null)
        {
            _smartClock = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
            _smartClock.Tick += (_, _) =>
            {
                var now = DateTime.Now;
                foreach (var stack in _stacks.Values) stack.Rethink(now);
            };
        }
        if (!_smartClock.IsEnabled)
        {
            _smartClock.Start();
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                foreach (var stack in _stacks.Values) stack.Rethink(DateTime.Now);
            });
        }
    }

    /// <summary>The element on the canvas that shows this item: its card, or its stack.</summary>
    private FrameworkElement? Holder(DockItem item) =>
        item.StackId is { } id && _stacks.TryGetValue(id, out var stack) ? stack : _views.GetValueOrDefault(item.Id);

    private void PlaceView(FrameworkElement view, DockItem item)
    {
        if (item.DesktopX is { } x && item.DesktopY is { } y)
        {
            Canvas.SetLeft(view, x);
            Canvas.SetTop(view, y);
            return;
        }
        // Not placed yet: measured first, then into the first free spot.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            view.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = view.DesiredSize;
            var taken = _canvas.Children.OfType<FrameworkElement>().Where(v => !ReferenceEquals(v, view) && !double.IsNaN(Canvas.GetLeft(v)))
                .Select(v => (Canvas.GetLeft(v), Canvas.GetTop(v), v.ActualWidth, v.ActualHeight)).ToList();
            taken.AddRange(IconAreas());
            var (fx, fy) = DesktopLayout.FirstFree(size.Width, size.Height, ActualWidth, ActualHeight, taken);
            foreach (var member in item.StackId is null ? new List<DockItem> { item } : DesktopStacks.Members(item.StackId))
            {
                member.DesktopX = fx;
                member.DesktopY = fy;
            }
            Canvas.SetLeft(view, fx);
            Canvas.SetTop(view, fy);
            AppServices.ConfigService.ScheduleSave();
        });
    }

    /// <summary>A card that grew (a new size) past the edge of the display moves back inside it.</summary>
    private void KeepInside(WidgetItemView view)
    {
        if (!ReferenceEquals(view.Parent, _canvas) || view.Item.DesktopX is not { } x || view.Item.DesktopY is not { } y || ActualWidth <= 0) return;
        var (nx, ny) = DesktopLayout.Clamp(x, y, view.ActualWidth, view.ActualHeight, ActualWidth, ActualHeight);
        if (nx == x && ny == y) return;
        view.Item.DesktopX = nx;
        view.Item.DesktopY = ny;
        Canvas.SetLeft(view, nx);
        Canvas.SetTop(view, ny);
        AppServices.ConfigService.ScheduleSave();
    }

    // ------------------------------------------------------------------ Dragging

    /// <summary>While a dock item is dragged the window takes drops everywhere (its empty parts are click-through).</summary>
    public void SetCatchingDrops(bool catching)
    {
        _catching = catching;
        if (!_raised) Background = catching ? DropCatcher : Clear;
    }

    private static DockItem? DraggedWidget(IDataObject data)
    {
        if (DockDragHelper.ReadString(data, DockDragHelper.ItemFormat) is { } id && AppServices.ConfigService.FindItem(id) is { Kind: DockItemKind.Widget } item
            && AppServices.Config.Items.Contains(item))
            return item;
        return null;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DraggedWidget(e.Data) is not null || e.Data.GetDataPresent(DockDragHelper.NewWidgetFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        var item = DraggedWidget(e.Data);
        bool added = false;
        if (item is null && DockDragHelper.NewWidgetItem(e.Data) is { } fresh)
        {
            item = fresh;
            added = true;
        }
        if (item is null) return;
        e.Handled = true;

        var point = e.GetPosition(_canvas);

        // Dropped on the middle of another card: the two share it (a stack).
        if (CardAt(point, item) is { } target)
        {
            if (added) AppServices.Config.Items.Add(item);
            DesktopStacks.Join(item, target);
            AppServices.ConfigService.ScheduleSave();
            AppServices.Config.NotifyItemsChanged();
            return;
        }

        var (sizedWidth, sizedHeight) = DesktopCells.SizeOf(DesktopCells.Parse(item.DesktopSize));
        var view = Holder(item);
        double width = view is not null ? view.ActualWidth : double.IsNaN(sizedWidth) ? 200 : sizedWidth;
        double height = view?.ActualHeight ?? (double.IsNaN(sizedHeight) ? 120 : sizedHeight);
        // The pointer holds the widget near its top middle.
        var (x, y) = DesktopLayout.Clamp(point.X - width / 2, point.Y - 16, width, height, ActualWidth, ActualHeight);
        // Not over the desktop's icons: the nearest free spot instead.
        (x, y) = DesktopLayout.NearestFree(x, y, width, height, ActualWidth, ActualHeight, IconAreas());
        // New on the desktop: a medium card (widgets placed before 1.5 keep their dock size until changed).
        if (!WidgetDisplays.IsOnDesktop(item)) item.DesktopSize ??= DesktopCells.Format(DesktopSize.Medium);
        item.Surface = DockItem.DesktopSurface;
        item.Display = _device;
        item.DesktopX = x;
        item.DesktopY = y;
        // A stack moves as one card.
        foreach (var member in DesktopStacks.Members(item.StackId))
        {
            member.Display = _device;
            member.DesktopX = x;
            member.DesktopY = y;
        }
        if (added) AppServices.Config.Items.Add(item);
        AppServices.ConfigService.ScheduleSave();
        AppServices.Config.NotifyItemsChanged();
        if (_editing) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, BuildEditLayer);
    }

    /// <summary>The desktop icons on this display, in this window's coordinates (DIP), with a little room around them.</summary>
    private List<(double X, double Y, double W, double H)> IconAreas()
    {
        var areas = new List<(double, double, double, double)>();
        if (_monitor is not { } monitor) return areas;
        double scale = monitor.DpiScale;
        var work = monitor.WorkArea;
        foreach (var r in DesktopIcons.Rects())
        {
            if (r.Right <= work.Left || r.Left >= work.Right || r.Bottom <= work.Top || r.Top >= work.Bottom) continue;
            areas.Add(((r.Left - work.Left) / scale - 4, (r.Top - work.Top) / scale - 4, r.Width / scale + 8, r.Height / scale + 8));
        }
        return areas;
    }

    /// <summary>The card (or stack) whose middle is under the pointer, if it isn't the dragged widget's own.</summary>
    private DockItem? CardAt(Point point, DockItem dragged)
    {
        foreach (var element in _canvas.Children.OfType<FrameworkElement>().Reverse())
        {
            if (element.Visibility != Visibility.Visible || element.ActualWidth <= 0) continue;
            var card = element as WidgetItemView ?? (element as DesktopStackView)?.Cards.ElementAtOrDefault(((DesktopStackView)element).Front);
            if (card is null || card.Item.Id == dragged.Id || dragged.StackId is not null && card.Item.StackId == dragged.StackId) continue;
            double left = Canvas.GetLeft(element), top = Canvas.GetTop(element);
            double w = element.ActualWidth, h = element.ActualHeight;
            // The middle 60%: a drop near the edge only puts the widget next to it.
            if (point.X > left + w * 0.2 && point.X < left + w * 0.8 && point.Y > top + h * 0.2 && point.Y < top + h * 0.8)
                return card.Item;
        }
        return null;
    }

    // ------------------------------------------------------------------ Under or over the windows

    public void SetRaised(bool raised)
    {
        _raised = raised;
        Background = raised ? DropCatcher : _catching ? DropCatcher : Clear;
        _dim.IsHitTestVisible = raised;
        _dim.BeginAnimation(OpacityProperty, new DoubleAnimation(raised ? 1 : 0, TimeSpan.FromMilliseconds(Motion.Level == MotionLevel.Off ? 0 : 200)));
        if (_hwnd == IntPtr.Zero) return;
        if (raised)
        {
            NativeMethods.SetWindowPos(_hwnd, new IntPtr(-1), 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE);
            Activate();
        }
        else
        {
            NativeMethods.SetWindowPos(_hwnd, new IntPtr(-2), 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            SendToBottom();
        }
    }

    private void SendToBottom()
    {
        if (_hwnd != IntPtr.Zero)
            NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_BOTTOM, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    /// <summary>Keeps the window under all others (clicking a widget would otherwise bring it forward).</summary>
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_WINDOWPOSCHANGING && !_raised && lParam != IntPtr.Zero)
        {
            var pos = Marshal.PtrToStructure<WINDOWPOS>(lParam);
            if ((pos.flags & NativeMethods.SWP_NOZORDER) == 0)
            {
                pos.hwndInsertAfter = NativeMethods.HWND_BOTTOM;
                Marshal.StructureToPtr(pos, lParam, false);
            }
        }
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x, y, cx, cy;
        public uint flags;
    }

    public void CloseWindow()
    {
        foreach (var view in _views.Values)
        {
            view.Widget.Detach();
            view.Detach();
        }
        _views.Clear();
        _smartClock?.Stop();
        foreach (var stack in _stacks.Values) stack.SetCards(Array.Empty<WidgetItemView>());
        _stacks.Clear();
        _canvas.Children.Clear();
        Close();
    }
}
