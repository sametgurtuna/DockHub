using DockHub.Core.Design;
using DockHub.Core.Diagnostics;
using DockHub.Core.Media;
using DockHub.Core.Motion;
using DockHub.Core.Settings;
using DockHub.Platform;
using DockHub.UI.Design;
using DockHub.UI.Glass;
using DockHub.UI.Motion;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics;
using Rules = DockHub.Core.Media.SideIndicatorRules;

namespace DockHub.Notch;

/// <summary>
/// 1.x's volume and brightness indicator in 2.0: a pill in the notch's colors at the right edge of the dock's display,
/// centered. It grows out of the edge when the volume, a laptop panel's brightness or the microphone's mute changes,
/// and a thin line shows where it lives when the pointer reaches that spot of the edge (resting there shows the
/// volume). The wheel or a drag on it sets the level; its button opens the mixer to the left: the volume of every app
/// with sound (live levels, the ones playing first) and the audio output.
/// <para>
/// Like the notch, the window stays on screen, see-through, while nothing shows: only the pill's clip moves (springs),
/// and the window region keeps clicks for the pill and a one-pixel strip at the edge. Over a full-screen app the
/// window hides once the pill is in.
/// </para>
/// </summary>
internal sealed class SideIndicatorWindow
{
    private const double W = Rules.LargeWidth, H = Rules.LargeHeight;
    private const uint BlackPill = 0xFF0E0F12, GreenAccent = 0xFF63E68A;
    private const double TrackTop = 64, TrackHeight = 98, TrackWidth = 8;
    private const double RowWidth = Rules.MixerWidth - Rules.ColumnWidth - 18;
    private const double RowSlider = RowWidth - 40 - 34 - 34;
    private static readonly FontFamily IconFont = new(Glyphs.FontFamily);

    /// <summary>What the column shows: an icon, the level (0-1), its words, the wheel's step and a way to change it.</summary>
    public sealed record Level(string Glyph, double Value, string Caption, string Name, double Step, Action<double>? Set);

    private readonly AppHost _host;
    private readonly Window _window = new();
    private readonly Canvas _root = new() { Background = Brushes.Of(0x00000000) };
    private readonly Border _shape = new();
    private readonly Canvas _views = new() { Width = W, Height = H };
    private readonly RectangleGeometry _viewsClip = new();
    private readonly Canvas _column, _mixer;
    private readonly Border _mixerButton;
    private readonly FontIcon _mixerGlyph, _icon;
    private readonly TextBlock _caption;
    private readonly Rectangle _track, _fill;
    private readonly TextBlock _mixerTitle, _outputName;
    private readonly FontIcon _outputGlyph, _outputChevron;
    private readonly Border _outputButton;
    private readonly StackPanel _rows = new();
    private readonly ScrollViewer _rowsScroller;
    private readonly nint _hwnd;
    private readonly Win32.SubclassProc _subclass;
    private readonly FrameLoop _loop;
    private readonly DispatcherQueueTimer _hideTimer, _dwellTimer, _meterTimer;
    private readonly VolumeWatch _volumeWatch;
    private readonly Brightness _brightness;
    private readonly List<Row> _mixerRows = [];
    private List<AudioApp> _apps = [];

    private Spring _width = new(Rules.Hidden.Width), _height = new(Rules.Hidden.Height), _radius = new(0), _value = new(0);
    private SpringSpec _spec = SpringSpec.Smooth;
    private IndicatorMode _mode = IndicatorMode.Hidden;
    private Level? _current;
    private double _mixerHeight = Rules.MinMixerHeight;
    private (int Percent, bool Muted)? _lastVolume;
    private bool _shown, _pointerIn, _dragging, _menuOpen, _closed;
    private double _dpi = 1;
    private (int X, int Y, int W, int H) _region = (-1, -1, -1, -1);
    private uint _text = 0xFFFFFFFF, _dim = 0xFFA6ADB7, _faint = 0x40FFFFFF, _accent = GreenAccent;

