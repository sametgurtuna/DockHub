using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using DockHub.Core.Diagnostics;
using DockHub.Core.Design;
using DockHub.Core.Media;
using DockHub.Core.Power;
using DockHub.Core.Settings;
using DockHub.Core.Shell;
using DockHub.Platform;
using DockHub.UI.Design;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics;
using Windows.Storage.Streams;
using VirtualKey = Windows.System.VirtualKey;

namespace DockHub.ControlCenter;

/// <summary>
/// 1.x's control center, its core: Wi-Fi, Bluetooth and dark mode, the volume, the power mode, what plays, and a row of
/// shortcuts, in one panel by the dock's far end. Opens with Win+Alt+C (1.x's shortcut) or from the dock's menu, and
/// closes when it loses the focus or on Esc, as a popup does. The tiles follow 1.x's order and hidden tiles
/// ("controlCenterTiles"); the Wi-Fi list, the Bluetooth devices and the brightness come later.
/// <para>
/// Every tile has a fixed height, so the panel's size is known before it is drawn and it opens in one frame at its
/// place. Nothing of it exists while it is shut: it is made when it opens and dropped when it closes.
/// </para>
/// </summary>
internal sealed class ControlCenterWindow
{
    private const double PanelWidth = 360, Pad = 12, Gap = 8, TilePad = 10;
    private const double HeaderHeight = 34, ToggleHeight = 98, SoundHeight = 80, PowerHeight = 84, BatteryLine = 20;
    private const double MediaHeight = 76, ShortcutsHeight = 66;
    private const double Inner = PanelWidth - 2 * Pad - 2 * TilePad;
    private static readonly FontFamily Glyphs = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly string[] Drawable =
        [ControlCenterLayout.Connectivity, ControlCenterLayout.Sound, ControlCenterLayout.Power, ControlCenterLayout.Media, ControlCenterLayout.Shortcuts];

    private readonly AppHost _host;
    private readonly Window _window = new();
    private readonly Grid _root = new();
    private readonly StackPanel _body = new() { Spacing = Gap };
    private readonly ContentControl _keySink = new() { IsTabStop = true, Width = 1, Height = 1, Opacity = 0, UseSystemFocusVisuals = false };
    private readonly nint _hwnd;
    private readonly Win32.SubclassProc _subclass;
    private readonly DispatcherQueueTimer _poll;
    private readonly List<Action> _renders = [];
    private readonly MediaSessions _media;
    private readonly Radios _radios;
    private Palette _palette;
    private bool _acrylic, _activated, _closed, _dragging;
    private MediaInfo? _simulated;
    private string _coverKey = "";
    private ImageBrush? _cover;
    private double _height;
    private float? _volume;
    private bool _muted;
    private PowerMode? _powerMode;
    private PowerState _power;

