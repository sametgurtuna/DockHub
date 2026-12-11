using System.Collections.Specialized;
using System.Diagnostics;
using System.Management;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
/// The volume and brightness indicator: a pill in the notch's style at the right edge of the main display, centered.
/// It grows out of the edge when the volume, the brightness or the microphone's mute changes, and a thin line shows
/// where it lives when the pointer reaches that spot of the edge. A button opens the mixer to the left: the volume of
/// every app that has sound (live levels, the ones playing first) and the audio output.
/// <para>
/// Like the notch, the window stays on screen fully transparent while nothing shows (no window to create or show at the
/// moment it is needed), only the pill's clip moves, driven by springs, and the window is only as large as the mixer
/// while the mixer is open.
/// </para>
/// </summary>
public sealed class SideIndicatorWindow : Window
{
    /// <summary>What the indicator shows: an icon, the level (0-1), its text, a name for screen readers, the wheel's step and a way to change it.</summary>
    public sealed record Level(string Glyph, double Value, string Caption, string Name, double Step, Action<double>? Set);

    private enum Mode { Hidden, Line, Indicator, Mixer }

    private readonly record struct PillSize(double W, double H, double R);

    private const double ColumnWidth = 48;
    private const double ColumnHeight = 204;
    private const double MixerWidth = 392;
    private const double MinMixerHeight = 204;
    private const double MaxMixerHeight = 470;
    private const double RowHeight = 46;
    private const double HeaderHeight = 44;
    private const double LargeWidth = 424;
    private const double LargeHeight = 500;
    private const double SmallWidth = 64;
    private const double SmallHeight = 236;
    private const double LineHeight = 120;

    private static readonly PillSize HiddenSize = new(0, LineHeight, 0);
    private static readonly PillSize LineSize = new(5, LineHeight, 2.5);
    private static readonly PillSize IndicatorSize = new(ColumnWidth, ColumnHeight, ColumnWidth / 2);
    private static readonly TimeSpan ShowFor = TimeSpan.FromSeconds(2.5);

    private readonly ShellHost _shell;
    private readonly IntPtr _hwnd;
    private readonly Border _pill;
    private readonly Border _strip;
    private readonly RectangleGeometry _clip = new();
    private System.Windows.Shapes.Path _rim = null!;
    private readonly Grid _column;
    private readonly Grid _mixer;
    private readonly StackPanel _rows = new();
    private readonly ScrollViewer _rowsScroller;
    private readonly Button _mixerButton;
    private readonly Button _outputButton;
    private readonly TextBlock _outputName;
    private readonly TextBlock _outputGlyph;
    private readonly ScaleTransform _fillScale = new(1, 0);
    private readonly Border _track;
    private readonly TextBlock _caption;
    private readonly TextBlock _icon;

    private readonly Spring _width = new(0);
    private readonly Spring _height = new(LineHeight);
    private readonly Spring _radius = new(0, 0.05);
    private readonly Spring _value = new(0, 0.002);
    private readonly SpringGroup _springs;