    public SideIndicatorWindow(AppHost host)
    {
        _host = host;
        _window.Content = _root;
        _window.SystemBackdrop = new ClearBackdrop();
        _hwnd = Win32Interop.GetWindowFromWindowId(_window.AppWindow.Id);
        var presenter = OverlappedPresenter.Create();
        presenter.IsAlwaysOnTop = true;
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.SetBorderAndTitleBar(false, false);
        _window.AppWindow.SetPresenter(presenter);
        _window.AppWindow.IsShownInSwitchers = false;
        _window.AppWindow.Title = "DockHub indicator";
        WindowStyles.MakeToolWindow(_hwnd);
        _subclass = WndProc;
        Win32.SetWindowSubclass(_hwnd, _subclass, 1, 0);
        WindowStyles.MakeFrameless(_hwnd);
        WindowStyles.MakeSeeThrough(_hwnd);
        WindowStyles.SetCorners(_hwnd, rounded: false);
        WindowStyles.HideBorder(_hwnd);

        var ui = host.Ui;
        _loop = new FrameLoop(Step);
        _hideTimer = Timer(ui, Rules.ShowFor.TotalMilliseconds, () =>
        {
            if (_pointerIn || _menuOpen || _dragging) RestartHideTimer();
            else SetMode(IndicatorMode.Hidden);
        });
        _dwellTimer = Timer(ui, Rules.Dwell.TotalMilliseconds, () =>
        {
            if (_mode == IndicatorMode.Line && _pointerIn) ShowSystemVolume();
        });
        _meterTimer = Timer(ui, 33, UpdateMeters);
        _meterTimer.IsRepeating = true;

        _root.Children.Add(_shape);
        _root.Children.Add(_views);
        _views.Clip = _viewsClip;

        // The column: the mixer's button, the level's words, the bar, the icon.
        _column = new Canvas { Width = Rules.ColumnWidth, Height = Rules.ColumnHeight, Background = Brushes.Of(0x00000000), Opacity = 0, IsHitTestVisible = false };
        Canvas.SetLeft(_column, W - Rules.ColumnWidth);
        Canvas.SetTop(_column, (H - Rules.ColumnHeight) / 2);
        _mixerGlyph = new FontIcon { Glyph = Glyphs.ChevronLeft, FontFamily = IconFont, FontSize = 11 };
        _mixerButton = new Border { Width = 34, Height = 24, CornerRadius = new CornerRadius(8), Background = Brushes.Of(0x00FFFFFF), Child = _mixerGlyph };
        ToolTipService.SetToolTip(_mixerButton, Strings.VolumeMixer);
        Hook(_mixerButton, ToggleMixer, hover: true);
        Place(_column, _mixerButton, 7, 10);
        _caption = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, Width = Rules.ColumnWidth, TextAlignment = TextAlignment.Center };
        Place(_column, _caption, 0, 40);
        _track = new Rectangle { Width = TrackWidth, Height = TrackHeight, RadiusX = 4, RadiusY = 4 };
        _fill = new Rectangle { Width = TrackWidth, Height = 0, RadiusX = 4, RadiusY = 4 };
        Place(_column, _track, (Rules.ColumnWidth - TrackWidth) / 2, TrackTop);
        Place(_column, _fill, (Rules.ColumnWidth - TrackWidth) / 2, TrackTop + TrackHeight);
        _icon = new FontIcon { Glyph = "\uE995", FontFamily = IconFont, FontSize = 16, Width = Rules.ColumnWidth };
        Place(_column, _icon, 0, Rules.ColumnHeight - 34);
        HookColumn();

