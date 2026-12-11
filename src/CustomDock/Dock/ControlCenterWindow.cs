using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Native;
using CustomDock.Widgets;

namespace CustomDock.Dock;

/// <summary>
/// The control center: the quick settings in one panel, like the one on a Mac. Opens from its button on the top bar
/// (or by the dock's clock), from the Control center widget anywhere on the dock, the top bar or the desktop, with a
/// shortcut (Win+Alt+C by default) or from the quick launcher.
///
/// As a popup it closes when it loses focus or on Esc. Pinned (its pin button, or simply dragging it by its header)
/// it stays on the desktop where it was put, behind the windows you click, and comes back after a restart unless it
/// was put away; the button and the shortcut then bring it forward or put it away. Every tile reads the same services the widgets use, so the
/// panel keeps no state of its own besides where it is.
/// </summary>
public sealed partial class ControlCenterWindow : Window
{
    private const double PanelWidth = 360;
    private static ControlCenterWindow? s_instance;
    private static DateTime s_closedAt;

    private readonly FrameworkElement? _anchor;
    private readonly Border _frame;
    private readonly List<Action> _renders = new();
    private readonly List<Action> _unsubscribe = new();
    private Button _pinButton = null!;
    private Button _closeButton = null!;
    private bool _pinned;
    private bool _closing;
    private bool _placed;
    private DateTime _deactivatedAt;

    public static void Toggle() => Toggle(null);

    /// <summary>
    /// Opens the panel by <paramref name="anchor"/> (its button), or puts it away. A pinned panel that other windows
    /// cover comes forward first; the next press puts it away.
    /// </summary>
    public static void Toggle(FrameworkElement? anchor)
    {
        if (s_instance is { IsVisible: true } open)
        {
            // The click on the button took the focus a moment ago: the panel was in front, so this press puts it away.
            bool wasInFront = open.IsActive || DateTime.UtcNow - open._deactivatedAt < TimeSpan.FromMilliseconds(400);
            if (open._pinned && !wasInFront)
            {
                open.Activate();
                return;
            }
            open.CloseCenter();
            return;
        }
        // A click on the button first takes the focus away, which closes a popup: that click must not reopen it.
        if (anchor is not null && DateTime.UtcNow - s_closedAt < TimeSpan.FromMilliseconds(300)) return;
        Open(anchor, activate: true);
    }

    /// <summary>At startup: a panel left pinned on the desktop comes back where it was.</summary>
    public static void RestorePinned()
    {
        var config = AppServices.Config;
        if (!config.ControlCenterPinned || !config.ControlCenterShown || s_instance is not null) return;
        Open(null, activate: false);
    }

    private static void Open(FrameworkElement? anchor, bool activate)
    {
        bool pinned = AppServices.Config.ControlCenterPinned;
        s_instance = new ControlCenterWindow(anchor, pinned) { ShowActivated = activate };
        s_instance.Show();
        if (pinned) AppServices.Config.ControlCenterShown = true;
        if (activate) s_instance.Activate();
    }

