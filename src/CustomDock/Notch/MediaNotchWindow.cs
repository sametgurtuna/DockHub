using System.Collections.Specialized;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Native;
using CustomDock.Shell;
using Microsoft.Win32;
using static CustomDock.Native.NativeMethods;

namespace CustomDock.Notch;

/// <summary>
/// A small pill at the top center of the main display that shows what is playing (any player that reports to
/// Windows' media controls: Spotify, browsers, Media Player, VLC...). Collapsed it is a cover and level bars; hovering
/// shows the title, clicking opens the cover, progress, volume and controls. It also shows short notices (volume,
/// brightness, charging, audio device) in its compact size.
/// <para>
/// The window is always as large as the expanded pill and transparent around it: a layered window lets clicks on fully
/// transparent pixels through, so only the pill itself takes the mouse. The pill is laid out once at its largest size
/// and only its rounded clip is animated: no layout pass per frame, so the resize stays smooth.
/// </para>
/// </summary>
public sealed partial class MediaNotchWindow : Window
{
    private enum NotchState { Collapsed, Compact, Expanded }

    private readonly record struct PillSize(double W, double H, double R);

    // Pill sizes in DIP before the size setting's scale (width, height, bottom corner radius).
    private static readonly PillSize CollapsedSize = new(164, 30, 13);
    private static readonly PillSize CompactSize = new(300, 50, 20);
    private static readonly PillSize ExpandedSize = new(372, 218, 28);
    private const double WindowWidth = 392;
    private const double WindowHeight = 230;
    private const int GrowMilliseconds = 300;
    private const int ShrinkMilliseconds = 200;

    /// <summary>A paused player keeps the notch this long, then it goes away until playback starts again.</summary>
    private static readonly TimeSpan PausedLinger = TimeSpan.FromSeconds(30);

    private readonly ShellHost _shell;
    private readonly IntPtr _hwnd;
    private readonly Border _pill;
    private readonly RectangleGeometry _clip = new();
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly Grid _collapsedPanel;
    private readonly Grid _compactPanel;
    private readonly Grid _expandedPanel;
    private readonly Grid _activityPanel;

    // Colors change with the style setting, the theme and the cover, so the brushes are kept and recolored.
    private readonly SolidColorBrush _pillBrush = new(Color.FromRgb(0x0E, 0x0F, 0x12));
    private readonly SolidColorBrush _textBrush = new(Colors.White);
    private readonly SolidColorBrush _dimBrush = new(Color.FromRgb(0xA6, 0xAD, 0xB7));
    private readonly SolidColorBrush _faintBrush = new(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
    private readonly SolidColorBrush _accentBrush = new(Color.FromRgb(0x63, 0xE6, 0x8A));
    private readonly SolidColorBrush _coverPlaceholderBrush = new(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));