        // The mixer, left of the column: its title and the output, then the apps.
        _mixer = new Canvas { Width = Rules.MixerWidth - Rules.ColumnWidth, Height = Rules.MinMixerHeight, Opacity = 0, IsHitTestVisible = false };
        _mixerTitle = new TextBlock { Text = Strings.VolumeMixer, FontSize = 12.5, FontWeight = FontWeights.SemiBold };
        Place(_mixer, _mixerTitle, 16, 19);
        _outputGlyph = new FontIcon { Glyph = DeviceGlyphs.Speaker, FontFamily = IconFont, FontSize = 12 };
        _outputName = new TextBlock { FontSize = 11, MaxWidth = 150, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        _outputChevron = new FontIcon { Glyph = Glyphs.Down, FontFamily = IconFont, FontSize = 8 };
        _outputButton = new Border
        {
            Padding = new Thickness(9, 5, 9, 5),
            CornerRadius = new CornerRadius(11),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _outputGlyph, _outputName, _outputChevron } },
        };
        ToolTipService.SetToolTip(_outputButton, Strings.OutputDevice);
        Hook(_outputButton, OpenOutputMenu, hover: false);
        var header = new Grid { Width = Rules.MixerWidth - Rules.ColumnWidth - 22, Height = Rules.HeaderHeight };
        _outputButton.HorizontalAlignment = HorizontalAlignment.Right;
        _outputButton.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(_outputButton);
        Place(_mixer, header, 16, 6);
        _rowsScroller = new ScrollViewer
        {
            Content = _rows,
            Width = RowWidth + 10,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Place(_mixer, _rowsScroller, 8, Rules.HeaderHeight + 6);

        _views.Children.Add(_mixer);
        _views.Children.Add(_column);

        _root.PointerEntered += (_, _) => OnPointer(true);
        _root.PointerExited += (_, _) => OnPointer(false);
        _root.PointerWheelChanged += (_, e) => e.Handled = true;

        _host.Dock.FullscreenChanged += OnFullscreenChanged;
        _host.Dock.PaletteChanged += Recolor;
        _host.Dock.DisplaysChanged += Place;

        void Post(Action action) => _host.Ui.TryEnqueue(() => action());
        _volumeWatch = new VolumeWatch(Post);
        _volumeWatch.OutputChanged += OnVolumeChanged;
        _volumeWatch.MicrophoneChanged += OnMicrophoneChanged;
        _brightness = new Brightness(Post);
        _brightness.Changed += OnBrightnessChanged;
        var (level, muted) = Volume.Read();
        if (level is { } l) _lastVolume = ((int)Math.Round(l * 100), muted);

        Recolor();
        Place();
        Apply();
        if (!_host.Dock.FullscreenApp) ShowWindow();
    }

    public IndicatorMode Mode => _mode;

    /// <summary>Where the window is, in physical pixels (measurement).</summary>
    public RectInt32 Rect { get; private set; }

    /// <summary>The pill now, in physical pixels on the screen (measurement).</summary>
    public RectInt32 PillRect => new(Rect.X + _region.X, Rect.Y + _region.Y, Math.Max(0, _region.W), Math.Max(0, _region.H));

    /// <summary>What it listens to (measurement).</summary>
    public string Watching =>
        $"volume {(_volumeWatch.Watching ? "watched" : "no output")}, microphone {(_volumeWatch.MicrophoneMuted is { } m ? (m ? "muted" : "on") : "none")}, "
        + $"brightness {(_brightness.Watching ? "watched" : "not reported")}, Windows' indicator {(VolumeOsd.Found ? "found" : "not found")}";

    /// <summary>The column's words now (measurement).</summary>
    public string? Caption => _current is null ? null : $"{_current.Name}: {_current.Caption}";

    /// <summary>How many apps the mixer lists (measurement).</summary>
    public int MixerApps => _mixerRows.Count;

    // ---------------------------------------------------------------- Modes and motion

    private void SetMode(IndicatorMode mode, bool force = false)
    {
        if (_closed || (mode == _mode && !force)) return;
        var previous = _mode;
        _mode = mode;
        if (mode == IndicatorMode.Hidden) _hideTimer.Stop();
        if (mode != IndicatorMode.Mixer && previous == IndicatorMode.Mixer) CloseMixer();
        if (mode != IndicatorMode.Hidden) ShowWindow();
        var size = Rules.SizeOf(mode, _mixerHeight);
        bool grow = size.Width * size.Height > _width.Target * _height.Target;
        _width.Target = size.Width;
        _height.Target = size.Height;
        _radius.Target = size.Radius;
        _spec = _host.Dock.MotionReduced || !grow || mode == IndicatorMode.Line || previous == IndicatorMode.Line
            ? SpringSpec.Smooth : SpringSpec.Lively;
        Fade(_column, mode is IndicatorMode.Indicator or IndicatorMode.Mixer);
        Fade(_mixer, mode == IndicatorMode.Mixer);
        _mixerGlyph.Glyph = mode == IndicatorMode.Mixer ? Glyphs.ChevronRight : Glyphs.ChevronLeft;
        Animate();
    }

    private void Animate()
    {
        if (_host.Dock.MotionOff)
        {
            _width.Snap();
            _height.Snap();
            _radius.Snap();
            _value.Snap();
            Step(0);
            return;
        }
        if (!_loop.Running && Step(0)) _loop.Start();
    }

    private static void Fade(UIElement element, bool shown)
    {
        element.Opacity = shown ? 1 : 0;
        element.IsHitTestVisible = shown;
    }

    private bool Step(double dt)
    {
        bool moving = _width.Step(_spec, dt, 0.05) | _height.Step(_spec, dt, 0.05) | _radius.Step(_spec, dt, 0.05)
            | _value.Step(SpringSpec.Snappy, dt, 0.002);
        Apply();
        if (!moving && _mode == IndicatorMode.Hidden && _host.Dock.FullscreenApp) HideWindow();
        return moving;
    }

    private void Apply()
    {
        double w = Math.Max(0, _width.Value), h = Math.Max(0, _height.Value);
        double r = Math.Clamp(_radius.Value, 0, Math.Min(w, h / 2));
        double left = W - w, top = (H - h) / 2;
        _shape.Width = w;
        _shape.Height = h;
        _shape.CornerRadius = new CornerRadius(r, 0, 0, r);
        Canvas.SetLeft(_shape, left);
        Canvas.SetTop(_shape, top);
        _viewsClip.Rect = new Windows.Foundation.Rect(left, top, w, h);
        double fill = Math.Round(TrackHeight * Math.Clamp(_value.Value, 0, 1));
        _fill.Height = fill;
        Canvas.SetTop(_fill, TrackTop + TrackHeight - fill);
        SetRegion(left, top, w, h);
    }

    // ---------------------------------------------------------------- Pointer

    private void OnPointer(bool inside)
    {
        _pointerIn = inside;
        if (inside)
        {
            _hideTimer.Stop();
            if (_mode != IndicatorMode.Hidden) return;
            SetMode(IndicatorMode.Line);
            _dwellTimer.Stop();
            _dwellTimer.Start();
            return;
        }
        _dwellTimer.Stop();
        if (_mode == IndicatorMode.Line) SetMode(IndicatorMode.Hidden);
        else if (_mode != IndicatorMode.Hidden) RestartHideTimer();
    }

    private void RestartHideTimer()
    {
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void HookColumn()
    {
        _column.PointerPressed += (_, e) =>
        {
            if (_current?.Set is null) return;
            _dragging = _column.CapturePointer(e.Pointer);
            SetFrom(e.GetCurrentPoint(_column).Position.Y);
            e.Handled = true;
        };
        _column.PointerMoved += (_, e) =>
        {
            if (_dragging) SetFrom(e.GetCurrentPoint(_column).Position.Y);
        };
        _column.PointerReleased += (_, e) =>
        {
            if (!_dragging) return;
            _column.ReleasePointerCapture(e.Pointer);
            _dragging = false;
            e.Handled = true;
        };
        _column.PointerCaptureLost += (_, _) => _dragging = false;
        _column.PointerWheelChanged += (_, e) =>
        {
            e.Handled = true;
            int delta = e.GetCurrentPoint(_column).Properties.MouseWheelDelta;
            if (_current is { Set: { } set } level && delta != 0) set(Math.Clamp(level.Value + Math.Sign(delta) * level.Step, 0, 1));
        };
    }

    private void SetFrom(double y)
    {
        if (_current?.Set is not { } set) return;
        double value = Rules.LevelAt(y - TrackTop, TrackHeight);
        if (Math.Abs(value - _current.Value) < 0.01) return;
        set(value);
    }

    // ---------------------------------------------------------------- Levels

    /// <summary>Shows a level in the column, growing out of the edge if the pill was in.</summary>
    public void ShowLevel(Level level)
    {
        if (_closed) return;
        _current = level;
        _caption.Text = level.Caption;
        _icon.Glyph = level.Glyph;
        AutomationName(level);
        _value.Target = Math.Clamp(level.Value, 0, 1);
        if (_mode is IndicatorMode.Hidden or IndicatorMode.Line)
        {
            // A new pill starts at the level instead of filling up from empty.
            _value.Snap();
            Recolor();
            SetMode(IndicatorMode.Indicator);
        }
        else Animate();
        if (!_pointerIn && !_dragging) RestartHideTimer();
    }

    private void AutomationName(Level level) =>
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_column, level.Name.Length == 0 ? level.Caption : $"{level.Name}: {level.Caption}");

    private void OnVolumeChanged(bool fromDockHub)
    {
        // DockHub's own sliders show their level themselves.
        if (fromDockHub || _closed) return;
        var (level, muted) = Volume.Read();
        if (level is not { } l) return;
        var now = ((int)Math.Round(l * 100), muted);
        if (_lastVolume == now) return;
        HideWindowsIndicator();
        ShowSystemVolume();
    }

    private void ShowSystemVolume()
    {
        var (level, muted) = Volume.Read();
        if (level is not { } l) return;
        int percent = (int)Math.Round(l * 100);
        _lastVolume = (percent, muted);
        ShowLevel(new Level(MediaPlayers.VolumeGlyph(l, muted), muted ? 0 : l, muted ? Strings.Muted : Strings.Percent(percent), Strings.Volume,
            Rules.VolumeStep, value =>
            {
                Volume.Set((float)value);
                ShowSystemVolume();
            }));
    }

    /// <summary>The microphone muted or unmuted (a key on the headset or keyboard, a call app): shown for a moment.</summary>
    private void OnMicrophoneChanged(bool muted) =>
        ShowLevel(new Level(muted ? "\uEC54" : Glyphs.Microphone, muted ? 0 : 1, muted ? Strings.Off : Strings.On, Strings.Microphone, 0, null));

    private void OnBrightnessChanged(int percent)
    {
        HideWindowsIndicator();
        ShowBrightness(percent);
    }

    private void ShowBrightness(int percent) =>
        ShowLevel(new Level(Glyphs.Brightness, percent / 100.0, Strings.Percent(percent), Strings.Brightness, Rules.BrightnessStep, value =>
        {
            int target = (int)Math.Round(value * 100);
            _ = Platform.Brightness.SetAsync(target);
            ShowBrightness(target);
        }));

    private void HideWindowsIndicator()
    {
        if (_host.Shared.HideWindowsVolumeOsd) VolumeOsd.Hide();
    }

    /// <summary>A level as a change would show it (measurement: the CI machine has no output and no panel).</summary>
    public void SimulateLevel(string glyph, double value, string caption, string name) =>
        ShowLevel(new Level(glyph, value, caption, name, Rules.VolumeStep, null));

    // ---------------------------------------------------------------- Mixer

    public void ToggleMixer()
    {
        if (_closed) return;
        if (_mode == IndicatorMode.Mixer)
        {
            SetMode(IndicatorMode.Indicator);
            return;
        }
        // The column shows the system volume next to the apps.
        if (_current?.Name != Strings.Volume) ShowSystemVolume();
        // The slow part (asking Windows for the apps) runs before the pill starts to move, not during it.
        BuildMixer();
        SetMode(IndicatorMode.Mixer, force: true);
        _meterTimer.Start();
        _ = ShowOutputAsync();
    }

    private void BuildMixer()
    {
        ReleaseApps();
        _apps = AudioApp.List();
        var ordered = Rules.MixerOrder(_apps, app => (app.Peak(), app.IsActive, app.IsSystemSounds, app.IsSystemSounds ? Strings.SystemSounds : app.Name));
        _rows.Children.Clear();
        _mixerRows.Clear();
        foreach (var app in ordered)
        {
            var row = new Row(this, app);
            _mixerRows.Add(row);
            _rows.Children.Add(row.Root);
        }
        if (ordered.Count == 0)
            _rows.Children.Add(new TextBlock
            {
                Text = Strings.NoAppsPlaying,
                Foreground = Brushes.Of(_dim),
                FontSize = 11.5,
                Margin = new Thickness(8, 14, 8, 14),
                HorizontalAlignment = HorizontalAlignment.Center,
            });
        _mixerHeight = Rules.MixerHeight(ordered.Count);
        _mixer.Height = _mixerHeight;
        Canvas.SetLeft(_mixer, W - Rules.MixerWidth);
        Canvas.SetTop(_mixer, (H - _mixerHeight) / 2);
        _rowsScroller.Height = _mixerHeight - Rules.HeaderHeight - 6 - 10;
        _rowsScroller.ChangeView(null, 0, null, disableAnimation: true);
    }

    private async Task ShowOutputAsync()
    {
        var output = await AudioOutputs.DefaultAsync();
        _outputName.Text = output?.Name ?? Strings.OutputDevice;
        _outputGlyph.Glyph = output is { Headphones: true } ? DeviceGlyphs.Headset : DeviceGlyphs.Speaker;
    }

    private void CloseMixer()
    {
        _meterTimer.Stop();
        // The rows go once they have faded; nothing of them is drawn or read meanwhile.
        _host.Ui.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_mode == IndicatorMode.Mixer) return;
            _rows.Children.Clear();
            _mixerRows.Clear();
            ReleaseApps();
        });
    }

    private void ReleaseApps()
    {
        foreach (var app in _apps) app.Dispose();
        _apps = [];
    }

    private void UpdateMeters()
    {
        if (_mode != IndicatorMode.Mixer)
        {
            _meterTimer.Stop();
            return;
        }
        // Held while the pill moves, so the levels do not compete with it for frames.
        if (_loop.Running) return;
        foreach (var row in _mixerRows) row.UpdateLevel();
    }

    private async void OpenOutputMenu()
    {
        var outputs = await AudioOutputs.ListAsync();
        if (outputs.Count == 0 || _closed) return;
        var menu = new MenuFlyout { ShouldConstrainToRootBounds = false };
        foreach (var output in outputs)
        {
            string id = output.Id;
            var item = new ToggleMenuFlyoutItem { Text = output.Name, IsChecked = output.Default };
            item.Click += (_, _) =>
            {
                if (!AudioOutputs.SetDefault(id)) return;
                // Another output has other apps: the list is made again once Windows has moved them.
                var later = _host.Ui.CreateTimer();
                later.Interval = TimeSpan.FromMilliseconds(400);
                later.IsRepeating = false;
                later.Tick += (_, _) =>
                {
                    if (_mode != IndicatorMode.Mixer) return;
                    BuildMixer();
                    SetMode(IndicatorMode.Mixer, force: true);
                    _meterTimer.Start();
                    _ = ShowOutputAsync();
                };
                later.Start();
            };
            menu.Items.Add(item);
        }
        // A menu needs a window that can be active; the indicator is one only while the menu is open.
        _menuOpen = true;
        WindowStyles.SetActivatable(_hwnd, true);
        menu.Closed += (_, _) =>
        {
            _menuOpen = false;
            WindowStyles.SetActivatable(_hwnd, false);
            if (!_pointerIn) RestartHideTimer();
        };
        menu.ShowAt(_outputButton, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
    }

    /// <summary>One app in the mixer: its icon, its name, its volume with its live level under it, the percent and mute.</summary>
    private sealed class Row
    {
        private readonly SideIndicatorWindow _owner;
        private readonly AudioApp _app;
        private readonly Rectangle _sliderFill, _level;
        private readonly Ellipse _knob;
        private readonly TextBlock _percent;
        private readonly FontIcon _muteGlyph;
        private readonly Canvas _slider;
        private float _volume;
        private bool _muted, _dragging;
        private double _shown;

        public Row(SideIndicatorWindow owner, AudioApp app)
        {
            _owner = owner;
            _app = app;
            _volume = app.Volume;
            _muted = app.Muted;
            string name = app.IsSystemSounds ? Strings.SystemSounds : app.Name;
            var root = new Canvas { Width = RowWidth, Height = Rules.RowHeight, Background = Brushes.Of(0x00000000) };

            var badge = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = Brushes.Of(owner._faint) };
            badge.Child = app.IsSystemSounds
                ? new FontIcon { Glyph = DeviceGlyphs.Speaker, FontFamily = IconFont, FontSize = 11, Foreground = Brushes.Of(owner._text) }
                : new TextBlock
                {
                    Text = name.Length > 0 ? name[..1].ToUpperInvariant() : "?",
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.Of(owner._text),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
            Place(root, badge, 8, 12);
            if (app.Path is { } path) _ = ShowIconAsync(badge, path);

            var title = new TextBlock
            {
                Text = name,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Width = RowSlider,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = Brushes.Of(owner._text),
            };
            Place(root, title, 40, 5);

            _slider = new Canvas { Width = RowSlider, Height = 20, Background = Brushes.Of(0x00000000) };
            var track = new Rectangle { Width = RowSlider, Height = 4, RadiusX = 2, RadiusY = 2, Fill = Brushes.Of(owner._faint) };
            _sliderFill = new Rectangle { Height = 4, RadiusX = 2, RadiusY = 2, Fill = Brushes.Of(owner._text) };
            _knob = new Ellipse { Width = 12, Height = 12, Fill = Brushes.Of(owner._text) };
            _level = new Rectangle { Height = 3, RadiusX = 1.5, RadiusY = 1.5, Fill = Brushes.Of(owner._accent), Opacity = 0.85, Width = 0, IsHitTestVisible = false };
            Canvas.SetTop(track, 6);
            Canvas.SetTop(_sliderFill, 6);
            Canvas.SetTop(_knob, 2);
            Canvas.SetTop(_level, 16);
            _slider.Children.Add(track);
            _slider.Children.Add(_sliderFill);
            _slider.Children.Add(_knob);
            _slider.Children.Add(_level);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_slider, name);
            HookSlider();
            Place(root, _slider, 40, 23);

            _percent = new TextBlock { FontSize = 10.5, Width = 34, TextAlignment = TextAlignment.Right, Foreground = Brushes.Of(owner._dim) };
            Place(root, _percent, 40 + RowSlider + 2, 16);
            _muteGlyph = new FontIcon { Glyph = "\uE995", FontFamily = IconFont, FontSize = 12, Foreground = Brushes.Of(owner._text) };
            var mute = new Border { Width = 30, Height = 28, CornerRadius = new CornerRadius(8), Background = Brushes.Of(0x00FFFFFF), Child = _muteGlyph };
            Hook(mute, ToggleMute, hover: true);
            Place(root, mute, RowWidth - 30, 9);

            // The wheel over an app changes that app, not the system volume.
            root.PointerWheelChanged += (_, e) =>
            {
                e.Handled = true;
                int delta = e.GetCurrentPoint(root).Properties.MouseWheelDelta;
                if (delta != 0) SetVolume(_volume + Math.Sign(delta) * 0.02f);
            };
            Root = root;
            Render();
        }

        public FrameworkElement Root { get; }

        private static async Task ShowIconAsync(Border badge, string path)
        {
            if (await Dock.Icons.GetAsync(path, 32) is not { } icon) return;
            badge.Background = Brushes.Of(0x00000000);
            badge.Child = new Image { Source = icon, Width = 22, Height = 22 };
        }

        private void HookSlider()
        {
            _slider.PointerPressed += (_, e) =>
            {
                _dragging = _slider.CapturePointer(e.Pointer);
                SetVolume((float)(e.GetCurrentPoint(_slider).Position.X / RowSlider));
                e.Handled = true;
            };
            _slider.PointerMoved += (_, e) =>
            {
                if (_dragging) SetVolume((float)(e.GetCurrentPoint(_slider).Position.X / RowSlider));
            };
            _slider.PointerReleased += (_, e) =>
            {
                e.Handled = true;
                if (!_dragging) return;
                _slider.ReleasePointerCapture(e.Pointer);
                _dragging = false;
            };
            _slider.PointerCaptureLost += (_, _) => _dragging = false;
        }

        private void SetVolume(float level)
        {
            _volume = Math.Clamp(level, 0f, 1f);
            try
            {
                _app.SetVolume(_volume);
            }
            catch (Exception e)
            {
                Log.Info("app volume: " + e.Message.Split('\n')[0].Trim());
            }
            Render();
        }

        private void ToggleMute()
        {
            _muted = !_muted;
            try
            {
                _app.SetMuted(_muted);
            }
            catch (Exception e)
            {
                Log.Info("app mute: " + e.Message.Split('\n')[0].Trim());
            }
            Render();
        }

        private void Render()
        {
            double x = _volume * RowSlider;
            _sliderFill.Width = Math.Max(0, x);
            Canvas.SetLeft(_knob, Math.Clamp(x - 6, 0, RowSlider - 12));
            _percent.Text = Strings.Percent((int)Math.Round(_volume * 100));
            _muteGlyph.Glyph = MediaPlayers.VolumeGlyph(_volume, _muted);
            _slider.Opacity = _muted ? 0.5 : 1;
        }

        /// <summary>The live level: rises at once and falls back slowly, like a level meter.</summary>
        public void UpdateLevel()
        {
            double next = Rules.Meter(_shown, _app.Peak(), _muted);
            if (Math.Abs(next - _shown) < 0.002) return;
            _shown = next;
            _level.Width = Math.Round(next * (RowSlider - 8));
        }
    }

    // ---------------------------------------------------------------- Window

    private void ShowWindow()
    {
        if (_shown || _closed) return;
        Place();
        _window.AppWindow.Show(false);
        _shown = true;
    }

    private void HideWindow()
    {
        if (!_shown) return;
        _shown = false;
        _window.AppWindow.Hide();
    }

    private void OnFullscreenChanged()
    {
        if (_closed) return;
        // Over a full-screen app the empty window goes (a window over a game can cost it frames); a change brings it back.
        if (_host.Dock.FullscreenApp && _mode == IndicatorMode.Hidden) HideWindow();
        else if (!_host.Dock.FullscreenApp) ShowWindow();
    }

    /// <summary>The right edge of the dock's display's work area, centered on it.</summary>
    public void Place()
    {
        if (_closed) return;
        if (Displays.Find(_host.Dock.DisplayDevice) is not { } display) return;
        var area = display.WorkArea;
        for (int pass = 0; pass < 2; pass++)
        {
            _dpi = Win32.GetDpiForWindow(_hwnd) is var dpi and > 0 ? dpi / 96.0 : 1;
            int width = (int)Math.Ceiling(W * _dpi), height = (int)Math.Ceiling(H * _dpi);
            Rect = new RectInt32(area.Right - width, area.Top + (area.Bottom - area.Top - height) / 2, width, height);
            _window.AppWindow.MoveAndResize(Rect);
            if (Win32.GetDpiForWindow(_hwnd) is var after and > 0 && Math.Abs(after / 96.0 - _dpi) < 0.01) break;
        }
        _region = (-1, -1, -1, -1);
        Apply();
    }

    /// <summary>The notch's colors: the cover's, black, or the dock's theme.</summary>
    public void Recolor()
    {
        var palette = _host.Dock.Palette;
        uint pill = BlackPill, accent = GreenAccent;
        (_text, _dim, _faint) = (0xFFFFFFFF, 0xFFA6ADB7, 0x40FFFFFF);
        switch (_host.Shared.MediaNotchStyle)
        {
            case NotchStyle.Theme:
                pill = palette.Surface | 0xFF000000;
                accent = palette.Accent;
                (_text, _dim, _faint) = (palette.Text, palette.TextDim, palette.TextFaint);
                break;
            case NotchStyle.CoverColor when _host.Notch?.CoverColor is { } color:
                pill = CoverColors.Background(color);
                accent = CoverColors.Accent(color);
                break;
        }
        _accent = accent;
        _shape.Background = Brushes.Of(pill);
        _mixerGlyph.Foreground = _icon.Foreground = _outputGlyph.Foreground = Brushes.Of(_text);
        _caption.Foreground = _mixerTitle.Foreground = _outputName.Foreground = Brushes.Of(_text);
        _outputChevron.Foreground = Brushes.Of(_dim);
        _outputButton.Background = Brushes.Of(_faint);
        _track.Fill = Brushes.Of(_faint);
        _fill.Fill = Brushes.Of(_accent);
    }

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        _loop.Stop();
        foreach (var timer in new[] { _hideTimer, _dwellTimer, _meterTimer }) timer.Stop();
        _volumeWatch.Dispose();
        _brightness.Dispose();
        ReleaseApps();
        _host.Dock.FullscreenChanged -= OnFullscreenChanged;
        _host.Dock.PaletteChanged -= Recolor;
        _host.Dock.DisplaysChanged -= Place;
        VolumeOsd.Restore();
        try
        {
            _window.Close();
        }
        catch (Exception)
        {
            // Closing as the app ends.
        }
    }

    /// <summary>The pill, and the strip one pixel wide at the edge where the pointer finds it.</summary>
    private void SetRegion(double left, double top, double w, double h)
    {
        int x = (int)Math.Floor(left * _dpi), y = (int)Math.Floor(top * _dpi), pw = (int)Math.Ceiling(w * _dpi), ph = (int)Math.Ceiling(h * _dpi);
        if (_region == (x, y, pw, ph)) return;
        _region = (x, y, pw, ph);
        int width = (int)Math.Ceiling(W * _dpi), height = (int)Math.Ceiling(H * _dpi);
        int stripHeight = (int)Math.Ceiling((Rules.LineHeight + 20) * _dpi), stripWidth = Math.Max(1, (int)Math.Round(_dpi));
        nint region = Win32.CreateRectRgn(width - stripWidth, (height - stripHeight) / 2, width, (height + stripHeight) / 2);
        if (pw > 0 && ph > 0)
        {
            nint pill = Win32.CreateRectRgn(x, y, x + pw, y + ph);
            Win32.CombineRgn(region, region, pill, Win32.RGN_OR);
            Win32.DeleteObject(pill);
        }
        if (Win32.SetWindowRgn(_hwnd, region, true) == 0) Win32.DeleteObject(region);
    }

    private nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint data)
    {
        switch (msg)
        {
            case Win32.WM_NCCALCSIZE when wParam != 0:
                return 0;
            case Win32.WM_MOUSEACTIVATE:
                return Win32.MA_NOACTIVATE;
            case Win32.WM_ERASEBKGND:
                if (WindowStyles.EraseTransparent(hwnd, wParam)) return 1;
                break;
        }
        return Win32.DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    // ---------------------------------------------------------------- Building blocks

    private static DispatcherQueueTimer Timer(DispatcherQueue ui, double ms, Action tick)
    {
        var timer = ui.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(ms);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => tick();
        return timer;
    }

    private static void Place(Canvas parent, FrameworkElement child, double x, double y)
    {
        Canvas.SetLeft(child, x);
        Canvas.SetTop(child, y);
        parent.Children.Add(child);
    }

    private static void Hook(Border button, Action action, bool hover)
    {
        if (hover)
        {
            button.PointerEntered += (_, _) => button.Background = Brushes.Of(0x22FFFFFF);
            button.PointerExited += (_, _) => button.Background = Brushes.Of(0x00FFFFFF);
        }
        button.PointerPressed += (_, e) => e.Handled = true;
        button.PointerReleased += (_, e) =>
        {
            e.Handled = true;
            action();
        };
    }
}
