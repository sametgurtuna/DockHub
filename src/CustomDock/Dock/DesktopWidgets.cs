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

    public static void Start()
    {
        if (s_started) return;
        s_started = true;
        AppServices.Config.ItemsChanged += (_, _) => Refresh();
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
            }
            window.Place(monitor);
            window.Sync(items);
        }
        if (s_windows.Count == 0) s_raised = false;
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
        Content = new Grid { Children = { _dim, _canvas } };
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
