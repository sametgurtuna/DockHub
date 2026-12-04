using System.Collections.Specialized;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Native;
using CustomDock.Services;
using CustomDock.Shell;
using Microsoft.Win32;
using static CustomDock.Native.NativeMethods;
using MediaState = CustomDock.Services.MediaState;

namespace CustomDock.Notch;

/// <summary>
/// A small black pill at the top center of the main display that shows what is playing (any player that reports to
/// Windows' media controls: Spotify, browsers, Media Player, VLC...). Collapsed it is a cover and a few level bars;
/// hovering shows the title, clicking opens the cover, progress and controls.
/// <para>
/// The window is always as large as the expanded pill and transparent around it: a layered window lets clicks on fully
/// transparent pixels through, so only the pill itself takes the mouse. The pill grows and shrinks inside the window.
/// </para>
/// </summary>
public sealed class MediaNotchWindow : Window
{
    private enum NotchState { Collapsed, Compact, Expanded }

    // Pill sizes in DIP (width, height, bottom corner radius).
    private static readonly (double W, double H, double R) CollapsedSize = (164, 30, 13);
    private static readonly (double W, double H, double R) CompactSize = (300, 50, 20);
    private static readonly (double W, double H, double R) ExpandedSize = (372, 156, 28);
    private const double WindowWidth = 392;
    private const double WindowHeight = 168;
    private const int ResizeMilliseconds = 220;

    /// <summary>A paused player keeps the notch this long, then it goes away until playback starts again.</summary>
    private static readonly TimeSpan PausedLinger = TimeSpan.FromSeconds(30);