    private ControlCenterWindow(FrameworkElement? anchor, bool pinned)
    {
        _anchor = anchor;
        _pinned = pinned;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = !pinned;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = L.T("Control center");

        var layout = new StackPanel { Width = PanelWidth };
        layout.Children.Add(Header());
        layout.Children.Add(TopRow());
        AddIfAny(layout, DisplayTile());
        layout.Children.Add(SoundTile());
        AddIfAny(layout, PowerTile());
        AddIfAny(layout, MediaTile());
        layout.Children.Add(ShortcutRow());

        _frame = new Border
        {
            CornerRadius = new CornerRadius(20),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 6, 10, 4),
            Margin = new Thickness(16),
            Child = layout,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 28, ShadowDepth = 5, Opacity = 0.38 },
            RenderTransformOrigin = new Point(0.5, 0),
            RenderTransform = new ScaleTransform(1, 1),
        };
        _frame.SetResourceReference(Border.BackgroundProperty, "PopupBrush");
        _frame.SetResourceReference(Border.BorderBrushProperty, "PopupBorderBrush");
        // The panel's empty parts move it too, like its header.
        _frame.MouseLeftButtonDown += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, _frame) || ReferenceEquals(e.OriginalSource, layout)) StartDrag(e);
        };
        TextScale.Apply(_frame);
        Content = _frame;
        UpdatePinButtons();

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            WindowEffects.MakeToolWindow(hwnd);
            WindowEffects.SetDarkMode(hwnd, ThemeManager.IsDark);
        };
        Loaded += (_, _) =>
        {
            PlaceOnScreen();
            _placed = true;
            if (ShowActivated)
            {
                NativeMethods.SetForegroundWindow(new WindowInteropHelper(this).Handle);
                Focus();
            }
            RenderAll();
            PlayOpen();
        };
        // Sections that open and close change the height: a popup stays by its button, a pinned panel on the screen.
        SizeChanged += (_, _) =>
        {
            if (_placed && !_closing) KeepOnScreen();
        };
        Activated += (_, _) => _renders.ForEach(r => r());
        Deactivated += (_, _) =>
        {
            _deactivatedAt = DateTime.UtcNow;
            if (!_pinned) CloseCenter();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            CloseCenter();
        };
        Closed += (_, _) =>
        {
            foreach (var undo in _unsubscribe) undo();
            if (ReferenceEquals(s_instance, this)) s_instance = null;
        };
    }

    private static void AddIfAny(Panel layout, UIElement? tile)
    {
        if (tile is not null) layout.Children.Add(tile);
    }

    private void RenderAll()
    {
        foreach (var render in _renders) render();
    }

    /// <summary>Re-renders the panel whenever <paramref name="subscribe"/>'s event fires, until the panel closes.</summary>
    private void Watch(Action<Action> subscribe, Action<Action> unsubscribe)
    {
        void OnChanged() => Dispatcher.BeginInvoke(RenderAll);
        subscribe(OnChanged);
        _unsubscribe.Add(() => unsubscribe(OnChanged));
    }

    // ------------------------------------------------------------------ Header, pinning and dragging

    private UIElement Header()
    {
        var title = WidgetUi.Text("TitleText", L.T("Control center"), 13.5);
        title.FontWeight = FontWeights.SemiBold;
        title.VerticalAlignment = VerticalAlignment.Center;
        title.Margin = new Thickness(4, 0, 0, 0);

        _pinButton = WidgetUi.IconButton("\uE718", "", 26, 12);
        _pinButton.Click += (_, _) => SetPinned(!_pinned);
        _closeButton = WidgetUi.IconButton("\uE711", L.T("Close"), 26, 11);
        _closeButton.Click += (_, _) => CloseCenter();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { _pinButton, _closeButton } };
        var header = new DockPanel { Height = 34, Margin = new Thickness(0, 0, 0, 4), Background = Brushes.Transparent, Cursor = Cursors.SizeAll };
        header.ToolTip = L.T("Drag to put it anywhere on the desktop");
        DockPanel.SetDock(buttons, System.Windows.Controls.Dock.Right);
        header.Children.Add(buttons);
        header.Children.Add(title);
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && FindAncestor<Button>(source) is not null) return;
            StartDrag(e);
        };
        return header;
    }

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        for (; d is not null; d = VisualTreeHelper.GetParent(d))
            if (d is T match) return match;
        return null;
    }

    /// <summary>Dragging the panel pins it where it is dropped.</summary>
    private void StartDrag(MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        e.Handled = true;
        if (!_pinned) SetPinned(true);
        try { DragMove(); }
        catch (InvalidOperationException) { return; }
        KeepOnScreen();
        SavePosition();
    }

    private void SetPinned(bool pinned)
    {
        _pinned = pinned;
        AppServices.Config.ControlCenterPinned = pinned;
        AppServices.Config.ControlCenterShown = pinned;
        Topmost = !pinned;
        UpdatePinButtons();
        if (pinned) SavePosition();
        else Activate();
    }

    private void UpdatePinButtons()
    {
        _pinButton.Content = _pinned ? "\uE77A" : "\uE718";
        _pinButton.ToolTip = _pinned ? L.T("Stop keeping it on the desktop") : L.T("Keep it on the desktop");
        _closeButton.Visibility = _pinned ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SavePosition()
    {
        if (!_placed) return;
        var config = AppServices.Config;
        config.ControlCenterLeft = Math.Round(Left);
        config.ControlCenterTop = Math.Round(Top);
    }

    // ------------------------------------------------------------------ Placement and motion

    private double Scale => PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;

    /// <summary>The work area (in DIPs) of the display the panel is on, or the one the point is on.</summary>
    private Rect WorkAreaAt(double x, double y)
    {
        double scale = Scale;
        int px = (int)(x * scale), py = (int)(y * scale);
        var monitor = MonitorHelper.GetAll().FirstOrDefault(m => px >= m.Bounds.Left && px < m.Bounds.Right && py >= m.Bounds.Top && py < m.Bounds.Bottom)
            ?? MonitorHelper.GetPreferred(AppServices.Config.MonitorDevice);
        var work = monitor.WorkArea;
        return new Rect(work.Left / scale, work.Top / scale, work.Width / scale, work.Height / scale);
    }

    private void PlaceOnScreen()
    {
        double scale = Scale;
        var config = AppServices.Config;
        if (_pinned && config.ControlCenterLeft is { } savedLeft && config.ControlCenterTop is { } savedTop)
        {
            Left = savedLeft;
            Top = savedTop;
            KeepOnScreen();
            return;
        }
        if (_anchor is { IsVisible: true } anchor && PresentationSource.FromVisual(anchor) is not null)
        {
            var topLeft = anchor.PointToScreen(new Point(0, 0));
            var bottomRight = anchor.PointToScreen(new Point(anchor.ActualWidth, anchor.ActualHeight));
            var work = WorkAreaAt((topLeft.X + bottomRight.X) / 2 / scale, (topLeft.Y + bottomRight.Y) / 2 / scale);
            double right = bottomRight.X / scale + _frame.Margin.Right;
            bool below = (topLeft.Y + bottomRight.Y) / 2 / scale < work.Top + work.Height / 2;
            double top = below ? bottomRight.Y / scale - _frame.Margin.Top + 6 : topLeft.Y / scale - ActualHeight + _frame.Margin.Bottom - 6;
            Left = Math.Clamp(right - ActualWidth, work.Left, Math.Max(work.Left, work.Right - ActualWidth));
            Top = Math.Clamp(top, work.Top, Math.Max(work.Top, work.Bottom - ActualHeight));
            _openedBelow = below;
            if (!below) _frame.RenderTransformOrigin = new Point(0.5, 1);
            return;
        }
        var preferred = MonitorHelper.GetPreferred(config.MonitorDevice);
        var area = preferred.WorkArea;
        // Without a button to hang from it opens where a Mac's does: the top right corner.
        Left = area.Right / scale - ActualWidth;
        Top = area.Top / scale;
        _openedBelow = true;
    }

    private bool _openedBelow = true;
    private double _lastHeight;

    /// <summary>After a size change: a popup above its button keeps its bottom edge; everything stays on the screen.</summary>
    private void KeepOnScreen()
    {
        if (!_pinned && !_openedBelow && _lastHeight > 0) Top -= ActualHeight - _lastHeight;
        _lastHeight = ActualHeight;
        var work = WorkAreaAt(Left + ActualWidth / 2, Top + 20);
        Left = Math.Clamp(Left, work.Left - _frame.Margin.Left, Math.Max(work.Left, work.Right - ActualWidth + _frame.Margin.Right));
        Top = Math.Clamp(Top, work.Top - _frame.Margin.Top, Math.Max(work.Top, work.Bottom - ActualHeight + _frame.Margin.Bottom));
    }

    private void PlayOpen()
    {
        _lastHeight = ActualHeight;
        if (Motion.IsReduced)
            return;
        var scale = (ScaleTransform)_frame.RenderTransform;
        var spring = new ElasticEase { Oscillations = 1, Springiness = 6, EasingMode = EasingMode.EaseOut };
        var growX = new DoubleAnimation(0.86, 1, TimeSpan.FromMilliseconds(520)) { EasingFunction = spring };
        var growY = new DoubleAnimation(0.78, 1, TimeSpan.FromMilliseconds(600)) { EasingFunction = spring };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, growX);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, growY);
        _frame.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        Stagger();
    }

    /// <summary>The tiles drift in one after another, like drops settling.</summary>
    private void Stagger()
    {
        if (_frame.Child is not Panel layout) return;
        int index = 0;
        foreach (UIElement child in layout.Children)
        {
            var shift = new TranslateTransform(0, 14);
            child.RenderTransform = shift;
            child.Opacity = 0;
            var delay = TimeSpan.FromMilliseconds(30 + index * 35);
            var ease = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut };
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(380)) { BeginTime = delay, EasingFunction = ease });
            child.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { BeginTime = delay });
            index++;
        }
    }

    private void CloseCenter()
    {
        if (_closing) return;
        _closing = true;
        s_closedAt = DateTime.UtcNow;
        // Put away on purpose: it stays pinned (it opens where it was) but does not come back by itself.
        AppServices.Config.ControlCenterShown = false;
        if (Motion.IsReduced)
        {
            Close();
            return;
        }
        var scale = (ScaleTransform)_frame.RenderTransform;
        var shrink = new DoubleAnimation(0.94, TimeSpan.FromMilliseconds(130)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, shrink);
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(130));
        fade.Completed += (_, _) => Close();
        _frame.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>Puts a popup away, then runs <paramref name="action"/> (shortcuts that open something else).</summary>
    private void CloseThen(Action action)
    {
        if (!_pinned) CloseCenter();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, action);
    }
}