    private readonly DispatcherTimer _hideTimer = new() { Interval = ShowFor };
    private readonly DispatcherTimer _dwellTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };
    /// <summary>Live levels of the apps, only while the mixer is open.</summary>
    private readonly DispatcherTimer _meterTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };

    private readonly SolidColorBrush _pillBrush = new(Color.FromRgb(0x0E, 0x0F, 0x12));
    private readonly SolidColorBrush _textBrush = new(Colors.White);
    private readonly SolidColorBrush _dimBrush = new(Color.FromRgb(0xA6, 0xAD, 0xB7));
    private readonly SolidColorBrush _faintBrush = new(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
    private readonly SolidColorBrush _accentBrush = new(Color.FromRgb(0x63, 0xE6, 0x8A));

    private readonly List<MixerRow> _mixerRows = new();
    private readonly Dictionary<uint, (string Name, ImageSource? Icon)> _apps = new();

    private Mode _mode = Mode.Hidden;
    private Level? _current;
    private double _mixerHeight = MinMixerHeight;
    private bool _large;
    private bool _fullscreen;
    private bool _menuOpen;
    private bool _closing;
    private (int Percent, bool Muted)? _lastVolume;
    private (string? Device, bool Muted)? _lastMicrophone;
    private ManagementEventWatcher? _brightnessWatcher;

    public SideIndicatorWindow(ShellHost shell)
    {
        _shell = shell;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = null;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Width = SmallWidth;
        Height = SmallHeight;
        Left = -32000;
        Top = -32000;
        Title = "DockHub Indicator";
        SetResourceReference(FontFamilyProperty, "UiFont");
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

        // ---- The indicator column: mixer button, level text, level bar, icon.
        _mixerButton = IconButton("", 11, L.T("Volume mixer"), ToggleMixer, 34, 24);
        _mixerButton.Margin = new Thickness(0, 10, 0, 0);
        _mixerButton.HorizontalAlignment = HorizontalAlignment.Center;
        _caption = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = _textBrush, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        var fill = new Border { Background = _accentBrush, CornerRadius = new CornerRadius(4), RenderTransformOrigin = new Point(0.5, 1), RenderTransform = _fillScale };
        _track = new Border
        {
            Width = 8,
            CornerRadius = new CornerRadius(4),
            Background = _faintBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 9, 0, 10),
            Child = fill,
            ClipToBounds = true,
        };
        _icon = Glyph("", 16, _textBrush);
        _icon.Margin = new Thickness(0, 0, 0, 14);
        _column = new Grid
        {
            Width = ColumnWidth,
            Height = ColumnHeight,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            Opacity = 0,
            Visibility = Visibility.Hidden,
        };
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            _column.RowDefinitions.Add(new RowDefinition { Height = height });
        Grid.SetRow(_caption, 1);
        Grid.SetRow(_track, 2);
        Grid.SetRow(_icon, 3);
        _column.Children.Add(_mixerButton);
        _column.Children.Add(_caption);
        _column.Children.Add(_track);
        _column.Children.Add(_icon);
        _column.MouseLeftButtonDown += OnColumnPress;
        _column.MouseMove += (_, e) => { if (_column.IsMouseCaptured) SetFromPointer(e); };
        _column.MouseLeftButtonUp += (_, e) =>
        {
            if (!_column.IsMouseCaptured) return;
            _column.ReleaseMouseCapture();
            e.Handled = true;
        };
        _column.MouseWheel += OnColumnWheel;

        // ---- The mixer, left of the column: title and audio output, then the apps.
        var title = new TextBlock { Text = L.T("Volume mixer"), FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = _textBrush, VerticalAlignment = VerticalAlignment.Center };
        _outputGlyph = Glyph("", 12, _textBrush);
        _outputName = new TextBlock { FontSize = 11, Foreground = _textBrush, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170, Margin = new Thickness(6, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        var chevron = Glyph("", 8, _dimBrush);
        var outputContent = new StackPanel { Orientation = Orientation.Horizontal };
        outputContent.Children.Add(_outputGlyph);
        outputContent.Children.Add(_outputName);
        outputContent.Children.Add(chevron);
        _outputButton = new Button
        {
            Content = new Border { Padding = new Thickness(9, 5, 9, 5), CornerRadius = new CornerRadius(11), Background = _faintBrush, Child = outputContent },
            Template = PlainButtonTemplate,
            Focusable = false,
            Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = L.T("Output device"),
        };
        AutomationProperties.SetName(_outputButton, L.T("Output device"));
        _outputButton.Click += (_, _) => OpenOutputMenu();
        var header = new Grid { Height = HeaderHeight, Margin = new Thickness(16, 6, 6, 0) };
        header.Children.Add(title);
        header.Children.Add(_outputButton);
        DockPanel.SetDock(header, System.Windows.Controls.Dock.Top);

        _rowsScroller = new ScrollViewer
        {
            Content = _rows,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            Margin = new Thickness(8, 0, 2, 10),
        };
        var mixerLayout = new DockPanel { LastChildFill = true };
        mixerLayout.Children.Add(header);
        mixerLayout.Children.Add(_rowsScroller);
        _mixer = new Grid
        {
            Width = MixerWidth - ColumnWidth,
            Height = MinMixerHeight,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, ColumnWidth, 0),
            Opacity = 0,
            Visibility = Visibility.Hidden,
            Children = { mixerLayout },
        };

        var content = new Grid();
        content.Children.Add(_mixer);
        content.Children.Add(_column);
        _rim = LiquidRim.For(_clip);
        _rim.Width = LargeWidth;
        _rim.Height = LargeHeight;
        _pill = new Border
        {
            Width = LargeWidth,
            Height = LargeHeight,
            Background = _pillBrush,
            Clip = _clip,
            Child = content,
            Cursor = Cursors.Arrow,
        };
        // Where the pointer finds the indicator: a strip one pixel wide at the edge, invisible but not click-through.
        _strip = new Border
        {
            Width = 1,
            Height = LineHeight + 20,
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        // Laid out once at the mixer's size and anchored to the edge; a smaller window shows its right part.
        Content = new Grid
        {
            Width = LargeWidth,
            Height = LargeHeight,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _strip, _pill, _rim },
        };

        _springs = new SpringGroup(ApplySprings, _width, _height, _radius, _value);
        _springs.Settled += OnSettled;
        ApplySprings();

        foreach (var zone in new FrameworkElement[] { _pill, _strip })
        {
            zone.MouseEnter += (_, _) => OnZoneEnter();
            zone.MouseLeave += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Input, OnZoneLeave);
        }
        _pill.MouseWheel += (_, e) => e.Handled = true;
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            if (ZoneHovered || _menuOpen || Mouse.Captured is DependencyObject captured && IsInPill(captured)) _hideTimer.Start();
            else SetMode(Mode.Hidden);
        };
        _dwellTimer.Tick += (_, _) =>
        {
            _dwellTimer.Stop();
            if (_mode == Mode.Line && ZoneHovered) ShowSystemVolume();
        };
        _meterTimer.Tick += OnMeterTick;

        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        WindowEffects.MakeToolWindow(_hwnd, noActivate: true);
        ManagedShell.Common.Helpers.WindowHelper.ExcludeWindowFromPeek(_hwnd);

        DpiChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Place);
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _shell.Manager.FullScreenHelper.FullScreenApps.CollectionChanged += OnFullScreenAppsChanged;
        AppServices.Config.PropertyChanged += OnConfigChanged;
        ThemeManager.ThemeChanged += OnThemeChanged;
        NotchPalette.CoverChanged += OnCoverChanged;

        var audio = AppServices.Audio;
        _lastVolume = (audio.VolumePercent, audio.IsMuted);
        audio.VolumeChanged += OnVolumeChanged;
        audio.DevicesChanged += OnAudioDevicesChanged;
        StartMicrophoneWatch();
        StartBrightnessWatch();
        ApplyColors(animate: false);
        UpdateFullscreen();
    }

    public void CloseIndicator()
    {
        if (_closing) return;
        _closing = true;
        _hideTimer.Stop();
        _dwellTimer.Stop();
        _meterTimer.Stop();
        _springs.Stop();
        var audio = AppServices.Audio;
        audio.VolumeChanged -= OnVolumeChanged;
        audio.DevicesChanged -= OnAudioDevicesChanged;
        AppServices.Microphone.Changed -= OnMicrophoneChanged;
        StopBrightnessWatch();
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _shell.Manager.FullScreenHelper.FullScreenApps.CollectionChanged -= OnFullScreenAppsChanged;
        AppServices.Config.PropertyChanged -= OnConfigChanged;
        ThemeManager.ThemeChanged -= OnThemeChanged;
        NotchPalette.CoverChanged -= OnCoverChanged;
        VolumeOsd.Restore();
        Close();
    }

    public static string VolumeGlyph(int percent, bool muted)
        => muted || percent == 0 ? "" : percent < 34 ? "" : percent < 67 ? "" : "";

    private bool Animated => Motion.Level != MotionLevel.Off;

    private bool ZoneHovered => _pill.IsMouseOver || _strip.IsMouseOver;

    // ------------------------------------------------------------------ Modes and motion

    private PillSize SizeOf(Mode mode) => mode switch
    {
        Mode.Line => LineSize,
        Mode.Indicator => IndicatorSize,
        Mode.Mixer => new PillSize(MixerWidth, _mixerHeight, 26),
        _ => HiddenSize,
    };

    private void SetMode(Mode mode, bool force = false)
    {
        if (_closing || (mode == _mode && !force)) return;
        var previous = _mode;
        _mode = mode;
        if (mode == Mode.Hidden) _hideTimer.Stop();
        if (mode != Mode.Mixer && previous == Mode.Mixer) CloseMixerContent();
        if (mode == Mode.Mixer) EnsureLargeWindow();
        if (mode != Mode.Hidden && !IsVisible) ShowWindow();

        var size = SizeOf(mode);
        bool grow = size.W * size.H > _width.Target * _height.Target;
        _width.Target = size.W;
        _height.Target = size.H;
        _radius.Target = size.R;
        double response = Motion.IsReduced ? 0.2 : mode == Mode.Line || previous == Mode.Line ? 0.22 : grow ? 0.38 : 0.3;
        double damping = Motion.IsReduced || !grow || mode == Mode.Line ? 1.0 : 0.82;
        foreach (var spring in new[] { _width, _height, _radius })
        {
            spring.Response = response;
            spring.Damping = damping;
        }

        Fade(_column, mode is Mode.Indicator or Mode.Mixer, previous is Mode.Hidden or Mode.Line ? 60 : 0);
        Fade(_mixer, mode == Mode.Mixer, 70);
        if (_mixerButton.Content is Border { Child: TextBlock glyph }) glyph.Text = mode == Mode.Mixer ? "\uE76C" : "\uE76B";

        if (Animated) _springs.Start();
        else
        {
            _springs.SnapAll();
            OnSettled();
        }
    }

    private void Fade(FrameworkElement element, bool shown, int delay)
    {
        element.IsHitTestVisible = shown;
        if (shown) element.Visibility = Visibility.Visible;
        if (!Animated)
        {
            element.BeginAnimation(OpacityProperty, null);
            element.Opacity = shown ? 1 : 0;
            if (!shown) element.Visibility = Visibility.Hidden;
            return;
        }
        if (!shown && element.Visibility != Visibility.Visible) return;
        var fade = new DoubleAnimation(shown ? 1 : 0, TimeSpan.FromMilliseconds(shown ? 180 : 80))
        {
            BeginTime = TimeSpan.FromMilliseconds(shown ? delay : 0),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        };
        if (!shown) fade.Completed += (_, _) => { if (!element.IsHitTestVisible) element.Visibility = Visibility.Hidden; };
        element.BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
    }

    private void ApplySprings()
    {
        double width = Math.Max(0, _width.Value);
        double height = Math.Max(0, _height.Value);
        double radius = Math.Clamp(_radius.Value, 0, Math.Min(width, height / 2));
        // The right corners sit beyond the window's edge, so only the corners facing the screen round.
        _clip.Rect = new Rect(LargeWidth - width, (LargeHeight - height) / 2, width + radius, height);
        _clip.RadiusX = _clip.RadiusY = radius;
        _fillScale.ScaleY = Math.Clamp(_value.Value, 0, 1);
    }

    private void OnSettled()
    {
        // The window shrinks back once the mixer has closed, so it costs little to draw.
        if (_mode != Mode.Mixer && _large && _width.Value <= SmallWidth)
        {
            _large = false;
            Place();
        }
        if (_mode == Mode.Hidden && _fullscreen && IsVisible) Hide();
    }

    private void EnsureLargeWindow()
    {
        if (_large) return;
        _large = true;
        Place();
    }

    private void ShowWindow()
    {
        if (_closing) return;
        Show();
        Place();
    }

    private void RestartHideTimer()
    {
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    // ------------------------------------------------------------------ Pointer

    private void OnZoneEnter()
    {
        _hideTimer.Stop();
        if (_mode != Mode.Hidden) return;
        SetMode(Mode.Line);
        _dwellTimer.Stop();
        _dwellTimer.Start();
    }

    private void OnZoneLeave()
    {
        if (ZoneHovered || _closing) return;
        _dwellTimer.Stop();
        if (_mode == Mode.Line) SetMode(Mode.Hidden);
        else if (_mode != Mode.Hidden) RestartHideTimer();
    }

    private bool IsInPill(DependencyObject element)
    {
        for (DependencyObject? node = element; node is not null; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (ReferenceEquals(node, _pill)) return true;
        return false;
    }

    private void OnColumnPress(object sender, MouseButtonEventArgs e)
    {
        if (_current?.Set is null || _mixerButton.IsMouseOver) return;
        _column.CaptureMouse();
        SetFromPointer(e);
        e.Handled = true;
    }

    private void OnColumnWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (_current is not { Set: { } set } level) return;
        set(Math.Clamp(level.Value + (e.Delta > 0 ? level.Step : -level.Step), 0, 1));
    }

    private void SetFromPointer(MouseEventArgs e)
    {
        if (_current?.Set is not { } set || _track.ActualHeight <= 0) return;
        double value = Math.Clamp(1 - e.GetPosition(_track).Y / _track.ActualHeight, 0, 1);
        if (Math.Abs(value - _current.Value) < 0.01) return;
        set(Math.Round(value, 2));
    }

    // ------------------------------------------------------------------ Levels

    public void ShowLevel(Level level)
    {
        if (_closing) return;
        _current = level;
        _caption.Text = level.Caption;
        _icon.Text = level.Glyph;
        AutomationProperties.SetName(_column, string.IsNullOrWhiteSpace(level.Name) ? level.Caption : $"{level.Name}: {level.Caption}");
        _value.Target = Math.Clamp(level.Value, 0, 1);
        _value.Response = 0.16;
        _value.Damping = 1;
        if (_mode is Mode.Hidden or Mode.Line)
        {
            // A new pill starts at the level instead of filling up from empty.
            _value.Snap(_value.Target);
            SetMode(Mode.Indicator);
        }
        else if (Animated) _springs.Start();
        else _springs.SnapAll();
        if (!ZoneHovered && !_column.IsMouseCaptured) RestartHideTimer();
    }

    private void OnVolumeChanged(object? sender, EventArgs e)
    {
        var audio = AppServices.Audio;
        // DockHub's own sliders show their level themselves; a new default device is not a change by the user.
        if (audio.LastChangeFromDockHub) return;
        var now = (audio.VolumePercent, audio.IsMuted);
        if (_lastVolume == now) return;
        HideWindowsIndicator();
        ShowSystemVolume();
    }

    private void ShowSystemVolume()
    {
        var audio = AppServices.Audio;
        int percent = audio.VolumePercent;
        bool muted = audio.IsMuted;
        _lastVolume = (percent, muted);
        ShowLevel(new Level(VolumeGlyph(percent, muted), muted ? 0 : percent / 100.0, muted ? L.T("Muted") : $"{percent}%", L.T("Volume"), 0.02,
            value =>
            {
                audio.Volume = (float)value;
                if (audio.IsMuted && value > 0) audio.IsMuted = false;
                ShowSystemVolume();
            }));
    }

    private void HideWindowsIndicator()
    {
        if (AppServices.Config.HideWindowsVolumeOsd) VolumeOsd.Hide();
    }

    private void StartMicrophoneWatch()
    {
        try
        {
            var microphone = AppServices.Microphone;
            microphone.EnsureStarted();
            _lastMicrophone = (microphone.DefaultDevice?.Id, microphone.IsMuted);
            microphone.Changed += OnMicrophoneChanged;
        }
        catch (Exception ex)
        {
            Log.Debug($"Microphone changes unavailable: {ex.Message}");
        }
    }

    /// <summary>The microphone muted or unmuted (a key on the headset or keyboard, a call app): shown for a moment.</summary>
    private void OnMicrophoneChanged()
    {
        var microphone = AppServices.Microphone;
        var now = (microphone.DefaultDevice?.Id, microphone.IsMuted);
        var last = _lastMicrophone;
        _lastMicrophone = now;
        if (now.Id is null || last is null || last.Value.Device != now.Id || last.Value.Muted == now.IsMuted) return;
        bool muted = now.IsMuted;
        ShowLevel(new Level(muted ? "" : "", muted ? 0 : 1, muted ? L.T("Off") : L.T("On"), L.T("Microphone"), 0, null));
    }

    // ------------------------------------------------------------------ Brightness

    /// <summary>Laptop panels report brightness keys through WMI; external screens do not, and then nothing is shown.</summary>
    private void StartBrightnessWatch()
    {
        try
        {
            var watcher = new ManagementEventWatcher(new ManagementScope(@"root\WMI"), new EventQuery("SELECT * FROM WmiMonitorBrightnessEvent"));
            watcher.EventArrived += OnBrightnessEvent;
            watcher.Start();
            _brightnessWatcher = watcher;
        }
        catch (Exception ex)
        {
            Log.Debug($"Brightness events unavailable: {ex.Message}");
            _brightnessWatcher = null;
        }
    }

    private void StopBrightnessWatch()
    {
        var watcher = _brightnessWatcher;
        _brightnessWatcher = null;
        if (watcher is null) return;
        try
        {
            watcher.EventArrived -= OnBrightnessEvent;
            watcher.Stop();
            watcher.Dispose();
        }
        catch (Exception ex)
        {
            Log.Debug($"Brightness events could not be stopped: {ex.Message}");
        }
    }

    private void OnBrightnessEvent(object sender, EventArrivedEventArgs e)
    {
        int percent;
        try { percent = Math.Clamp(Convert.ToInt32(e.NewEvent["Brightness"]), 0, 100); }
        catch { return; }
        Dispatcher.BeginInvoke(() =>
        {
            if (_closing) return;
            HideWindowsIndicator();
            ShowBrightness(percent);
        });
    }

    private void ShowBrightness(int percent)
        => ShowLevel(new Level("", percent / 100.0, $"{percent}%", L.T("Brightness"), 0.05,
            value =>
            {
                int target = (int)Math.Round(value * 100);
                _ = AppServices.Brightness.SetAsync(target);
                ShowBrightness(target);
            }));

    // ------------------------------------------------------------------ Mixer

    private void ToggleMixer()
    {
        if (_mode == Mode.Mixer)
        {
            SetMode(Mode.Indicator);
            return;
        }
        // The column shows the system volume next to the apps.
        if (_current?.Name != L.T("Volume")) ShowSystemVolume();
        // The slow part (asking Windows for the apps) runs before the pill starts to move, not during it.
        BuildMixer();
        SetMode(Mode.Mixer);
        _meterTimer.Start();
    }

    private void BuildMixer()
    {
        var output = AppServices.Audio.DefaultDevice;
        _outputName.Text = output?.Name ?? L.T("Output device");
        _outputGlyph.Text = output?.IsHeadphone == true ? "" : "";

        List<AudioService.AudioSessionInfo> sessions;
        try { sessions = AppServices.Audio.GetAudioSessions(); }
        catch (Exception ex)
        {
            Log.Debug($"Audio sessions could not be read: {ex.Message}");
            sessions = new();
        }
        // Apps with sound right now first, then open ones, system sounds last; the order does not change while open.
        var ordered = sessions
            .Select(session => (Session: session, Peak: session.ReadPeak()))
            .OrderByDescending(s => s.Peak > 0.002f)
            .ThenByDescending(s => s.Session.IsActive)
            .ThenBy(s => s.Session.IsSystemSounds)
            .ThenBy(s => AppName(s.Session).Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(s => s.Session)
            .ToList();

        _rows.Children.Clear();
        _mixerRows.Clear();
        foreach (var session in ordered)
        {
            var row = new MixerRow(this, session);
            _mixerRows.Add(row);
            _rows.Children.Add(row.Root);
        }
        if (ordered.Count == 0)
            _rows.Children.Add(new TextBlock
            {
                Text = L.T("No apps currently playing audio"),
                Foreground = _dimBrush,
                FontSize = 11.5,
                Margin = new Thickness(8, 14, 8, 14),
                HorizontalAlignment = HorizontalAlignment.Center,
            });

        int shown = Math.Max(1, ordered.Count);
        _mixerHeight = Math.Clamp(HeaderHeight + 6 + 10 + shown * RowHeight + 4, MinMixerHeight, MaxMixerHeight);
        _mixer.Height = _mixerHeight;
        _rowsScroller.ScrollToTop();
    }

    private void CloseMixerContent()
    {
        _meterTimer.Stop();
        // The rows go once they have faded; nothing of them is drawn or read meanwhile.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_mode == Mode.Mixer) return;
            _rows.Children.Clear();
            _mixerRows.Clear();
        });
    }

    private void OnAudioDevicesChanged(object? sender, EventArgs e)
    {
        if (_mode != Mode.Mixer || _closing) return;
        // Another output has other apps: build the list again and move the pill to its new height.
        BuildMixer();
        SetMode(Mode.Mixer, force: true);
        _meterTimer.Start();
    }

    private void OpenOutputMenu()
    {
        var audio = AppServices.Audio;
        var menu = new ContextMenu { PlacementTarget = _outputButton, Placement = PlacementMode.Bottom };
        foreach (var device in audio.Devices)
        {
            string id = device.Id;
            var item = new MenuItem { Header = device.Name, IsCheckable = true, IsChecked = device.Id == audio.DefaultDevice?.Id };
            item.Click += (_, _) => audio.SetDefaultDevice(id);
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) return;
        menu.Opened += (_, _) => _menuOpen = true;
        menu.Closed += (_, _) =>
        {
            _menuOpen = false;
            if (!ZoneHovered) RestartHideTimer();
        };
        menu.IsOpen = true;
    }

    private void OnMeterTick(object? sender, EventArgs e)
    {
        if (_mode != Mode.Mixer)
        {
            _meterTimer.Stop();
            return;
        }
        // Held while the pill moves, so the levels do not compete with it for frames.
        if (_springs.IsRunning) return;
        foreach (var row in _mixerRows) row.UpdateLevel();
    }

    /// <summary>The app's name as Windows describes the program ("Spotify", "Google Chrome") and its icon, read once per process.</summary>
    private (string Name, ImageSource? Icon) AppName(AudioService.AudioSessionInfo session)
    {
        if (session.IsSystemSounds) return (L.T("System sounds"), null);
        if (_apps.TryGetValue(session.ProcessId, out var known)) return known;
        string name = session.DisplayName;
        ImageSource? icon = null;
        try
        {
            if (GetProcessPath(session.ProcessId) is { Length: > 0 } path)
            {
                string description = FileVersionInfo.GetVersionInfo(path).FileDescription ?? "";
                if (!string.IsNullOrWhiteSpace(description)) name = description.Trim();
                icon = ShellIcons.GetIcon(path, 96);
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"App details could not be read: {ex.Message}");
        }
        if (string.IsNullOrWhiteSpace(name)) name = session.ProcessName;
        known = (name, icon);
        _apps[session.ProcessId] = known;
        return known;
    }

    /// <summary>One app in the mixer: icon, name, volume slider with its live level, percent and mute.</summary>
    private sealed class MixerRow
    {
        private readonly SideIndicatorWindow _owner;
        private readonly AudioService.AudioSessionInfo _session;
        private readonly Slider _slider;
        private readonly TextBlock _percent;
        private readonly Button _mute;
        private readonly ScaleTransform _levelScale = new(0, 1);
        private double _level;
        private bool _muted;

        public MixerRow(SideIndicatorWindow owner, AudioService.AudioSessionInfo session)
        {
            _owner = owner;
            _session = session;
            _muted = session.IsMuted;
            var (name, icon) = owner.AppName(session);

            FrameworkElement badge = icon is not null
                ? new CustomDock.Controls.IconImage { Icon = icon, Width = 22, Height = 22 }
                : new Border
                {
                    Width = 22,
                    Height = 22,
                    CornerRadius = new CornerRadius(11),
                    Background = owner._faintBrush,
                    Child = session.IsSystemSounds
                        ? owner.Glyph("", 11, owner._textBrush)
                        : new TextBlock
                        {
                            Text = name.Length > 0 ? name[..1].ToUpperInvariant() : "?",
                            FontSize = 11,
                            FontWeight = FontWeights.Bold,
                            Foreground = owner._textBrush,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                };
            badge.VerticalAlignment = VerticalAlignment.Center;
            badge.Margin = new Thickness(0, 0, 10, 0);

            var title = new TextBlock { Text = name, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = owner._textBrush, TextTrimming = TextTrimming.CharacterEllipsis };
            _slider = new Slider
            {
                Minimum = 0,
                Maximum = 100,
                Value = Math.Round(session.Volume * 100),
                SmallChange = 2,
                LargeChange = 10,
                IsMoveToPointEnabled = true,
                Focusable = false,
                Margin = new Thickness(-4, 0, 0, 0),
            };
            AutomationProperties.SetName(_slider, name);
            _slider.ValueChanged += (_, e) => SetVolume(e.NewValue);
            var level = new Border
            {
                Height = 3,
                CornerRadius = new CornerRadius(1.5),
                Background = owner._accentBrush,
                Opacity = 0.85,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(2, 0, 6, 0),
                RenderTransformOrigin = new Point(0, 0.5),
                RenderTransform = _levelScale,
                IsHitTestVisible = false,
            };
            var sliderArea = new Grid { Children = { _slider, level } };
            var middle = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, sliderArea } };

            _percent = new TextBlock { FontSize = 10.5, Foreground = owner._dimBrush, Width = 34, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            _mute = owner.IconButton("", 12, L.T("Mute"), ToggleMute, 30, 28);
            _mute.VerticalAlignment = VerticalAlignment.Center;

            var grid = new Grid { Height = RowHeight, Margin = new Thickness(8, 0, 4, 0), Background = Brushes.Transparent };
            foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            Grid.SetColumn(middle, 1);
            Grid.SetColumn(_percent, 2);
            Grid.SetColumn(_mute, 3);
            grid.Children.Add(badge);
            grid.Children.Add(middle);
            grid.Children.Add(_percent);
            grid.Children.Add(_mute);
            // The wheel over an app changes that app, not the system volume.
            grid.MouseWheel += (_, e) =>
            {
                e.Handled = true;
                _slider.Value = Math.Clamp(_slider.Value + (e.Delta > 0 ? 2 : -2), 0, 100);
            };
            Root = grid;
            ShowState();
        }

        public FrameworkElement Root { get; }

        private void SetVolume(double percent)
        {
            try { AppServices.Audio.SetSessionVolume(_session, (float)(percent / 100)); }
            catch (Exception ex) { Log.Debug($"App volume could not be set: {ex.Message}"); }
            ShowState();
        }

        private void ToggleMute()
        {
            _muted = !_muted;
            try { AppServices.Audio.SetSessionMute(_session, _muted); }
            catch (Exception ex) { Log.Debug($"App could not be muted: {ex.Message}"); }
            ShowState();
        }

        private void ShowState()
        {
            int percent = (int)Math.Round(_slider.Value);
            _percent.Text = $"{percent}%";
            var glyph = (TextBlock)((Border)_mute.Content).Child;
            glyph.Text = _muted || percent == 0 ? "" : "";
            AutomationProperties.SetName(_mute, _muted ? L.T("Unmute") : L.T("Mute"));
            _slider.Opacity = _muted ? 0.5 : 1;
        }

        /// <summary>The live level: rises at once and falls back slowly, like a level meter.</summary>
        public void UpdateLevel()
        {
            double target = _muted ? 0 : Math.Sqrt(_session.ReadPeak());
            _level += (target - _level) * (target > _level ? 0.6 : 0.18);
            if (_level < 0.003) _level = 0;
            _levelScale.ScaleX = _level;
        }
    }

    // ------------------------------------------------------------------ Building blocks

    private TextBlock Glyph(string glyph, double size, Brush brush)
    {
        var text = new TextBlock { Text = glyph, FontSize = size, Foreground = brush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        return text;
    }

    private Button IconButton(string glyph, double size, string name, Action action, double width, double height)
    {
        var face = new Border { Width = width, Height = height, CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Child = Glyph(glyph, size, _textBrush) };
        var button = new Button { Content = face, Cursor = Cursors.Hand, Focusable = false, Template = PlainButtonTemplate };
        AutomationProperties.SetName(button, name);
        button.MouseEnter += (_, _) => face.Background = _faintBrush;
        button.MouseLeave += (_, _) => face.Background = Brushes.Transparent;
        button.Click += (_, _) => action();
        return button;
    }

    private static readonly ControlTemplate PlainButtonTemplate = CreatePlainTemplate();

    private static ControlTemplate CreatePlainTemplate()
    {
        var template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        template.Seal();
        return template;
    }

    // ------------------------------------------------------------------ Placement, full screen and colors

    private void OnConfigChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppConfig.MonitorDevice):
                Place();
                UpdateFullscreen();
                break;
            case nameof(AppConfig.MediaNotchStyle):
                ApplyColors(animate: true);
                break;
            case nameof(AppConfig.HideWindowsVolumeOsd):
                if (!AppServices.Config.HideWindowsVolumeOsd) VolumeOsd.Restore();
                break;
        }
    }

    private void OnThemeChanged()
    {
        ApplyColors(animate: false);
        LiquidRim.Update(_rim);
    }

    private void OnCoverChanged() => ApplyColors(animate: true);

    private void ApplyColors(bool animate)
    {
        var colors = NotchPalette.Compute(this, NotchPalette.CoverColor);
        NotchPalette.Recolor(_pillBrush, colors.Background, animate);
        NotchPalette.Recolor(_accentBrush, colors.Accent, animate);
        NotchPalette.Recolor(_textBrush, colors.Text, false);
        NotchPalette.Recolor(_dimBrush, colors.Dim, false);
        NotchPalette.Recolor(_faintBrush, colors.Faint, false);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
        => Dispatcher.BeginInvoke(() =>
        {
            if (_closing) return;
            Place();
            UpdateFullscreen();
        });

    private void OnFullScreenAppsChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateFullscreen();

    /// <summary>
    /// Over a full screen app the empty window is hidden (a window over a game can cost it frames); it shows again for a
    /// change and hides once the pill has gone.
    /// </summary>
    private void UpdateFullscreen()
    {
        if (_closing) return;
        string device = MonitorHelper.GetPreferred(AppServices.Config.MonitorDevice).DeviceName;
        _fullscreen = _shell.Manager.FullScreenHelper.FullScreenApps.Any(app =>
            app.screen.IsVirtualScreen || string.Equals(app.screen.DeviceName, device, StringComparison.OrdinalIgnoreCase));
        if (_fullscreen && _mode == Mode.Hidden && IsVisible) Hide();
        else if (!_fullscreen && !IsVisible) ShowWindow();
    }

    /// <summary>The right edge of the main display's work area, centered on it, in physical pixels.</summary>
    private void Place()
    {
        if (_closing || _hwnd == IntPtr.Zero) return;
        var monitor = MonitorHelper.GetPreferred(AppServices.Config.MonitorDevice);
        double dpi = monitor.DpiScale;
        int width = (int)Math.Round((_large ? LargeWidth : SmallWidth) * dpi);
        int height = (int)Math.Round((_large ? LargeHeight : SmallHeight) * dpi);
        var area = monitor.WorkArea;
        int x = area.Right - width;
        int y = area.Top + (area.Bottom - area.Top - height) / 2;
        SetWindowPos(_hwnd, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }
}