    private static readonly Brush PillBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x0E, 0x0F, 0x12)));
    private static readonly Brush TextBrush = Frozen(new SolidColorBrush(Colors.White));
    private static readonly Brush DimTextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xA6, 0xAD, 0xB7)));
    private static readonly Brush TrackBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush CoverPlaceholderBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x2A, 0x2D, 0x33)));
    private static readonly Brush BarBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x63, 0xE6, 0x8A)));

    private readonly ShellHost _shell;
    private readonly IntPtr _hwnd;
    private readonly Border _pill;
    private readonly Grid _collapsedPanel;
    private readonly Grid _compactPanel;
    private readonly Grid _expandedPanel;

    private readonly Border _collapsedCover;
    private readonly Border _compactCover;
    private readonly Border _expandedCover;
    private readonly LevelBars _collapsedBars;
    private readonly LevelBars _compactBars;
    private readonly TextBlock _compactTitle;
    private readonly TextBlock _compactSubtitle;
    private readonly TextBlock _expandedTitle;
    private readonly TextBlock _expandedArtist;
    private readonly TextBlock _expandedAlbum;
    private readonly Border _progressTrack;
    private readonly Border _progressFill;
    private readonly TextBlock _elapsed;
    private readonly TextBlock _remaining;
    private readonly Button _previousButton;
    private readonly Button _playPauseButton;
    private readonly Button _nextButton;

    private readonly DispatcherTimer _hoverTimer;
    private readonly DispatcherTimer _leaveTimer;
    private readonly DispatcherTimer _peekTimer;
    private readonly DispatcherTimer _pausedTimer;
    private readonly DispatcherTimer _settleTimer;

    private NotchState _state = NotchState.Collapsed;
    private bool _fullscreen;
    private bool _pausedTooLong;
    private bool _peeking;
    private bool _secondTickSubscribed;
    private bool _closing;
    private string _trackKey = "";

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

        // ---- Collapsed: cover on the left, level bars on the right.
        _collapsedCover = Cover(18, 5);
        _collapsedBars = new LevelBars(3, 12) { HorizontalAlignment = HorizontalAlignment.Right };
        _collapsedPanel = new Grid { Margin = new Thickness(14, 0, 14, 0) };
        _collapsedPanel.Children.Add(Align(_collapsedCover, HorizontalAlignment.Left));
        _collapsedPanel.Children.Add(_collapsedBars);

        // ---- Compact: cover, title and artist, level bars.
        _compactCover = Cover(32, 8);
        _compactTitle = Text(12.5, TextBrush, FontWeights.SemiBold);
        _compactSubtitle = Text(11, DimTextBrush, FontWeights.Normal);
        _compactBars = new LevelBars(3, 14);
        var compactText = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
        compactText.Children.Add(_compactTitle);
        compactText.Children.Add(_compactSubtitle);
        _compactPanel = Columns(new Thickness(10, 0, 16, 0), _compactCover, compactText, _compactBars);

        // ---- Expanded: large cover with the texts, progress, controls.
        _expandedCover = Cover(64, 12);
        _expandedTitle = Text(14, TextBrush, FontWeights.SemiBold);
        _expandedArtist = Text(12, DimTextBrush, FontWeights.Normal);
        _expandedAlbum = Text(11, DimTextBrush, FontWeights.Normal);
        var expandedText = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        expandedText.Children.Add(_expandedTitle);
        expandedText.Children.Add(_expandedArtist);
        expandedText.Children.Add(_expandedAlbum);
        var header = Columns(new Thickness(0), _expandedCover, expandedText);

        _progressFill = new Border { Background = TextBrush, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        _progressTrack = new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = TrackBrush,
            Child = _progressFill,
            Cursor = Cursors.Hand,
            Margin = new Thickness(0, 12, 0, 4),
        };
        // A taller, invisible strip around the 4 px track makes it easy to hit.
        var progressHit = new Border { Background = Brushes.Transparent, Child = _progressTrack, Cursor = Cursors.Hand };
        progressHit.MouseLeftButtonUp += OnProgressClick;
        AutomationProperties.SetName(progressHit, L.T("Position"));
        _elapsed = Text(10, DimTextBrush, FontWeights.Normal);
        _remaining = Text(10, DimTextBrush, FontWeights.Normal);
        _remaining.HorizontalAlignment = HorizontalAlignment.Right;
        var times = new Grid();
        times.Children.Add(_elapsed);
        times.Children.Add(_remaining);

        _previousButton = ControlButton("", 14, L.T("Previous"), () => _ = AppServices.Media.PreviousAsync());
        _playPauseButton = ControlButton("", 18, L.T("Play"), () => _ = AppServices.Media.PlayPauseAsync());
        _nextButton = ControlButton("", 14, L.T("Next"), () => _ = AppServices.Media.NextAsync());
        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
        controls.Children.Add(_previousButton);
        controls.Children.Add(_playPauseButton);
        controls.Children.Add(_nextButton);

        var expandedStack = new StackPanel { Margin = new Thickness(18, 16, 18, 10) };
        expandedStack.Children.Add(header);
        expandedStack.Children.Add(progressHit);
        expandedStack.Children.Add(times);
        expandedStack.Children.Add(controls);
        _expandedPanel = new Grid();
        _expandedPanel.Children.Add(expandedStack);

        var content = new Grid();
        content.Children.Add(_collapsedPanel);
        content.Children.Add(_compactPanel);
        content.Children.Add(_expandedPanel);
        _pill = new Border
        {
            Background = PillBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            ClipToBounds = true,
            Child = content,
            Cursor = Cursors.Hand,
        };
        Content = _pill;
        ApplySize(CollapsedSize, animate: false);
        ShowPanel(NotchState.Collapsed, animate: false);

        _pill.MouseEnter += (_, _) => { _leaveTimer.Stop(); if (_state == NotchState.Collapsed || _peeking) _hoverTimer.Start(); };
        _pill.MouseLeave += (_, _) => { _hoverTimer.Stop(); _leaveTimer.Interval = TimeSpan.FromMilliseconds(_state == NotchState.Expanded ? 700 : 250); _leaveTimer.Start(); };
        _pill.MouseLeftButtonUp += OnPillClick;
        _pill.MouseDown += OnPillMouseDown;
        _pill.MouseWheel += OnPillWheel;

        _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _hoverTimer.Tick += (_, _) =>
        {
            _hoverTimer.Stop();
            _peeking = false;
            _peekTimer.Stop();
            if (_state == NotchState.Collapsed) SetState(NotchState.Compact);
        };
        _leaveTimer = new DispatcherTimer();
        _leaveTimer.Tick += (_, _) =>
        {
            _leaveTimer.Stop();
            if (!_pill.IsMouseOver) SetState(NotchState.Collapsed);
        };
        // A new song opens the compact view for a moment.
        _peekTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _peekTimer.Tick += (_, _) =>
        {
            _peekTimer.Stop();
            if (_peeking && !_pill.IsMouseOver && _state == NotchState.Compact) SetState(NotchState.Collapsed);
            _peeking = false;
        };
        _pausedTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = PausedLinger };
        _pausedTimer.Tick += (_, _) =>
        {
            _pausedTimer.Stop();
            _pausedTooLong = true;
            UpdateVisibility();
        };
        // Display changes arrive in bursts and before the new layout is final: place again once it has settled.
        _settleTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1.5) };
        _settleTimer.Tick += (_, _) => { _settleTimer.Stop(); Place(); };

        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        WindowEffects.MakeToolWindow(_hwnd, noActivate: true);
        ManagedShell.Common.Helpers.WindowHelper.ExcludeWindowFromPeek(_hwnd);

        // WPF takes the new display's scale itself (the message is not swallowed); the window is then placed again.
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Place);
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _shell.Manager.FullScreenHelper.FullScreenApps.CollectionChanged += OnFullScreenAppsChanged;
        AppServices.Config.PropertyChanged += OnConfigChanged;
        AppServices.Media.Changed += OnMediaChanged;
        _ = AppServices.Media.EnsureStartedAsync();
        OnMediaChanged();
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
        SubscribeSecondTick(false);
        _collapsedBars.SetPlaying(false);
        _compactBars.SetPlaying(false);
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _shell.Manager.FullScreenHelper.FullScreenApps.CollectionChanged -= OnFullScreenAppsChanged;
        AppServices.Config.PropertyChanged -= OnConfigChanged;
        AppServices.Media.Changed -= OnMediaChanged;
        Close();
    }

    private void OnConfigChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppConfig.MonitorDevice)) Place();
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
        UpdateVisibility();
    }

    // ------------------------------------------------------------------ Placement

    /// <summary>The main dock's display.</summary>
    private static MonitorInfo MainMonitor() => MonitorHelper.GetPreferred(AppServices.Config.MonitorDevice);

    /// <summary>Top center of the main display, in physical pixels at that display's scale.</summary>
    private void Place()
    {
        if (_closing || _hwnd == IntPtr.Zero) return;
        var monitor = MainMonitor();
        double dpi = monitor.DpiScale;
        int width = (int)Math.Round(WindowWidth * dpi);
        int height = (int)Math.Round(WindowHeight * dpi);
        int x = monitor.Bounds.Left + (monitor.Bounds.Width - width) / 2;
        int y = monitor.Bounds.Top;
        SetWindowPos(_hwnd, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    // ------------------------------------------------------------------ Media

    private void OnMediaChanged()
    {
        if (_closing) return;
        var media = AppServices.Media.Current;

        if (media.IsPlaying)
        {
            _pausedTimer.Stop();
            _pausedTooLong = false;
        }
        else if (media.HasSession && !_pausedTimer.IsEnabled && !_pausedTooLong)
        {
            _pausedTimer.Start();
        }

        string key = media.HasSession ? $"{media.SourceApp}|{media.Title}|{media.Artist}" : "";
        bool newTrack = key.Length > 0 && key != _trackKey && _trackKey.Length > 0;
        _trackKey = key;

        Render(media);
        UpdateVisibility();

        if (newTrack && IsVisible && _state == NotchState.Collapsed && !_pill.IsMouseOver)
        {
            _peeking = true;
            SetState(NotchState.Compact);
            _peekTimer.Stop();
            _peekTimer.Start();
        }
    }

    private void Render(MediaState media)
    {
        string title = media.Title.Length > 0 ? media.Title : L.T("Nothing playing");
        string subtitle = string.Join(" · ", new[] { media.Artist, media.SourceApp }.Where(s => !string.IsNullOrWhiteSpace(s)));

        SetCover(_collapsedCover, media.Thumbnail);
        SetCover(_compactCover, media.Thumbnail);
        SetCover(_expandedCover, media.Thumbnail);

        _compactTitle.Text = title;
        _compactSubtitle.Text = subtitle;
        _compactSubtitle.Visibility = subtitle.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _expandedTitle.Text = title;
        _expandedArtist.Text = media.Artist;
        _expandedArtist.Visibility = media.Artist.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _expandedAlbum.Text = media.Album;
        _expandedAlbum.Visibility = media.Album.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        SetGlyph(_playPauseButton, media.IsPlaying ? "" : "");
        AutomationProperties.SetName(_playPauseButton, media.IsPlaying ? L.T("Pause") : L.T("Play"));
        _playPauseButton.IsEnabled = media.CanPlayPause;
        _previousButton.IsEnabled = media.CanPrevious;
        _nextButton.IsEnabled = media.CanNext;

        AutomationProperties.SetName(_pill, media.HasSession
            ? L.T("Now playing") + ": " + (subtitle.Length > 0 ? $"{title}, {subtitle}" : title)
            : L.T("Nothing playing"));

        UpdateBars(media);
        UpdateProgress();
    }

    private void UpdateBars(MediaState media)
    {
        bool animate = media.IsPlaying && IsVisible && !_closing;
        _collapsedBars.SetPlaying(animate);
        _compactBars.SetPlaying(animate);
    }

    private void UpdateProgress()
    {
        var media = AppServices.Media.Current;
        bool known = media.Duration > TimeSpan.Zero;
        var position = media.EstimatedPosition;
        double fraction = known ? Math.Clamp(position.TotalSeconds / media.Duration.TotalSeconds, 0, 1) : 0;
        double trackWidth = _progressTrack.ActualWidth;
        _progressFill.Width = trackWidth > 0 ? trackWidth * fraction : 0;
        _elapsed.Text = known ? FormatTime(position) : "";
        _remaining.Text = known ? "-" + FormatTime(media.Duration - position) : "";
    }

    private static string FormatTime(TimeSpan time)
    {
        if (time < TimeSpan.Zero) time = TimeSpan.Zero;
        return time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");
    }

    private void OnSecondTick(object? sender, DateTime now) => UpdateProgress();

    /// <summary>The position only moves on screen while the expanded view shows it.</summary>
    private void SubscribeSecondTick(bool on)
    {
        if (on == _secondTickSubscribed) return;
        _secondTickSubscribed = on;
        if (on) AppServices.Clock.SecondTick += OnSecondTick;
        else AppServices.Clock.SecondTick -= OnSecondTick;
    }

    // ------------------------------------------------------------------ Visibility and states

    private void UpdateVisibility()
    {
        if (_closing) return;
        var media = AppServices.Media.Current;
        bool wanted = media.HasSession && !_fullscreen && (media.IsPlaying || !_pausedTooLong);
        if (wanted && !IsVisible)
        {
            SetState(NotchState.Collapsed, animate: false);
            Show();
            Place();
        }
        else if (!wanted && IsVisible)
        {
            _peeking = false;
            _peekTimer.Stop();
            Hide();
            SetState(NotchState.Collapsed, animate: false);
        }
        UpdateBars(media);
        SubscribeSecondTick(IsVisible && _state == NotchState.Expanded);
    }

    private void SetState(NotchState state, bool animate = true)
    {
        if (state == _state && animate) return;
        _state = state;
        bool motion = animate && Motion.Level != MotionLevel.Off;
        ApplySize(state switch
        {
            NotchState.Compact => CompactSize,
            NotchState.Expanded => ExpandedSize,
            _ => CollapsedSize,
        }, motion);
        ShowPanel(state, motion);
        SubscribeSecondTick(IsVisible && state == NotchState.Expanded);
        if (state == NotchState.Expanded) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, UpdateProgress);
    }

    private void ApplySize((double W, double H, double R) size, bool animate)
    {
        _pill.CornerRadius = new CornerRadius(0, 0, size.R, size.R);
        if (!animate)
        {
            _pill.BeginAnimation(WidthProperty, null);
            _pill.BeginAnimation(HeightProperty, null);
            _pill.Width = size.W;
            _pill.Height = size.H;
            return;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(Motion.IsReduced ? 120 : ResizeMilliseconds);
        _pill.BeginAnimation(WidthProperty, new DoubleAnimation(size.W, duration) { EasingFunction = ease }, HandoffBehavior.SnapshotAndReplace);
        _pill.BeginAnimation(HeightProperty, new DoubleAnimation(size.H, duration) { EasingFunction = ease }, HandoffBehavior.SnapshotAndReplace);
    }

    private void ShowPanel(NotchState state, bool animate)
    {
        foreach (var (panel, panelState) in new[] { (_collapsedPanel, NotchState.Collapsed), (_compactPanel, NotchState.Compact), (_expandedPanel, NotchState.Expanded) })
        {
            bool shown = panelState == state;
            panel.IsHitTestVisible = shown;
            if (animate) Motion.Fade(panel, shown ? 1 : 0, shown ? 160 : 90);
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
        _peeking = false;
        _peekTimer.Stop();
        SetState(_state == NotchState.Expanded ? NotchState.Compact : NotchState.Expanded);
        e.Handled = true;
    }

    private void OnPillMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;
        _ = AppServices.Media.PlayPauseAsync();
        e.Handled = true;
    }

    /// <summary>The wheel changes the volume, like the volume icon on the dock.</summary>
    private void OnPillWheel(object sender, MouseWheelEventArgs e)
    {
        AppServices.Audio.StepVolume(e.Delta > 0 ? 0.02f : -0.02f);
        e.Handled = true;
    }

    private void OnProgressClick(object sender, MouseButtonEventArgs e)
    {
        var media = AppServices.Media.Current;
        double width = _progressTrack.ActualWidth;
        if (media.Duration <= TimeSpan.Zero || width <= 0) return;
        double fraction = Math.Clamp(e.GetPosition(_progressTrack).X / width, 0, 1);
        _ = AppServices.Media.SeekAsync(TimeSpan.FromSeconds(media.Duration.TotalSeconds * fraction));
        e.Handled = true;
    }

    // ------------------------------------------------------------------ Building blocks

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    private static Border Cover(double size, double radius) => new()
    {
        Width = size,
        Height = size,
        CornerRadius = new CornerRadius(radius),
        Background = CoverPlaceholderBrush,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static void SetCover(Border cover, ImageSource? image)
        => cover.Background = image is null
            ? CoverPlaceholderBrush
            : new ImageBrush(image) { Stretch = Stretch.UniformToFill };

    private static TextBlock Text(double size, Brush brush, FontWeight weight) => new()
    {
        FontSize = size,
        Foreground = brush,
        FontWeight = weight,
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.NoWrap,
    };

    private static FrameworkElement Align(FrameworkElement element, HorizontalAlignment alignment)
    {
        element.HorizontalAlignment = alignment;
        return element;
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

    private Button ControlButton(string glyph, double size, string name, Action action)
    {
        var text = new TextBlock
        {
            Text = glyph,
            FontSize = size,
            Foreground = TextBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        text.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        var face = new Border { Width = 40, Height = 32, CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Child = text };
        var button = new Button
        {
            Content = face,
            Margin = new Thickness(6, 0, 6, 0),
            Cursor = Cursors.Hand,
            Focusable = false,
            Template = PlainButtonTemplate,
        };
        AutomationProperties.SetName(button, name);
        button.MouseEnter += (_, _) => face.Background = TrackBrush;
        button.MouseLeave += (_, _) => face.Background = Brushes.Transparent;
        button.IsEnabledChanged += (_, _) => face.Opacity = button.IsEnabled ? 1 : 0.35;
        // The button marks the mouse-up as handled, so the pill's click (expand / collapse) does not also run.
        button.Click += (_, _) => action();
        return button;
    }

    private static void SetGlyph(Button button, string glyph)
    {
        if (button.Content is Border { Child: TextBlock text }) text.Text = glyph;
    }

    /// <summary>A button that draws only its content (no system chrome).</summary>
    private static readonly ControlTemplate PlainButtonTemplate = CreatePlainTemplate();

    private static ControlTemplate CreatePlainTemplate()
    {
        var template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        template.Seal();
        return template;
    }

    // ------------------------------------------------------------------ Level bars

    /// <summary>
    /// A few bars that rise and fall while something plays. There is no real audio level behind them (that would need a
    /// loopback capture); they only show that playback is running, and they stand still otherwise.
    /// </summary>
    private sealed class LevelBars : StackPanel
    {
        private static readonly double[] Periods = { 0.62, 0.48, 0.71, 0.55 };
        private readonly List<ScaleTransform> _scales = new();
        private bool _playing;

        public LevelBars(int count, double height)
        {
            Orientation = Orientation.Horizontal;
            VerticalAlignment = VerticalAlignment.Center;
            Height = height;
            for (int i = 0; i < count; i++)
            {
                var scale = new ScaleTransform(1, 0.35);
                _scales.Add(scale);
                Children.Add(new Rectangle
                {
                    Width = 3,
                    Height = height,
                    RadiusX = 1.5,
                    RadiusY = 1.5,
                    Fill = BarBrush,
                    Margin = new Thickness(i == 0 ? 0 : 2, 0, 0, 0),
                    RenderTransformOrigin = new Point(0.5, 1),
                    RenderTransform = scale,
                });
            }
        }

        public void SetPlaying(bool playing)
        {
            if (Motion.Level == MotionLevel.Off) playing = false;
            if (playing == _playing) return;
            _playing = playing;
            for (int i = 0; i < _scales.Count; i++)
            {
                if (!playing)
                {
                    _scales[i].BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    _scales[i].ScaleY = 0.35;
                    continue;
                }
                var animation = new DoubleAnimation(0.3, 1, TimeSpan.FromSeconds(Periods[i % Periods.Length]))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                };
                // Lower the frame rate: the bars are small and do not need 60 frames a second.
                Timeline.SetDesiredFrameRate(animation, 30);
                _scales[i].BeginAnimation(ScaleTransform.ScaleYProperty, animation);
            }
        }
    }
}
