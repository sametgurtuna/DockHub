using System.Management;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Native;
using Microsoft.Win32;
using static CustomDock.Native.NativeMethods;

namespace CustomDock.Notch;

/// <summary>
/// A tall pill that slides out of the right edge of the main display, centered, when the volume or the brightness
/// changes (keys, Windows, other apps) and slides back after a moment. While it shows, the wheel or a drag on it
/// changes the level further. DockHub's own sliders do not open it; the wheel on the media notch does, for the app
/// that plays.
/// </summary>
public sealed class SideIndicatorWindow : Window
{
    /// <summary>What the indicator shows: an icon, the level (0-1), its text, a name for screen readers, the wheel's step and a way to change it.</summary>
    public sealed record Level(string Glyph, double Value, string Caption, string Name, double Step, Action<double>? Set);

    private const double PillWidth = 46;
    private const double PillHeight = 196;
    private const double WindowWidth = 52;
    private const double WindowHeight = 210;
    private const double HiddenOffset = PillWidth + 4;
    private static readonly TimeSpan ShowFor = TimeSpan.FromSeconds(1.6);

    /// <summary>The open indicator, for the media notch's wheel; null while the setting is off.</summary>
    public static SideIndicatorWindow? Current { get; private set; }

    private readonly IntPtr _hwnd;
    private readonly Border _pill;
    private readonly TranslateTransform _slide = new(HiddenOffset, 0);
    private readonly ScaleTransform _fillScale = new(1, 0);
    private readonly Border _track;
    private readonly TextBlock _caption;
    private readonly TextBlock _icon;
    private readonly Spring _offset = new(HiddenOffset, 0.3);
    private readonly Spring _value = new(0, 0.002);
    private readonly SpringGroup _springs;
    private readonly DispatcherTimer _hideTimer = new() { Interval = ShowFor };
    private readonly SolidColorBrush _pillBrush = new(Color.FromRgb(0x0E, 0x0F, 0x12));
    private readonly SolidColorBrush _textBrush = new(Colors.White);
    private readonly SolidColorBrush _faintBrush = new(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));

    private Level? _current;
    private (int Percent, bool Muted)? _lastVolume;
    private ManagementEventWatcher? _brightnessWatcher;
    private bool _hiding;
    private bool _closing;

    public SideIndicatorWindow()
    {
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
        Title = "DockHub Indicator";
        SetResourceReference(FontFamilyProperty, "UiFont");
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

        _caption = new TextBlock
        {
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = _textBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 14, 0, 0),
        };
        var fill = new Border
        {
            Background = _textBrush,
            CornerRadius = new CornerRadius(4),
            RenderTransformOrigin = new Point(0.5, 1),
            RenderTransform = _fillScale,
        };
        _track = new Border
        {
            Width = 8,
            CornerRadius = new CornerRadius(4),
            Background = _faintBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 10),
            Child = fill,
            ClipToBounds = true,
        };
        _icon = new TextBlock
        {
            FontSize = 16,
            Foreground = _textBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 14),
        };
        _icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_track, 1);
        Grid.SetRow(_icon, 2);
        layout.Children.Add(_caption);
        layout.Children.Add(_track);
        layout.Children.Add(_icon);

        // Attached to the edge: only the corners facing the screen are rounded.
        _pill = new Border
        {
            Width = PillWidth,
            Height = PillHeight,
            Background = _pillBrush,
            CornerRadius = new CornerRadius(PillWidth / 2, 0, 0, PillWidth / 2),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = _slide,
            Child = layout,
            Cursor = Cursors.Hand,
        };
        Content = _pill;

        _springs = new SpringGroup(ApplySprings, _offset, _value);
        _springs.Settled += () =>
        {
            if (!_hiding) return;
            _hiding = false;
            Hide();
        };

        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            if (_pill.IsMouseOver || _pill.IsMouseCaptured) _hideTimer.Start();
            else SlideOut();
        };
        _pill.MouseEnter += (_, _) => _hideTimer.Stop();
        _pill.MouseLeave += (_, _) => { if (!_pill.IsMouseCaptured) RestartHideTimer(); };
        _pill.MouseWheel += OnWheel;
        _pill.MouseLeftButtonDown += (_, e) =>
        {
            if (_current?.Set is null) return;
            _pill.CaptureMouse();
            SetFromPointer(e);
            e.Handled = true;
        };
        _pill.MouseMove += (_, e) => { if (_pill.IsMouseCaptured) SetFromPointer(e); };
        _pill.MouseLeftButtonUp += (_, e) =>
        {
            if (!_pill.IsMouseCaptured) return;
            _pill.ReleaseMouseCapture();
            e.Handled = true;
            if (!_pill.IsMouseOver) RestartHideTimer();
        };

        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        WindowEffects.MakeToolWindow(_hwnd, noActivate: true);
        ManagedShell.Common.Helpers.WindowHelper.ExcludeWindowFromPeek(_hwnd);

        DpiChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Place);
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        AppServices.Config.PropertyChanged += OnConfigChanged;
        ThemeManager.ThemeChanged += ApplyColors;

        var audio = AppServices.Audio;
        _lastVolume = (audio.VolumePercent, audio.IsMuted);
        audio.VolumeChanged += OnVolumeChanged;
        StartBrightnessWatch();
        ApplyColors();
        Current = this;
    }

    public void CloseIndicator()
    {
        if (_closing) return;
        _closing = true;
        if (ReferenceEquals(Current, this)) Current = null;
        _hideTimer.Stop();
        _springs.Stop();
        AppServices.Audio.VolumeChanged -= OnVolumeChanged;
        StopBrightnessWatch();
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        AppServices.Config.PropertyChanged -= OnConfigChanged;
        ThemeManager.ThemeChanged -= ApplyColors;
        Close();
    }

    public static string VolumeGlyph(int percent, bool muted)
        => muted || percent == 0 ? "" : percent < 34 ? "" : percent < 67 ? "" : "";

    // ------------------------------------------------------------------ Showing

    public void ShowLevel(Level level)
    {
        if (_closing) return;
        _current = level;
        _caption.Text = level.Caption;
        _icon.Text = level.Glyph;
        AutomationProperties.SetName(_pill, string.IsNullOrWhiteSpace(level.Name) ? level.Caption : $"{level.Name}: {level.Caption}");
        _value.Target = Math.Clamp(level.Value, 0, 1);
        _value.Response = 0.16;

        bool animate = Motion.Level != MotionLevel.Off;
        if (!IsVisible)
        {
            _offset.Snap(animate ? HiddenOffset : 0);
            _value.Snap(_value.Target);
            ApplySprings();
            Show();
            Place();
        }
        _hiding = false;
        _offset.Target = 0;
        _offset.Response = Motion.IsReduced ? 0.2 : 0.3;
        if (animate) _springs.Start();
        else _springs.SnapAll();
        if (!_pill.IsMouseOver && !_pill.IsMouseCaptured) RestartHideTimer();
    }

    private void RestartHideTimer()
    {
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void SlideOut()
    {
        if (!IsVisible || _closing) return;
        if (Motion.Level == MotionLevel.Off)
        {
            Hide();
            return;
        }
        _hiding = true;
        _offset.Target = HiddenOffset;
        _offset.Response = 0.26;
        _springs.Start();
    }

    private void ApplySprings()
    {
        _slide.X = _offset.Value;
        _fillScale.ScaleY = Math.Clamp(_value.Value, 0, 1);
    }

    // ------------------------------------------------------------------ Input

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (_current is not { Set: { } set } level) return;
        set(Math.Clamp(level.Value + (e.Delta > 0 ? level.Step : -level.Step), 0, 1));
    }

    private void SetFromPointer(MouseEventArgs e)
    {
        if (_current?.Set is not { } set || _track.ActualHeight <= 0) return;
        double y = e.GetPosition(_track).Y;
        double value = Math.Clamp(1 - y / _track.ActualHeight, 0, 1);
        // Small moves of the hand are not worth a change each.
        if (Math.Abs(value - _current.Value) < 0.01) return;
        set(Math.Round(value, 2));
    }

    // ------------------------------------------------------------------ Volume

    private void OnVolumeChanged(object? sender, EventArgs e)
    {
        var audio = AppServices.Audio;
        // DockHub's own sliders show their level themselves; a new default device is not a change by the user.
        if (audio.LastChangeFromDockHub) return;
        var now = (audio.VolumePercent, audio.IsMuted);
        if (_lastVolume == now) return;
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
        Dispatcher.BeginInvoke(() => { if (!_closing) ShowBrightness(percent); });
    }

    private void ShowBrightness(int percent)
        => ShowLevel(new Level("", percent / 100.0, $"{percent}%", L.T("Brightness"), 0.05,
            value =>
            {
                int target = (int)Math.Round(value * 100);
                _ = AppServices.Brightness.SetAsync(target);
                ShowBrightness(target);
            }));

    // ------------------------------------------------------------------ Placement and colors

    private void OnConfigChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppConfig.MonitorDevice)) Place();
        else if (e.PropertyName == nameof(AppConfig.MediaNotchStyle)) ApplyColors();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
        => Dispatcher.BeginInvoke(() => { if (!_closing) Place(); });

    /// <summary>The right edge of the main display's work area, centered on it, in physical pixels.</summary>
    private void Place()
    {
        if (_closing || _hwnd == IntPtr.Zero) return;
        var monitor = MonitorHelper.GetPreferred(AppServices.Config.MonitorDevice);
        double dpi = monitor.DpiScale;
        int width = (int)Math.Round(WindowWidth * dpi);
        int height = (int)Math.Round(WindowHeight * dpi);
        var area = monitor.WorkArea;
        int x = area.Right - width;
        int y = area.Top + (area.Bottom - area.Top - height) / 2;
        SetWindowPos(_hwnd, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    /// <summary>Black like the notch, or the dock's theme (with the notch's Theme style and in high contrast).</summary>
    private void ApplyColors()
    {
        bool theme = AppServices.Config.MediaNotchStyle == NotchStyle.Theme || ThemeManager.IsHighContrast;
        Color background = Color.FromRgb(0x0E, 0x0F, 0x12), text = Colors.White;
        if (theme)
        {
            if (TryFindResource("DockSolidBrush") is SolidColorBrush dock) background = dock.Color;
            if (TryFindResource("TextPrimaryBrush") is SolidColorBrush primary) text = primary.Color;
        }
        _pillBrush.Color = background;
        _textBrush.Color = text;
        _faintBrush.Color = Color.FromArgb(0x40, text.R, text.G, text.B);
    }
}