    // Created up front: the mouse handlers set up in the constructor use them.
    private readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly DispatcherTimer _leaveTimer = new();
    /// <summary>A new song opens the compact view for a moment.</summary>
    private readonly DispatcherTimer _peekTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer _pausedTimer = new(DispatcherPriority.Background) { Interval = PausedLinger };
    /// <summary>Display changes arrive in bursts and before the new layout is final: place again once it has settled.</summary>
    private readonly DispatcherTimer _settleTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1.5) };

    private NotchState _state = NotchState.Collapsed;
    private bool _fullscreen;
    private bool _pausedTooLong;
    private bool _peeking;
    private bool _closing;

    public MediaNotchWindow(ShellHost shell)
    {
        _shell = shell;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = null;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Width = WindowWidth;
        Height = WindowHeight;
        Left = -32000;
        Top = -32000;
        Title = "DockHub Notch";
        SetResourceReference(FontFamilyProperty, "UiFont");
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

        _collapsedPanel = BuildCollapsedPanel();
        _compactPanel = BuildCompactPanel();
        _expandedPanel = BuildExpandedPanel();
        _activityPanel = BuildActivityPanel();

        // Each view sits in a slot of its own size at the top center of the full-size pill.
        var content = new Grid();
        content.Children.Add(Slot(_collapsedPanel, CollapsedSize));
        content.Children.Add(Slot(_compactPanel, CompactSize));
        content.Children.Add(Slot(_activityPanel, CompactSize));
        content.Children.Add(Slot(_expandedPanel, ExpandedSize));
        _pill = new Border
        {
            Background = _pillBrush,
            Width = ExpandedSize.W,
            Height = ExpandedSize.H,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            // The clip also limits hit testing, so the mouse only meets the pill as large as it shows.
            Clip = _clip,
            Child = content,
            Cursor = Cursors.Hand,
            // The size setting scales the drawing from the top center; the layout itself never changes.
            RenderTransform = _scale,
            RenderTransformOrigin = new Point(0.5, 0),
        };
        Content = _pill;
        ApplySize(CollapsedSize, animate: false);
        ShowPanel(_collapsedPanel, animate: false);

        _pill.MouseEnter += (_, _) => { _leaveTimer.Stop(); if (_activity is null && (_state == NotchState.Collapsed || _peeking)) _hoverTimer.Start(); };
        _pill.MouseLeave += (_, _) => { _hoverTimer.Stop(); _leaveTimer.Interval = TimeSpan.FromMilliseconds(_state == NotchState.Expanded ? 600 : 200); _leaveTimer.Start(); };
        _pill.MouseLeftButtonUp += OnPillClick;
        _pill.MouseDown += OnPillMouseDown;
        _pill.MouseWheel += OnPillWheel;

        _hoverTimer.Tick += (_, _) =>
        {
            _hoverTimer.Stop();
            _peeking = false;
            _peekTimer.Stop();
            if (_state == NotchState.Collapsed) SetState(NotchState.Compact);
        };
        _leaveTimer.Tick += (_, _) =>
        {
            _leaveTimer.Stop();
            // An open menu (player list) keeps the pill open.
            if (!_pill.IsMouseOver && !_menuOpen) SetState(NotchState.Collapsed);
        };
        _peekTimer.Tick += (_, _) =>
        {
            _peekTimer.Stop();
            if (_peeking && !_pill.IsMouseOver && _state == NotchState.Compact) SetState(NotchState.Collapsed);
            _peeking = false;
        };
        _pausedTimer.Tick += (_, _) =>
        {
            _pausedTimer.Stop();
            _pausedTooLong = true;
            UpdateVisibility();
        };
        _settleTimer.Tick += (_, _) => { _settleTimer.Stop(); Place(); };

        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        WindowEffects.MakeToolWindow(_hwnd, noActivate: true);
        ManagedShell.Common.Helpers.WindowHelper.ExcludeWindowFromPeek(_hwnd);

        // WPF takes the new display's scale itself (the message is not swallowed); the window is then placed again.
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Place);
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _shell.Manager.FullScreenHelper.FullScreenApps.CollectionChanged += OnFullScreenAppsChanged;
        AppServices.Config.PropertyChanged += OnConfigChanged;
        ThemeManager.ThemeChanged += OnThemeChanged;

        ApplyScale();
        ApplyColors(animate: false);
        UpdateDesktopWatch();
        StartActivities();
        StartMedia();
    }

    // ------------------------------------------------------------------ Lifecycle

    public void CloseNotch()
    {
        if (_closing) return;
        _closing = true;
        _hoverTimer.Stop();
        _leaveTimer.Stop();
        _peekTimer.Stop();
        _pausedTimer.Stop();
        _settleTimer.Stop();
        StopMedia();
        StopActivities();
        StopDesktopWatch();
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _shell.Manager.FullScreenHelper.FullScreenApps.CollectionChanged -= OnFullScreenAppsChanged;
        AppServices.Config.PropertyChanged -= OnConfigChanged;
        ThemeManager.ThemeChanged -= OnThemeChanged;
        Close();
    }

    private void OnConfigChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppConfig.MonitorDevice):
                Place();
                break;
            case nameof(AppConfig.MediaNotchSize):
                ApplyScale();
                break;
            case nameof(AppConfig.MediaNotchStyle):
                ApplyColors(animate: true);
                break;
            case nameof(AppConfig.MediaNotchSimpleBars):
                CloseMeter();
                UpdateBars();
                break;
            case nameof(AppConfig.MediaNotchDesktopOnly):
                UpdateDesktopWatch();
                UpdateVisibility();
                break;
        }
    }

    private void OnThemeChanged() => ApplyColors(animate: false);

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
        => Dispatcher.BeginInvoke(() =>
        {
            if (_closing) return;
            Place();
            UpdateFullscreen();
            _settleTimer.Stop();
            _settleTimer.Start();
        });

    private void OnFullScreenAppsChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateFullscreen();

    private void UpdateFullscreen()
    {
        string device = MainMonitor().DeviceName;
        bool fullscreen = _shell.Manager.FullScreenHelper.FullScreenApps.Any(app =>
            app.screen.IsVirtualScreen || string.Equals(app.screen.DeviceName, device, StringComparison.OrdinalIgnoreCase));
        if (fullscreen == _fullscreen) return;
        _fullscreen = fullscreen;
        if (fullscreen) EndActivity(animate: false);
        UpdateVisibility();
    }

    // ------------------------------------------------------------------ Placement and size

    /// <summary>The main dock's display.</summary>
    private static MonitorInfo MainMonitor() => MonitorHelper.GetPreferred(AppServices.Config.MonitorDevice);

    private static double SizeScale => AppServices.Config.MediaNotchSize switch
    {
        NotchSize.Small => 0.85,
        NotchSize.Large => 1.15,
        _ => 1.0,
    };

    private void ApplyScale()
    {
        double scale = SizeScale;
        _scale.ScaleX = _scale.ScaleY = scale;
        Width = WindowWidth * scale;
        Height = WindowHeight * scale;
        Place();
    }

    /// <summary>Top center of the main display, in physical pixels at that display's scale.</summary>
    private void Place()
    {
        if (_closing || _hwnd == IntPtr.Zero) return;
        var monitor = MainMonitor();
        double dpi = monitor.DpiScale * SizeScale;
        int width = (int)Math.Round(WindowWidth * dpi);
        int height = (int)Math.Round(WindowHeight * dpi);
        int x = monitor.Bounds.Left + (monitor.Bounds.Width - width) / 2;
        int y = monitor.Bounds.Top;
        SetWindowPos(_hwnd, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    // ------------------------------------------------------------------ Visibility and views

    /// <summary>The media part wants the notch: something plays (or paused a moment ago), and the desktop rule allows it.</summary>
    private bool MediaWanted
    {
        get
        {
            var media = AppServices.Media.Current;
            return media.HasSession && (media.IsPlaying || !_pausedTooLong)
                   && (!AppServices.Config.MediaNotchDesktopOnly || _desktopInFront);
        }
    }

    private void UpdateVisibility()
    {
        if (_closing) return;
        bool wanted = !_fullscreen && (MediaWanted || _activity is not null);
        if (wanted && !IsVisible)
        {
            // Appear small, then grow into the current view.
            _state = NotchState.Collapsed;
            ApplySize(CollapsedSize, animate: false);
            Show();
            Place();
            ApplyView(animate: _activity is not null);
        }
        else if (!wanted && IsVisible)
        {
            _peeking = false;
            _peekTimer.Stop();
            Hide();
            _state = NotchState.Collapsed;
            ApplyView(animate: false);
        }
        UpdateBars();
        UpdateSecondTick();
    }

    private (Grid Panel, PillSize Size) CurrentView()
    {
        if (_activity is not null) return (_activityPanel, CompactSize);
        return _state switch
        {
            NotchState.Compact => (_compactPanel, CompactSize),
            NotchState.Expanded => (_expandedPanel, ExpandedSize),
            _ => (_collapsedPanel, CollapsedSize),
        };
    }

    private void ApplyView(bool animate)
    {
        var (panel, size) = CurrentView();
        bool motion = animate && Motion.Level != MotionLevel.Off;
        ApplySize(size, motion);
        ShowPanel(panel, motion);
        UpdateSecondTick();
        UpdateBars();
    }

    private void SetState(NotchState state, bool animate = true)
    {
        if (state == _state && animate) return;
        _state = state;
        ApplyView(animate);
        if (state == NotchState.Expanded) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, OnExpanded);
    }

    /// <summary>The clip for a pill size: centered, its top corners pushed above the window so only the bottom ones round.</summary>
    private static Rect ClipRect(PillSize size)
        => new((ExpandedSize.W - size.W) / 2, -size.R, size.W, size.H + size.R);

    private void ApplySize(PillSize size, bool animate)
    {
        var rect = ClipRect(size);
        if (!animate)
        {
            _clip.BeginAnimation(RectangleGeometry.RectProperty, null);
            _clip.BeginAnimation(RectangleGeometry.RadiusXProperty, null);
            _clip.BeginAnimation(RectangleGeometry.RadiusYProperty, null);
            _clip.Rect = rect;
            _clip.RadiusX = _clip.RadiusY = size.R;
            return;
        }
        // Growing springs out a little past its size and settles, shrinking is quicker and plain.
        bool grow = size.W * size.H > _clip.Rect.Width * (_clip.Rect.Height - _clip.RadiusY);
        IEasingFunction ease = grow && !Motion.IsReduced
            ? new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.28 }
            : new QuinticEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(Motion.IsReduced ? 120 : grow ? GrowMilliseconds : ShrinkMilliseconds);
        _clip.BeginAnimation(RectangleGeometry.RectProperty,
            new RectAnimation(rect, duration) { EasingFunction = ease }, HandoffBehavior.SnapshotAndReplace);
        var radius = new DoubleAnimation(size.R, duration) { EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut } };
        _clip.BeginAnimation(RectangleGeometry.RadiusXProperty, radius, HandoffBehavior.SnapshotAndReplace);
        _clip.BeginAnimation(RectangleGeometry.RadiusYProperty, radius, HandoffBehavior.SnapshotAndReplace);
    }

    private void ShowPanel(Grid target, bool animate)
    {
        foreach (var panel in new[] { _collapsedPanel, _compactPanel, _activityPanel, _expandedPanel })
        {
            bool shown = ReferenceEquals(panel, target);
            panel.IsHitTestVisible = shown;
            // The new view comes in a beat after the pill starts to move; the old one is gone almost at once.
            if (animate)
                panel.BeginAnimation(OpacityProperty, new DoubleAnimation(shown ? 1 : 0, TimeSpan.FromMilliseconds(shown ? 170 : 70))
                {
                    BeginTime = TimeSpan.FromMilliseconds(shown ? 60 : 0),
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                }, HandoffBehavior.SnapshotAndReplace);
            else
            {
                panel.BeginAnimation(OpacityProperty, null);
                panel.Opacity = shown ? 1 : 0;
            }
        }
    }

    // ------------------------------------------------------------------ Input

    private void OnPillClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_activity is not null)
        {
            // A click on a notice dismisses it.
            EndActivity(animate: true);
            return;
        }
        _peeking = false;
        _peekTimer.Stop();
        SetState(_state == NotchState.Expanded ? NotchState.Compact : NotchState.Expanded);
    }

    private void OnPillMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;
        _ = AppServices.Media.PlayPauseAsync();
        e.Handled = true;
    }

    // ------------------------------------------------------------------ Building blocks

    private static Grid Slot(FrameworkElement view, PillSize size)
    {
        var slot = new Grid { Width = size.W, Height = size.H, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        slot.Children.Add(view);
        return slot;
    }

    private Border Cover(double size, double radius) => new()
    {
        Width = size,
        Height = size,
        CornerRadius = new CornerRadius(radius),
        Background = _coverPlaceholderBrush,
        VerticalAlignment = VerticalAlignment.Center,
        RenderTransformOrigin = new Point(0.5, 0.5),
        RenderTransform = new ScaleTransform(1, 1),
    };

    private static TextBlock Text(double size, Brush brush, FontWeight weight) => new()
    {
        FontSize = size,
        Foreground = brush,
        FontWeight = weight,
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.NoWrap,
    };

    private TextBlock IconText(string glyph, double size, Brush brush)
    {
        var text = new TextBlock
        {
            Text = glyph,
            FontSize = size,
            Foreground = brush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        text.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        return text;
    }

    /// <summary>A row of auto, star and auto columns (the middle one takes the rest of the width).</summary>
    private static Grid Columns(Thickness margin, params UIElement[] children)
    {
        var grid = new Grid { Margin = margin };
        for (int i = 0; i < children.Length; i++)
        {
            bool middle = children.Length > 2 ? i == 1 : i == children.Length - 1;
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = middle ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            Grid.SetColumn(children[i], i);
            grid.Children.Add(children[i]);
        }
        return grid;
    }

    /// <summary>A borderless icon button; the button marks the mouse-up as handled, so the pill's click does not also run.</summary>
    private Button IconButton(string glyph, double size, string name, Action action, double width = 40)
    {
        var text = IconText(glyph, size, _textBrush);
        var face = new Border { Width = width, Height = 32, CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Child = text };
        var button = new Button
        {
            Content = face,
            Margin = new Thickness(3, 0, 3, 0),
            Cursor = Cursors.Hand,
            Focusable = false,
            Template = PlainButtonTemplate,
        };
        AutomationProperties.SetName(button, name);
        button.MouseEnter += (_, _) => face.Background = _faintBrush;
        button.MouseLeave += (_, _) => face.Background = Brushes.Transparent;
        button.IsEnabledChanged += (_, _) => face.Opacity = button.IsEnabled ? 1 : 0.35;
        button.Click += (_, _) => action();
        return button;
    }

    private static TextBlock GlyphOf(Button button) => (TextBlock)((Border)button.Content).Child;

    /// <summary>A button that draws only its content (no system chrome).</summary>
    private static readonly ControlTemplate PlainButtonTemplate = CreatePlainTemplate();

    private static ControlTemplate CreatePlainTemplate()
    {
        var template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        template.Seal();
        return template;
    }
}