    private ControlCenterWindow(AppHost host)
    {
        _host = host;
        _palette = host.Dock.Palette;
        _media = host.EnsureMedia();
        _radios = host.Radios;
        _window.Content = _root;
        _window.AppWindow.Title = "DockHub " + Strings.ControlCenter;
        _hwnd = Win32Interop.GetWindowFromWindowId(_window.AppWindow.Id);
        var presenter = OverlappedPresenter.Create();
        presenter.IsAlwaysOnTop = true;
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.SetBorderAndTitleBar(false, false);
        _window.AppWindow.SetPresenter(presenter);
        _window.AppWindow.IsShownInSwitchers = false;
        // Not in the taskbar or Alt+Tab, but it takes the focus: it closes when the focus goes elsewhere.
        WindowStyles.MakeToolWindow(_hwnd);
        WindowStyles.SetActivatable(_hwnd, true);
        _subclass = WndProc;
        Win32.SetWindowSubclass(_hwnd, _subclass, 1, 0);
        WindowStyles.MakeFrameless(_hwnd);
        WindowStyles.SetCorners(_hwnd, rounded: true);
        try
        {
            _window.SystemBackdrop = new DesktopAcrylicBackdrop();
            _acrylic = true;
        }
        catch (Exception e)
        {
            Log.Warn("control center backdrop: " + e.Message);
        }

        _root.Children.Add(_keySink);
        _root.Children.Add(_body);
        _body.Margin = new Thickness(Pad, 4, Pad, Pad);
        _keySink.KeyDown += OnKey;
        _root.KeyDown += OnKey;
        Build();

        _window.Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated)
            {
                if (_activated) _host.Ui.TryEnqueue(Close);
                return;
            }
            _activated = true;
            _keySink.Focus(FocusState.Programmatic);
        };
        _window.Closed += (_, _) => Closed();

        _poll = host.Ui.CreateTimer();
        _poll.Interval = TimeSpan.FromMilliseconds(500);
        _poll.IsRepeating = true;
        _poll.Tick += (_, _) => Poll();
        _radios.Changed += Render;
        _media.Changed += OnMediaChanged;
        host.Dock.PaletteChanged += OnPaletteChanged;
        _ = _radios.StartAsync();
        _ = _media.StartAsync();
    }

    /// <summary>The panel open now, if any.</summary>
    public static ControlCenterWindow? Current { get; private set; }

    public static DateTime LastClosed { get; private set; }

    public RectInt32 Rect { get; private set; }

    public bool Shown => !_closed;

    /// <summary>Whether the panel has the focus (Esc and closing on a click elsewhere need it).</summary>
    public bool Active => Win32.GetForegroundWindow() == _hwnd;

    public bool Acrylic => _acrylic;

    /// <summary>What the tiles show now, for the measurement.</summary>
    public string Summary
    {
        get
        {
            string Radio(bool? on) => on switch { true => "on", false => "off", null => "none" };
            var media = Media;
            return $"wi-fi {Radio(_radios.WiFi)}, bluetooth {Radio(_radios.Bluetooth)}{(_radios.AccessDenied ? " (denied)" : "")}, "
                + $"dark {_host.Dock.IsDark}, volume {(_volume is { } v ? $"{Math.Round(v * 100)}%{(_muted ? " muted" : "")}" : "none")}, "
                + $"power {_powerMode?.ToString() ?? "managed"}{(_power.BatteryPercent is { } b ? $", battery {b}%" : "")}, "
                + $"media {(media.HasSession ? $"\"{media.Title}\" {(media.Playing ? "playing" : "paused")}, cover {_cover is not null}" : "none")}";
        }
    }

    /// <summary>Opens the panel, or closes it when it is open.</summary>
    public static void Toggle(AppHost host)
    {
        if (Current is { } open)
        {
            open.Close();
            return;
        }
        // The click that took the focus from the panel (and closed it) must not open it again.
        if (DateTime.UtcNow - LastClosed < TimeSpan.FromMilliseconds(250)) return;
        Open(host);
    }

    public static ControlCenterWindow? Open(AppHost host)
    {
        if (Current is { } open)
        {
            WindowTracker.Activate(open._hwnd);
            return open;
        }
        try
        {
            Current = new ControlCenterWindow(host);
        }
        catch (Exception e)
        {
            Log.Error("control center", e);
            return null;
        }
        Current.ShowNow();
        return Current;
    }

    public void Close()
    {
        if (_closed) return;
        try
        {
            _window.Close();
        }
        catch (Exception e)
        {
            Log.Warn($"control center didn't close: {e.Message}");
            Closed();
        }
    }

    /// <summary>The measurement shows a made-up song (null: back to what Windows reports).</summary>
    public void Simulate(MediaInfo? media)
    {
        _simulated = media;
        OnMediaChanged();
    }

    private MediaInfo Media => _simulated ?? _media.Current;

    /// <summary>Beside the top bar's button while the bar is on (like a Mac's menu bar), else by the dock's far end.</summary>
    private DockEdge Edge => _host.Bar?.EdgeOf ?? _host.Shared.Edge;

    private void Closed()
    {
        if (_closed) return;
        _closed = true;
        _poll.Stop();
        _radios.Changed -= Render;
        _media.Changed -= OnMediaChanged;
        _host.Dock.PaletteChanged -= OnPaletteChanged;
        LastClosed = DateTime.UtcNow;
        if (ReferenceEquals(Current, this)) Current = null;
    }

    private void ShowNow()
    {
        Poll();
        Place();
        Place();
        _window.Activate();
        if (!Active) WindowTracker.Activate(_hwnd);
        _poll.Start();
        Appear();
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        e.Handled = true;
        Close();
    }

    private void OnPaletteChanged()
    {
        if (_closed) return;
        _palette = _host.Dock.Palette;
        double height = _height;
        Build();
        if (height != _height) Place();
    }

    private void OnMediaChanged()
    {
        if (_closed) return;
        var media = Media;
        string key = media.HasSession ? media.TrackKey : "";
        if (key != _coverKey)
        {
            _coverKey = key;
            _cover = null;
            _ = LoadCoverAsync(media.Cover, key);
        }
        Render();
    }

    private nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint data)
    {
        if (msg == Win32.WM_NCCALCSIZE && wParam != 0) return 0;
        return Win32.DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    // ---------------------------------------------------------------- Place

    /// <summary>The corner of the work area beside the top bar's button, or beside the dock's far end.</summary>
    private void Place()
    {
        double scale = Win32.GetDpiForWindow(_hwnd) is var dpi and > 0 ? dpi / 96.0 : 1;
        var area = _host.Dock.Display.WorkArea;
        int w = (int)Math.Ceiling(PanelWidth * scale), h = (int)Math.Ceiling(_height * scale), m = (int)(12 * scale);
        var edge = Edge;
        int x = edge == DockEdge.Left ? area.X + m : area.X + area.Width - w - m;
        int y = edge == DockEdge.Top ? area.Y + m : area.Y + area.Height - h - m;
        Rect = new RectInt32(x, Math.Max(area.Y, y), w, Math.Min(h, area.Height));
        _window.AppWindow.MoveAndResize(Rect);
    }

    private void Appear()
    {
        if (_host.Dock.MotionOff) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(_root);
            var compositor = visual.Compositor;
            var edge = Edge;
            visual.CenterPoint = new Vector3(edge == DockEdge.Left ? 0 : (float)PanelWidth, edge == DockEdge.Top ? 0 : (float)_height, 0);
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.9f), new Vector2(0.3f, 1f));
            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0, 0);
            fade.InsertKeyFrame(1, 1, ease);
            fade.Duration = TimeSpan.FromMilliseconds(160);
            var grow = compositor.CreateVector3KeyFrameAnimation();
            grow.InsertKeyFrame(0, new Vector3(0.96f, 0.96f, 1));
            grow.InsertKeyFrame(1, Vector3.One, ease);
            grow.Duration = TimeSpan.FromMilliseconds(_host.Dock.MotionReduced ? 1 : 200);
            visual.StartAnimation("Opacity", fade);
            visual.StartAnimation("Scale", grow);
        }
        catch (Exception e)
        {
            Log.Warn("control center motion: " + e.Message);
        }
    }

    // ---------------------------------------------------------------- Build

    /// <summary>The tiles, in 1.x's order. Each has a fixed height, so the panel's height is their sum.</summary>
    private void Build()
    {
        _renders.Clear();
        _body.Children.Clear();
        uint tint = _palette.Surface;
        _root.Background = Brushes.Of(_acrylic ? (tint & 0x00FFFFFF) | 0xB4000000 : tint | 0xFF000000);
        _root.RequestedTheme = _host.Dock.IsDark ? ElementTheme.Dark : ElementTheme.Light;

        var header = new TextBlock
        {
            Text = Strings.ControlCenter,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.Of(_palette.Text),
            Height = HeaderHeight,
            Padding = new Thickness(4, 8, 0, 0),
        };
        _body.Children.Add(header);
        double height = 4 + HeaderHeight + Pad;

        bool battery = Platform.Power.Read().BatteryPercent is not null;
        bool powerNote = battery || PowerModes.Current() is null;
        foreach (string id in ControlCenterLayout.Shown(_host.Shared.ControlCenterTiles, Drawable))
        {
            FrameworkElement tile = id switch
            {
                ControlCenterLayout.Connectivity => Toggles(),
                ControlCenterLayout.Sound => SoundTile(),
                ControlCenterLayout.Power => PowerTile(powerNote),
                ControlCenterLayout.Media => MediaTile(),
                _ => ShortcutsTile(),
            };
            _body.Children.Add(tile);
            height += tile.Height + Gap;
        }
        _height = height;
        Render();
    }

    private void Render()
    {
        if (_closed) return;
        foreach (var render in _renders) render();
    }

    private void Poll()
    {
        if (_closed) return;
        if (!_dragging)
        {
            (_volume, _muted) = Volume.Read();
        }
        _powerMode = PowerModes.Current();
        _power = Platform.Power.Read();
        Render();
    }

    private Border Tile(UIElement child, double height) => new()
    {
        Height = height,
        CornerRadius = new CornerRadius(14),
        Padding = new Thickness(TilePad),
        Background = Brushes.Of(_palette.Highlight),
        BorderBrush = Brushes.Of(_palette.Separator),
        BorderThickness = new Thickness(0.5),
        Child = child,
    };

    private TextBlock Text(double size, uint color, bool bold = false, double width = double.NaN) => new()
    {
        FontSize = size,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = Brushes.Of(color),
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.NoWrap,
        MaxLines = 1,
        Width = width,
    };

    private static FontIcon Glyph(string glyph, double size, uint color) => new()
    {
        Glyph = glyph,
        FontFamily = Glyphs,
        FontSize = size,
        Foreground = Brushes.Of(color),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>Hover shows it can be used; a tap does it.</summary>
    private void Clickable(Border element, Action action, Func<uint> rest)
    {
        element.PointerEntered += (_, _) => element.Background = Brushes.Of(Blend(rest(), _palette.Highlight));
        element.PointerExited += (_, _) => element.Background = Brushes.Of(rest());
        element.Tapped += (_, e) =>
        {
            e.Handled = true;
            action();
        };
    }

    /// <summary>A second highlight over a color: the hover of a tile that already has one.</summary>
    private static uint Blend(uint under, uint over)
    {
        double a = (over >> 24) / 255.0;
        if ((under >> 24) == 0) return over;
        byte Mix(int shift) => (byte)Math.Round(((under >> shift) & 0xFF) * (1 - a) + ((over >> shift) & 0xFF) * a);
        return (under & 0xFF000000) | ((uint)Mix(16) << 16) | ((uint)Mix(8) << 8) | Mix(0);
    }

    // Wi-Fi, Bluetooth, dark mode

    private FrameworkElement Toggles()
    {
        var grid = new Grid { Height = ToggleHeight, ColumnSpacing = Gap };
        for (int i = 0; i < 3; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(ToggleTile(0, "\uE701", "Wi-Fi", () => _radios.WiFi,
            () => _radios.WiFi == true ? Radios.WifiName() ?? Strings.On : null, () => ToggleRadio(wifi: true)));
        grid.Children.Add(ToggleTile(1, "\uE702", "Bluetooth", () => _radios.Bluetooth, null, () => ToggleRadio(wifi: false)));
        grid.Children.Add(ToggleTile(2, "\uE793", Strings.DarkMode, () => _host.Dock.IsDark, null, () => SetDarkMode(!_host.Dock.IsDark)));
        return grid;
    }

    private Border ToggleTile(int column, string glyph, string name, Func<bool?> state, Func<string?>? detail, Action action)
    {
        var disc = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(17) };
        var icon = Glyph(glyph, 15, _palette.Text);
        disc.Child = icon;
        double width = (PanelWidth - 2 * Pad - 2 * Gap) / 3 - 2 * TilePad;
        var title = Text(12.5, _palette.Text, bold: true, width: width);
        title.Text = name;
        var line = Text(11.5, _palette.TextDim, width: width);
        var panel = new StackPanel { Spacing = 2, Children = { disc, title, line } };
        disc.Margin = new Thickness(0, 0, 0, 6);
        disc.HorizontalAlignment = HorizontalAlignment.Left;
        var tile = Tile(panel, ToggleHeight);
        Grid.SetColumn(tile, column);
        Clickable(tile, action, () => _palette.Highlight);
        _renders.Add(() =>
        {
            bool? on = state();
            disc.Background = Brushes.Of(on == true ? _palette.Accent : _palette.Track);
            icon.Foreground = Brushes.Of(on == true ? 0xFFFFFFFF : on is null ? _palette.TextFaint : _palette.Text);
            line.Text = (on == true ? detail?.Invoke() : null) ?? (on switch { true => Strings.On, false => Strings.Off, null => Strings.NotAvailable });
        });
        return tile;
    }

    private async void ToggleRadio(bool wifi)
    {
        if (await _radios.ToggleAsync(wifi)) return;
        // Windows didn't let DockHub switch it (or there is no such radio): its own page can.
        Close();
        ShellLaunch.Start(wifi ? "ms-settings:network-wifi" : "ms-settings:bluetooth");
    }

    /// <summary>Windows and DockHub dark or light together, as 1.x's switch.</summary>
    private void SetDarkMode(bool dark)
    {
        WindowsTheme.SetDark(dark);
        // "Same as Windows" follows by itself; a fixed or automatic choice is set to match.
        if (_host.Shared.Theme != ThemePreference.System) _host.Shared.Theme = dark ? ThemePreference.Dark : ThemePreference.Light;
    }

    // Sound

    private FrameworkElement SoundTile()
    {
        const double speaker = 32, trackWidth = Inner - speaker - 12;
        var title = Text(12.5, _palette.Text, bold: true);
        title.Text = Strings.Sound;
        var value = Text(12, _palette.TextDim);
        value.HorizontalAlignment = HorizontalAlignment.Right;
        var top = new Grid { Height = 20, Children = { title, value } };

        var disc = new Border { Width = speaker, Height = speaker, CornerRadius = new CornerRadius(speaker / 2), Background = Brushes.Of(_palette.Track) };
        var icon = Glyph("\uE767", 14, _palette.Text);
        disc.Child = icon;
        Clickable(disc, () =>
        {
            Volume.SetMuted(!_muted);
            Poll();
        }, () => _palette.Track);

        // The slider: a track, its filled part and a knob, on a canvas of known width.
        var track = new Rectangle { Width = trackWidth, Height = 4, RadiusX = 2, RadiusY = 2, Fill = Brushes.Of(_palette.Track) };
        var fill = new Rectangle { Height = 4, RadiusX = 2, RadiusY = 2, Fill = Brushes.Of(_palette.Accent) };
        var knob = new Ellipse { Width = 16, Height = 16, Fill = Brushes.Of(0xFFFFFFFF), Stroke = Brushes.Of(_palette.Separator), StrokeThickness = 1 };
        var slider = new Canvas { Width = trackWidth, Height = speaker, Background = Brushes.Of(0x00000000) };
        Canvas.SetTop(track, speaker / 2 - 2);
        Canvas.SetTop(fill, speaker / 2 - 2);
        Canvas.SetTop(knob, speaker / 2 - 8);
        slider.Children.Add(track);
        slider.Children.Add(fill);
        slider.Children.Add(knob);
        void SetFrom(double x)
        {
            float level = (float)Math.Clamp(x / trackWidth, 0, 1);
            if (_volume is { } old && Math.Abs(old - level) < 0.005f) return;
            _volume = level;
            _muted = level <= 0 && _muted;
            Volume.Set(level);
            Render();
        }
        slider.PointerPressed += (_, e) =>
        {
            if (_volume is null) return;
            _dragging = slider.CapturePointer(e.Pointer);
            SetFrom(e.GetCurrentPoint(slider).Position.X);
            e.Handled = true;
        };
        slider.PointerMoved += (_, e) =>
        {
            if (_dragging) SetFrom(e.GetCurrentPoint(slider).Position.X);
        };
        void EndDrag()
        {
            _dragging = false;
            Poll();
        }
        slider.PointerReleased += (_, e) =>
        {
            slider.ReleasePointerCapture(e.Pointer);
            EndDrag();
        };
        slider.PointerCaptureLost += (_, _) => { if (_dragging) EndDrag(); };

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 8, 0, 0), Children = { disc, slider } };
        var tile = Tile(new StackPanel { Children = { top, row } }, SoundHeight);
        // The wheel anywhere on the tile, 2% a notch.
        tile.PointerWheelChanged += (_, e) =>
        {
            if (_volume is not { } level) return;
            e.Handled = true;
            int delta = e.GetCurrentPoint(tile).Properties.MouseWheelDelta;
            float next = Math.Clamp(level + Math.Sign(delta) * 0.02f, 0, 1);
            _volume = next;
            Volume.Set(next);
            Render();
        };
        _renders.Add(() =>
        {
            float level = _volume ?? 0;
            double x = level * trackWidth;
            fill.Width = Math.Max(0, x);
            Canvas.SetLeft(knob, Math.Clamp(x - 8, 0, trackWidth - 16));
            knob.Visibility = _volume is null ? Visibility.Collapsed : Visibility.Visible;
            fill.Opacity = _muted ? 0.35 : 1;
            icon.Glyph = _volume is null || _muted || level <= 0 ? "\uE74F" : level < 0.34 ? "\uE993" : level < 0.67 ? "\uE994" : "\uE767";
            value.Text = _volume is null ? Strings.NoOutput : _muted ? Strings.Muted : $"{Math.Round(level * 100)}%";
        });
        return tile;
    }

    // Power mode

    private FrameworkElement PowerTile(bool withNote)
    {
        var title = Text(12.5, _palette.Text, bold: true);
        title.Text = Strings.PowerMode;
        var buttons = new Grid { Height = 32, ColumnSpacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        var modes = new[] { (PowerMode.BestEfficiency, Strings.Efficiency, "\uEC0A"), (PowerMode.Balanced, Strings.Balanced, "\uE945"), (PowerMode.BestPerformance, Strings.Performance, "\uE9D9") };
        for (int i = 0; i < modes.Length; i++)
        {
            var (mode, name, glyph) = modes[i];
            buttons.ColumnDefinitions.Add(new ColumnDefinition());
            var label = Text(12, _palette.Text);
            label.Text = name;
            label.VerticalAlignment = VerticalAlignment.Center;
            var icon = Glyph(glyph, 12, _palette.Text);
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, Children = { icon, label } };
            var button = new Border { CornerRadius = new CornerRadius(9), Child = content };
            Grid.SetColumn(button, i);
            buttons.Children.Add(button);
            uint Rest() => _powerMode == mode ? _palette.Accent : _palette.Track;
            Clickable(button, () =>
            {
                if (PowerModes.TrySet(mode)) Poll();
                else
                {
                    Close();
                    ShellLaunch.Start("ms-settings:powersleep");
                }
            }, Rest);
            _renders.Add(() =>
            {
                bool chosen = _powerMode == mode;
                button.Background = Brushes.Of(Rest());
                label.Foreground = icon.Foreground = Brushes.Of(chosen ? 0xFFFFFFFF : _palette.Text);
            });
        }
        var note = Text(11.5, _palette.TextDim);
        note.Margin = new Thickness(0, 6, 0, 0);
        var panel = new StackPanel { Children = { title, buttons } };
        if (withNote) panel.Children.Add(note);
        _renders.Add(() =>
        {
            note.Text = _powerMode is null ? Strings.PowerManaged
                : _power.BatteryPercent is { } percent ? Strings.BatteryLine(percent, _power.OnBattery) : "";
        });
        return Tile(panel, PowerHeight + (withNote ? BatteryLine : 0));
    }

    // Media

    private FrameworkElement MediaTile()
    {
        const double side = 52, button = 30;
        var cover = new Border { Width = side, Height = side, CornerRadius = new CornerRadius(9) };
        var placeholder = Glyph("\uE8D6", 20, _palette.TextDim);
        cover.Child = placeholder;
        double words = Inner - side - 12 - 3 * button - 8;
        var title = Text(13, _palette.Text, bold: true, width: words);
        var artist = Text(12, _palette.TextDim, width: words);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Children = { title, artist } };

        Border Button(string glyph, Func<Task<bool>> command, out FontIcon icon)
        {
            icon = Glyph(glyph, 13, _palette.Text);
            var b = new Border { Width = button, Height = button, CornerRadius = new CornerRadius(button / 2), Background = Brushes.Of(0x00000000), Child = icon };
            Clickable(b, () => { if (_simulated is null) _ = command(); }, () => 0x00000000);
            return b;
        }
        var previous = Button("\uE892", _media.PreviousAsync, out _);
        var play = Button("\uE768", _media.PlayPauseAsync, out var playIcon);
        var next = Button("\uE893", _media.NextAsync, out _);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { previous, play, next } };

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(text, 1);
        Grid.SetColumn(controls, 2);
        grid.Children.Add(cover);
        grid.Children.Add(text);
        grid.Children.Add(controls);
        var tile = Tile(grid, MediaHeight);
        _renders.Add(() =>
        {
            var media = Media;
            bool has = media.HasSession;
            title.Text = has ? (string.IsNullOrWhiteSpace(media.Title) ? media.AppName : media.Title) : Strings.NothingPlaying;
            artist.Text = has ? (string.IsNullOrWhiteSpace(media.Artist) ? media.AppName : media.Artist) : "";
            controls.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            playIcon.Glyph = media.Playing ? "\uE769" : "\uE768";
            previous.Opacity = media.CanPrevious ? 1 : 0.35;
            next.Opacity = media.CanNext ? 1 : 0.35;
            cover.Background = (Brush?)_cover ?? Brushes.Of(_palette.Track);
            placeholder.Visibility = _cover is null ? Visibility.Visible : Visibility.Collapsed;
        });
        return tile;
    }

    private async Task LoadCoverAsync(byte[]? bytes, string key)
    {
        ImageBrush? brush = null;
        if (bytes is not null)
        {
            try
            {
                using var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(bytes.AsBuffer());
                stream.Seek(0);
                var image = new BitmapImage { DecodePixelWidth = 104 };
                await image.SetSourceAsync(stream);
                brush = new ImageBrush { ImageSource = image, Stretch = Stretch.UniformToFill };
            }
            catch (Exception e)
            {
                Log.Warn("control center cover: " + e.Message);
            }
        }
        if (key != _coverKey || _closed) return;
        _cover = brush;
        Render();
    }

    // Shortcuts

    private FrameworkElement ShortcutsTile()
    {
        var grid = new Grid();
        var items = new (string Glyph, string Name, Action Action)[]
        {
            ("\uF7ED", Strings.Screenshot, () => ShellLaunch.Start("ms-screenclip:")),
            ("\uE72E", Strings.Lock, () => LockWorkStation()),
            ("\uE713", Strings.Settings, () => DockHub.Settings.SettingsWindow.Open(_host)),
            ("\uE770", Strings.WindowsSettings, () => ShellLaunch.Start("ms-settings:")),
        };
        double width = Inner / items.Length;
        for (int i = 0; i < items.Length; i++)
        {
            var (glyph, name, action) = items[i];
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var label = Text(11, _palette.TextDim, width: width - 4);
            label.Text = name;
            label.TextAlignment = TextAlignment.Center;
            var disc = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Background = Brushes.Of(_palette.Track), Child = Glyph(glyph, 13, _palette.Text) };
            var item = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = Brushes.Of(0x00000000),
                Child = new StackPanel { Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center, Children = { disc, label } },
            };
            Grid.SetColumn(item, i);
            grid.Children.Add(item);
            Clickable(item, () =>
            {
                // The panel goes first, so what opens comes to the front.
                Close();
                action();
            }, () => 0x00000000);
        }
        var tile = Tile(grid, ShortcutsHeight);
        tile.Padding = new Thickness(TilePad, 6, TilePad, 4);
        return tile;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();
}
