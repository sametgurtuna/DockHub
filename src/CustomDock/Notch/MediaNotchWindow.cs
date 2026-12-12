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
using CustomDock.Services;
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
/// and only its rounded clip moves, driven by springs once per frame: no layout pass per frame, and a change of mind
/// halfway (the pointer leaves while it opens) turns around smoothly instead of starting a new animation from rest.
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
    // Room around the expanded pill for the springs to swing a little past its size. The pill is laid out at this
    // size; the window itself is only this large while the expanded view is open (see UpdateWindowSize).
    private const double WindowWidth = 392;
    private const double WindowHeight = 230 + LyricLineHeight * LyricRows + 14;
    private const double SmallWindowWidth = 340;
    private const double SmallWindowHeight = 64;

    /// <summary>The pill appears from, and goes back into, a thin line at the top edge.</summary>
    private static readonly PillSize HiddenSize = new(90, 0, 13);

    /// <summary>A paused player keeps the notch this long, then it goes away until playback starts again.</summary>
    private static readonly TimeSpan PausedLinger = TimeSpan.FromSeconds(30);

    private readonly ShellHost _shell;
    private readonly IntPtr _hwnd;
    private readonly Border _pill;
    private readonly RectangleGeometry _clip = new();
    private System.Windows.Shapes.Path _rim = null!;
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly Spring _width = new(HiddenSize.W);
    private readonly Spring _height = new(HiddenSize.H);
    private readonly Spring _radius = new(HiddenSize.R, 0.05);
    private readonly SpringGroup _springs;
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
    private readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(90) };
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
    /// <summary>The pill is out (the window itself stays on screen, fully transparent, while it is not).</summary>
    private bool _shown;
    /// <summary>Shrinking back into the edge.</summary>
    private bool _hiding;
    /// <summary>The window is at its full size (the expanded view, or a pill larger than the small window).</summary>
    private bool _largeWindow;
    /// <summary>The expanded view's slower reads (volume, players) wait until it has finished opening.</summary>
    private bool _expandPending;
    private Grid? _shownPanel;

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

        _springs = new SpringGroup(ApplyClip, _width, _height, _radius);
        _springs.Settled += OnSpringsSettled;

        _collapsedPanel = BuildCollapsedPanel();
        _compactPanel = BuildCompactPanel();
        _expandedPanel = BuildExpandedPanel();
        _activityPanel = BuildActivityPanel();
        _livePanel = BuildLivePanel();

        // Each view sits in a slot of its own size at the top center of the full-size pill.
        var content = new Grid();
        content.Children.Add(Slot(_collapsedPanel, CollapsedSize));
        content.Children.Add(Slot(_livePanel, CollapsedSize));
        content.Children.Add(Slot(_compactPanel, CompactSize));
        content.Children.Add(Slot(_activityPanel, CompactSize));
        content.Children.Add(Slot(_expandedPanel, ExpandedLyricsSize));
        content.Children.Add(_confetti);
        _rim = LiquidRim.For(_clip);
        _rim.HorizontalAlignment = HorizontalAlignment.Center;
        _rim.VerticalAlignment = VerticalAlignment.Top;
        _rim.Width = WindowWidth;
        _rim.Height = WindowHeight;
        _pill = new Border
        {
            Background = _pillBrush,
            Width = WindowWidth,
            Height = WindowHeight,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            // The clip also limits hit testing, so the mouse only meets the pill as large as it shows.
            Clip = _clip,
            Child = content,
            Cursor = Cursors.Hand,
        };
        // The size setting scales the whole layout, so the window and everything in it shrink or grow together. A
        // smaller window shows the top center of it.
        Content = new Grid
        {
            Width = WindowWidth,
            Height = WindowHeight,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            LayoutTransform = _scale,
            Children = { _pill, _rim },
        };
        ApplySize(HiddenSize, animate: false);
        ShowPanel(_collapsedPanel, animate: false);

        _pill.MouseEnter += (_, _) =>
        {
            _leaveTimer.Stop();
            if (_activity is null && _shown && !_hiding && (_state == NotchState.Collapsed || _peeking)) _hoverTimer.Start();
        };
        _pill.MouseLeave += (_, _) =>
        {
            _hoverTimer.Stop();
            _leaveTimer.Interval = TimeSpan.FromMilliseconds(_state == NotchState.Expanded ? 450 : 250);
            _leaveTimer.Start();
        };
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
            if (_pill.IsMouseOver) return;
            // An open menu (player list) or a drag that left the pill (the volume slider) keeps it open.
            if (_menuOpen || Mouse.Captured is DependencyObject captured && IsInPill(captured))
            {
                _leaveTimer.Start();
                return;
            }
            SetState(NotchState.Collapsed);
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
        StartLive();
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
        _springs.Stop();
        _activityTimer.Stop();
        StopMedia();
        StopLive();
        StopActivities();
        StopDesktopWatch();
        NotchPalette.SetCover(null);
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
            case nameof(AppConfig.MediaNotchDisplay):
                Place();
                UpdateFullscreen();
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
            case nameof(AppConfig.MediaNotchNoActivities):
                StartActivities();
                break;
            case nameof(AppConfig.NotchLyricsOff):
                SetLyrics("", Lyrics.None);
                if (_state == NotchState.Expanded) LoadLyrics();
                break;
            case nameof(AppConfig.MediaNotchNoRain):
                UpdateRain();
                break;
            case nameof(AppConfig.MediaNotchNoLive):
                RenderLive();
                UpdateVisibility();
                break;
        }
    }

    private void OnThemeChanged()
    {
        ApplyColors(animate: false);
        LiquidRim.Update(_rim);
    }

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

    /// <summary>
    /// The display chosen for the notch, or the main dock's display when none is chosen or the chosen one is not
    /// connected right now.
    /// </summary>
    private static MonitorInfo MainMonitor()
    {
        var config = AppServices.Config;
        if (config.MediaNotchDisplay is { } device
            && MonitorHelper.GetAll().FirstOrDefault(m => string.Equals(m.DeviceName, device, StringComparison.OrdinalIgnoreCase)) is { } chosen)
            return chosen;
        return MonitorHelper.GetPreferred(config.MonitorDevice);
    }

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
        Place();
    }

    /// <summary>
    /// The window is drawn whole on every frame that changes, so it is kept small unless the expanded view needs the
    /// room: it grows before the pill opens and shrinks once the pill has settled small again.
    /// </summary>
    private void UpdateWindowSize(bool growOnly)
    {
        bool fitsSmall = Math.Max(_width.Value, _width.Target) <= SmallWindowWidth - 8
                         && Math.Max(_height.Value, _height.Target) <= SmallWindowHeight - 6;
        bool large = !fitsSmall;
        if (large == _largeWindow || (growOnly && !large)) return;
        _largeWindow = large;
        Place();
    }

    /// <summary>Top center of the main display, in physical pixels at that display's scale.</summary>
    private void Place()
    {
        if (_closing || _hwnd == IntPtr.Zero) return;
        var monitor = MainMonitor();
        double dpi = monitor.DpiScale * SizeScale;
        int width = (int)Math.Round((_largeWindow ? WindowWidth : SmallWindowWidth) * dpi);
        int height = (int)Math.Round((_largeWindow ? WindowHeight : SmallWindowHeight) * dpi);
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

    private bool Animated => Motion.Level != MotionLevel.Off;

    /// <summary>
    /// Shows or hides the pill. The window itself stays on screen, fully transparent and click-through while the pill is
    /// in (so nothing has to be created or shown at the moment the pill is needed); it is only hidden over a full screen
    /// app, where a window on top can cost the app frames.
    /// </summary>
    private void UpdateVisibility()
    {
        if (_closing) return;
        if (_fullscreen)
        {
            if (IsVisible) Hide();
            if (_shown || _hiding) FinishHiding();
            UpdateBars();
            UpdateSecondTick();
            return;
        }
        if (!IsVisible)
        {
            ApplySize(HiddenSize, animate: false);
            ShowPanel(null, animate: false);
            Show();
            Place();
        }

        bool wanted = MediaWanted || _activity is not null || ShownTimer is not null;
        if (wanted && _shown && !_hiding && !MediaWanted && _activity is null && _state == NotchState.Expanded)
        {
            // The music stopped while its full view was open and a timer keeps the notch: back to the timer.
            _state = _pill.IsMouseOver ? NotchState.Compact : NotchState.Collapsed;
            ApplyView(animate: true);
        }
        else if (wanted && _shown && !_hiding && !ReferenceEquals(CurrentView().Panel, _shownPanel))
        {
            // The same notch, a different view: a timer started or ended next to the music, or the music came or went.
            ApplyView(animate: true);
        }
        if (wanted && (!_shown || _hiding))
        {
            // Grow out of a thin line at the top edge into the current view.
            if (!_shown) _state = NotchState.Collapsed;
            _shown = true;
            _hiding = false;
            ApplyView(animate: true);
        }
        else if (!wanted && _shown && !_hiding)
        {
            _peeking = false;
            _peekTimer.Stop();
            _hoverTimer.Stop();
            _leaveTimer.Stop();
            _state = NotchState.Collapsed;
            if (Animated)
            {
                // Shrink back into the edge (see OnSpringsSettled).
                _hiding = true;
                ShowPanel(null, animate: true);
                ApplySize(HiddenSize, animate: true);
            }
            else
            {
                FinishHiding();
            }
        }
        UpdateBars();
        UpdateSecondTick();
    }

    private void FinishHiding()
    {
        _hiding = false;
        _shown = false;
        _state = NotchState.Collapsed;
        ApplySize(HiddenSize, animate: false);
        ShowPanel(null, animate: false);
        UpdateWindowSize(growOnly: false);
    }

    private void OnSpringsSettled()
    {
        if (_hiding)
        {
            FinishHiding();
            UpdateBars();
            return;
        }
        UpdateWindowSize(growOnly: false);
        if (_expandPending && _state == NotchState.Expanded && _activity is null)
        {
            _expandPending = false;
            OnExpanded();
        }
    }

    private (Grid Panel, PillSize Size) CurrentView()
    {
        if (_activity is not null) return (_activityPanel, CompactSize);
        if (LiveOnly) return _state == NotchState.Collapsed ? (_livePanel, CollapsedSize) : (_activityPanel, CompactSize);
        return _state switch
        {
            NotchState.Compact => (_compactPanel, CompactSize),
            NotchState.Expanded => (_expandedPanel, LyricsShown ? ExpandedLyricsSize : ExpandedSize),
            _ => (_collapsedPanel, CollapsedSize),
        };
    }

    private void ApplyView(bool animate)
    {
        if (_hiding) return;
        var (panel, size) = CurrentView();
        RenderLive();
        bool motion = animate && Animated;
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
        if (state != NotchState.Expanded)
        {
            _expandPending = false;
            return;
        }
        // Reading the volume and the player list takes a moment: done once the pill has opened, not on its first frame.
        _expandPending = true;
        if (!_springs.IsRunning) Dispatcher.BeginInvoke(DispatcherPriority.Background, OnSpringsSettled);
    }

    private bool IsInPill(DependencyObject element)
    {
        for (DependencyObject? node = element; node is not null; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (ReferenceEquals(node, _pill)) return true;
        return false;
    }

    /// <summary>
    /// Moves the pill toward a size. Growing springs a touch past it and settles; shrinking is a little quicker and does
    /// not bounce. A new size while it moves keeps the current speed.
    /// </summary>
    private void ApplySize(PillSize size, bool animate)
    {
        bool grow = size.W * size.H > _width.Target * _height.Target;
        _width.Target = size.W;
        _height.Target = size.H;
        _radius.Target = size.R;
        UpdateWindowSize(growOnly: true);
        if (!animate || !Animated)
        {
            _springs.SnapAll();
            UpdateWindowSize(growOnly: false);
            return;
        }
        double response = Motion.IsReduced ? 0.22 : grow ? 0.42 : 0.34;
        double damping = Motion.IsReduced || !grow ? 1.0 : 0.8;
        foreach (var spring in new[] { _width, _height, _radius })
        {
            spring.Response = response;
            spring.Damping = damping;
        }
        _springs.Start();
    }

    /// <summary>The clip for the springs' current size: centered, its top corners above the window so only the bottom ones round.</summary>
    private void ApplyClip()
    {
        double width = Math.Max(0, _width.Value);
        double height = Math.Max(0, _height.Value);
        double radius = Math.Clamp(_radius.Value, 0, Math.Min(width / 2, 40));
        _clip.Rect = new Rect((WindowWidth - width) / 2, -radius, width, height + radius);
        _clip.RadiusX = _clip.RadiusY = radius;
    }

    private void ShowPanel(Grid? target, bool animate)
    {
        _shownPanel = target;
        // Panels are built after the first call (from the constructor), so the titles may not exist yet.
        if (_compactTitle is not null) UpdateMarquees();
        foreach (var panel in new[] { _collapsedPanel, _livePanel, _compactPanel, _activityPanel, _expandedPanel })
        {
            bool shown = ReferenceEquals(panel, target);
            panel.IsHitTestVisible = shown;
            if (shown) panel.Visibility = Visibility.Visible;
            if (!animate || !Animated)
            {
                panel.BeginAnimation(OpacityProperty, null);
                panel.Opacity = shown ? 1 : 0;
                if (!shown) panel.Visibility = Visibility.Hidden;
                continue;
            }
            if (!shown && panel.Visibility != Visibility.Visible) continue;
            // The new view fades in a beat after the pill starts to move; the old one is gone almost at once. A view
            // that is faded out stops being drawn.
            var fade = new DoubleAnimation(shown ? 1 : 0, TimeSpan.FromMilliseconds(shown ? 180 : 80))
            {
                BeginTime = TimeSpan.FromMilliseconds(shown ? 70 : 0),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            };
            if (!shown)
            {
                var faded = panel;
                fade.Completed += (_, _) => { if (!ReferenceEquals(_shownPanel, faded)) faded.Visibility = Visibility.Hidden; };
            }
            panel.BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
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
        _hoverTimer.Stop();
        // A timer alone has no full view: a click shows its details, as hovering does.
        if (LiveOnly)
        {
            if (_state == NotchState.Collapsed) SetState(NotchState.Compact);
            return;
        }
        // A click opens the full view. Once open, a click that misses a control does nothing: the pill closes when the
        // pointer leaves it, so a near miss never snaps it shut under the hand.
        if (_state != NotchState.Expanded) SetState(NotchState.Expanded);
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
