using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Native;
using CustomDock.Services;
using CustomDock.Widgets;
using Windows.Devices.Radios;

namespace CustomDock.Dock;

/// <summary>
/// The control center: the quick settings in one panel, like the one on a Mac. Wi-Fi, Bluetooth, Do Not Disturb, the
/// microphone, screen brightness, sound and its output, the power mode, what is playing, and a row of shortcuts.
/// Opens from its button on the top bar (or the dock's tray), or with a shortcut (Win+Alt+C by default). Closes when it
/// loses focus or on Esc. Every tile reads the same services the widgets use, so nothing here keeps its own state.
/// </summary>
public sealed class ControlCenterWindow : Window
{
    private const double PanelWidth = 348;
    private static ControlCenterWindow? s_instance;
    private static DateTime s_closedAt;

    private readonly FrameworkElement? _anchor;
    private readonly Border _frame;
    private readonly List<Action> _renders = new();
    private readonly List<Action> _unsubscribe = new();
    private bool _closing;

    public static void Toggle() => Toggle(null);

    /// <summary>Opens the panel by <paramref name="anchor"/> (its button), or closes it when it is open.</summary>
    public static void Toggle(FrameworkElement? anchor)
    {
        // A click on the button first takes the focus away, which closes the panel: that click must not reopen it.
        if (anchor is not null && DateTime.UtcNow - s_closedAt < TimeSpan.FromMilliseconds(300)) return;
        if (s_instance is { IsVisible: true } open)
        {
            open.CloseCenter();
            return;
        }
        s_instance = new ControlCenterWindow(anchor);
        s_instance.Show();
        s_instance.Activate();
    }

    private ControlCenterWindow(FrameworkElement? anchor)
    {
        _anchor = anchor;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = L.T("Control center");

        var layout = new StackPanel { Width = PanelWidth };
        layout.Children.Add(TopRow());
        AddIfAny(layout, DisplayTile());
        layout.Children.Add(SoundTile());
        AddIfAny(layout, PowerTile());
        AddIfAny(layout, MediaTile());
        layout.Children.Add(ShortcutRow());

        _frame = new Border
        {
            CornerRadius = new CornerRadius(18),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 10, 10, 4),
            Margin = new Thickness(16),
            Child = layout,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 28, ShadowDepth = 5, Opacity = 0.38 },
            RenderTransformOrigin = new Point(0.5, 0),
            RenderTransform = new ScaleTransform(1, 1),
        };
        _frame.SetResourceReference(Border.BackgroundProperty, "PopupBrush");
        _frame.SetResourceReference(Border.BorderBrushProperty, "PopupBorderBrush");
        TextScale.Apply(_frame);
        Content = _frame;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            WindowEffects.MakeToolWindow(hwnd);
            WindowEffects.SetDarkMode(hwnd, ThemeManager.IsDark);
        };
        Loaded += (_, _) =>
        {
            PlaceOnScreen();
            NativeMethods.SetForegroundWindow(new WindowInteropHelper(this).Handle);
            Focus();
            RenderAll();
            PlayOpen();
        };
        Deactivated += (_, _) => CloseCenter();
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

    // ------------------------------------------------------------------ Placement and motion

    private void PlaceOnScreen()
    {
        double scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        if (_anchor is { IsVisible: true } anchor && PresentationSource.FromVisual(anchor) is not null)
        {
            var topLeft = anchor.PointToScreen(new Point(0, 0));
            var bottomRight = anchor.PointToScreen(new Point(anchor.ActualWidth, anchor.ActualHeight));
            int cx = (int)((topLeft.X + bottomRight.X) / 2), cy = (int)((topLeft.Y + bottomRight.Y) / 2);
            var monitor = MonitorHelper.GetAll().FirstOrDefault(m => cx >= m.Bounds.Left && cx < m.Bounds.Right && cy >= m.Bounds.Top && cy < m.Bounds.Bottom)
                ?? MonitorHelper.GetPreferred(AppServices.Config.MonitorDevice);
            var work = monitor.WorkArea;
            double right = bottomRight.X / scale + _frame.Margin.Right;
            double left = Math.Clamp(right - ActualWidth, work.Left / scale, work.Right / scale - ActualWidth);
            bool below = (topLeft.Y + bottomRight.Y) / 2 < work.Top + work.Height / 2;
            double top = below ? bottomRight.Y / scale - _frame.Margin.Top + 6 : topLeft.Y / scale - ActualHeight + _frame.Margin.Bottom - 6;
            Left = left;
            Top = Math.Clamp(top, work.Top / scale, work.Bottom / scale - ActualHeight);
            if (!below) _frame.RenderTransformOrigin = new Point(0.5, 1);
            return;
        }
        var preferred = MonitorHelper.GetPreferred(AppServices.Config.MonitorDevice);
        var area = preferred.WorkArea;
        // Without a button to hang from it opens where a Mac's does: the top right corner.
        Left = area.Right / scale - ActualWidth;
        Top = area.Top / scale;
    }

    private void PlayOpen()
    {
        if (Motion.IsReduced)
            return;
        var scale = (ScaleTransform)_frame.RenderTransform;
        var spring = new ElasticEase { Oscillations = 1, Springiness = 7, EasingMode = EasingMode.EaseOut };
        var grow = new DoubleAnimation(0.92, 1, TimeSpan.FromMilliseconds(380)) { EasingFunction = spring };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        _frame.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
    }

    private void CloseCenter()
    {
        if (_closing) return;
        _closing = true;
        s_closedAt = DateTime.UtcNow;
        if (Motion.IsReduced)
        {
            Close();
            return;
        }
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(110));
        fade.Completed += (_, _) => Close();
        _frame.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>Closes the panel, then runs <paramref name="action"/> (for shortcuts that open something else).</summary>
    private void CloseThen(Action action)
    {
        CloseCenter();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, action);
    }

    // ------------------------------------------------------------------ Building blocks

    private static Border Tile(UIElement child, Thickness? margin = null)
    {
        var tile = new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(10),
            Margin = margin ?? new Thickness(0, 0, 0, 8),
            Child = child,
        };
        tile.SetResourceReference(Border.BackgroundProperty, "SubtleFillBrush");
        return tile;
    }

    private static void Clickable(FrameworkElement element, Action onClick)
    {
        element.Cursor = Cursors.Hand;
        element.MouseEnter += (_, _) => element.Opacity = 0.85;
        element.MouseLeave += (_, _) => element.Opacity = 1;
        element.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onClick();
        };
    }

    /// <summary>A round icon that lights up in the accent colour when its setting is on.</summary>
    private static void Light(Border disc, TextBlock glyph, bool? on)
    {
        if (on == true)
        {
            disc.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "OnAccentBrush");
        }
        else
        {
            disc.SetResourceReference(Border.BackgroundProperty, "SubtleFillBrush");
            glyph.SetResourceReference(TextBlock.ForegroundProperty, on is null ? "TextTertiaryBrush" : "TextPrimaryBrush");
        }
    }

    private static string Describe(bool? state) => state switch
    {
        true => L.T("On"),
        false => L.T("Off"),
        null => L.T("Not available"),
    };

    /// <summary>A toggle row: icon disc, name and state. The disc and text change on every render.</summary>
    private FrameworkElement ToggleRow(string glyph, string name, Func<bool?> state, Func<string?>? detail, Action onClick)
    {
        var (disc, icon) = WidgetUi.IconDisc(glyph, "TextPrimaryBrush", 32);
        var title = WidgetUi.Text("TitleText", name, 12.5);
        var caption = WidgetUi.Text("CaptionText");
        caption.TextTrimming = TextTrimming.CharacterEllipsis;
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2), Background = Brushes.Transparent };
        DockPanel.SetDock(disc, System.Windows.Controls.Dock.Left);
        row.Children.Add(disc);
        row.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 0, 0), Children = { title, caption } });
        Clickable(row, onClick);
        _renders.Add(() =>
        {
            bool? on = state();
            Light(disc, icon, on);
            caption.Text = detail?.Invoke() ?? Describe(on);
        });
        return row;
    }

    private static Slider NewSlider() => new()
    {
        Minimum = 0,
        Maximum = 100,
        Height = 22,
        IsMoveToPointEnabled = true,
        SmallChange = 2,
        LargeChange = 10,
        VerticalAlignment = VerticalAlignment.Center,
    };

    // ------------------------------------------------------------------ Tiles

    /// <summary>Connectivity on the left (Wi-Fi, Bluetooth), Do Not Disturb and the microphone on the right.</summary>
    private UIElement TopRow()
    {
        var radios = AppServices.Radios;
        _ = radios.EnsureStartedAsync();
        Watch(a => radios.Changed += a, a => radios.Changed -= a);

        var connectivity = new StackPanel
        {
            Children =
            {
                ToggleRow("", "Wi-Fi", () => radios.WiFi, null, () => ToggleRadio(RadioKind.WiFi)),
                ToggleRow("", "Bluetooth", () => radios.Bluetooth, null, () => ToggleRadio(RadioKind.Bluetooth)),
                ToggleRow("", L.T("Airplane mode"), () => false, () => L.T("Settings"),
                    () => CloseThen(() => NetworkStatusIconView.OpenSettings("ms-settings:network-airplanemode"))),
            },
        };

        var center = AppServices.NotificationCenter;
        center.EnsureStarted();
        Watch(a => center.Changed += a, a => center.Changed -= a);
        var mic = AppServices.Microphone;
        mic.EnsureStarted();
        Watch(a => mic.Changed += a, a => mic.Changed -= a);

        // Windows lets no app switch Do Not Disturb, so the tile shows it and opens the notification center.
        var dnd = ToggleRow("", L.T("Do not disturb"), () => center.DoNotDisturb, null,
            () => CloseThen(() => AppServices.Shell.ShowNotificationCenter()));
        var micRow = ToggleRow("", L.T("Microphone"), () => mic.DefaultDevice is null ? null : !mic.IsMuted,
            () => mic.DefaultDevice is null ? L.T("Not available") : mic.IsMuted ? L.T("Muted") : L.T("On"),
            () =>
            {
                mic.ToggleMute();
                RenderAll();
            });

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var left = Tile(connectivity, new Thickness(0, 0, 4, 8));
        var right = new StackPanel
        {
            Margin = new Thickness(4, 0, 0, 0),
            Children = { Tile(dnd, new Thickness(0, 0, 0, 8)), Tile(micRow, new Thickness(0, 0, 0, 8)) },
        };
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    private async void ToggleRadio(RadioKind kind)
    {
        if (await AppServices.Radios.ToggleAsync(kind)) return;
        CloseThen(() => NetworkStatusIconView.OpenSettings(kind == RadioKind.WiFi ? "ms-settings:network-wifi" : "ms-settings:bluetooth"));
    }

    /// <summary>Screen brightness; left out on screens whose brightness can't be set.</summary>
    private UIElement? DisplayTile()
    {
        var brightness = AppServices.Brightness;
        brightness.EnsureStarted();
        _ = brightness.RefreshAsync();
        Watch(a => brightness.Changed += a, a => brightness.Changed -= a);

        var slider = NewSlider();
        bool updating = false;
        slider.ValueChanged += (_, e) =>
        {
            if (!updating) _ = brightness.SetAsync((int)Math.Round(e.NewValue));
        };
        var sun = WidgetUi.Glyph("", 16, "AccentYellowBrush");
        sun.Margin = new Thickness(2, 0, 10, 0);
        var row = new DockPanel();
        DockPanel.SetDock(sun, System.Windows.Controls.Dock.Left);
        row.Children.Add(sun);
        row.Children.Add(slider);
        var tile = Tile(new StackPanel { Children = { WidgetUi.Text("TitleText", L.T("Brightness"), 12.5), row } });
        _renders.Add(() =>
        {
            tile.Visibility = brightness.Level is null ? Visibility.Collapsed : Visibility.Visible;
            sun.Text = brightness.NightLight ? "" : "";
            if (brightness.Level is not { } level || slider.IsMouseCaptureWithin) return;
            updating = true;
            slider.Value = level;
            updating = false;
        });
        return tile;
    }

    /// <summary>Volume, mute on the speaker icon, and the output device (click it for the next one).</summary>
    private UIElement SoundTile()
    {
        var audio = AppServices.Audio;
        EventHandler changed = (_, _) => Dispatcher.BeginInvoke(RenderAll);
        audio.VolumeChanged += changed;
        audio.DevicesChanged += changed;
        _unsubscribe.Add(() =>
        {
            audio.VolumeChanged -= changed;
            audio.DevicesChanged -= changed;
        });

        var slider = NewSlider();
        bool updating = false;
        slider.ValueChanged += (_, e) =>
        {
            if (!updating) audio.Volume = (float)(e.NewValue / 100.0);
        };
        var speaker = WidgetUi.Glyph("", 16);
        speaker.Margin = new Thickness(2, 0, 10, 0);
        speaker.ToolTip = L.T("Click to turn on or off");
        Clickable(speaker, () =>
        {
            audio.ToggleMute();
            RenderAll();
        });
        var value = WidgetUi.Text("CaptionText");
        value.MinWidth = 34;
        value.TextAlignment = TextAlignment.Right;
        value.VerticalAlignment = VerticalAlignment.Center;
        var row = new DockPanel();
        DockPanel.SetDock(speaker, System.Windows.Controls.Dock.Left);
        DockPanel.SetDock(value, System.Windows.Controls.Dock.Right);
        row.Children.Add(speaker);
        row.Children.Add(value);
        row.Children.Add(slider);

        var device = WidgetUi.Text("CaptionText");
        device.TextTrimming = TextTrimming.CharacterEllipsis;
        var deviceRow = new DockPanel { Margin = new Thickness(0, 4, 0, 0), Background = Brushes.Transparent };
        var swap = WidgetUi.Glyph("", 11, "TextSecondaryBrush");
        swap.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(swap, System.Windows.Controls.Dock.Right);
        deviceRow.Children.Add(swap);
        deviceRow.Children.Add(device);
        Clickable(deviceRow, () =>
        {
            audio.CycleNextDevice();
            RenderAll();
        });

        _renders.Add(() =>
        {
            bool muted = audio.IsMuted;
            int percent = (int)Math.Round(audio.Volume * 100);
            speaker.Text = muted || percent == 0 ? "" : percent < 34 ? "" : percent < 67 ? "" : "";
            value.Text = muted ? L.T("Muted") : $"{percent.ToString(CultureInfo.CurrentCulture)}%";
            var outputs = audio.Devices.Count;
            device.Text = $"{L.T("Output device")}: {audio.DefaultDevice?.Name ?? L.T("Not available")}";
            swap.Visibility = outputs > 1 ? Visibility.Visible : Visibility.Collapsed;
            deviceRow.IsEnabled = outputs > 1;
            if (slider.IsMouseCaptureWithin) return;
            updating = true;
            slider.Value = percent;
            updating = false;
        });
        return Tile(new StackPanel { Children = { WidgetUi.Text("TitleText", L.T("Sound"), 12.5), row, deviceRow } });
    }

    /// <summary>The Windows power mode as three buttons, with the battery under them on laptops.</summary>
    private UIElement? PowerTile()
    {
        var power = AppServices.PowerMode;
        power.EnsureStarted();
        power.Refresh();
        Watch(a => power.Changed += a, a => power.Changed -= a);
        if (!power.Supported && !power.HasBattery) return null;

        var buttons = new UniformGridLike();
        foreach (var mode in new[] { PowerMode.BestEfficiency, PowerMode.Balanced, PowerMode.BestPerformance })
        {
            var label = WidgetUi.Text("CaptionText", mode switch
            {
                PowerMode.BestEfficiency => L.T("Efficiency"),
                PowerMode.BestPerformance => L.T("Performance"),
                _ => L.T("Balanced"),
            });
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var button = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(4, 6, 4, 6), Margin = new Thickness(2), Child = label };
            button.ToolTip = L.T(PowerModeOverlays.EnglishName(mode));
            Clickable(button, () =>
            {
                power.TrySet(mode);
                RenderAll();
            });
            buttons.Add(button);
            _renders.Add(() =>
            {
                bool chosen = power.Mode == mode;
                if (chosen) button.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
                else button.Background = Brushes.Transparent;
                label.SetResourceReference(TextBlock.ForegroundProperty, chosen ? "OnAccentBrush" : "TextPrimaryBrush");
                button.IsEnabled = power.Supported;
            });
        }

        var battery = WidgetUi.Text("CaptionText");
        battery.Margin = new Thickness(2, 6, 0, 0);
        _renders.Add(() =>
        {
            buttons.Panel.Visibility = power.Supported ? Visibility.Visible : Visibility.Collapsed;
            battery.Visibility = power.HasBattery && power.BatteryPercent is not null ? Visibility.Visible : Visibility.Collapsed;
            if (power.BatteryPercent is not { } percent) return;
            string state = power.OnBattery ? L.T("On battery") : L.T("Plugged in");
            battery.Text = $"{L.T("Battery")}: {percent.ToString(CultureInfo.CurrentCulture)}% · {state}"
                + (power.BatterySaver ? $" · {L.T("Battery saver on")}" : "");
        });
        return Tile(new StackPanel { Children = { WidgetUi.Text("TitleText", L.T("Power mode"), 12.5), buttons.Panel, battery } });
    }

    /// <summary>What is playing, with previous, play or pause, and next. Hidden when nothing plays.</summary>
    private UIElement? MediaTile()
    {
        var media = AppServices.Media;
        _ = media.EnsureStartedAsync();
        Watch(a => media.Changed += a, a => media.Changed -= a);

        var art = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(8), ClipToBounds = true };
        art.SetResourceReference(Border.BackgroundProperty, "SubtleFillBrush");
        var title = WidgetUi.Text("TitleText", "", 12.5);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var artist = WidgetUi.Text("CaptionText");
        artist.TextTrimming = TextTrimming.CharacterEllipsis;
        var previous = WidgetUi.IconButton("", L.T("Previous"), 28, 12);
        var play = WidgetUi.IconButton("", L.T("Play"), 30, 14);
        var next = WidgetUi.IconButton("", L.T("Next"), 28, 12);
        previous.Click += (_, _) => _ = media.PreviousAsync();
        play.Click += (_, _) => _ = media.PlayPauseAsync();
        next.Click += (_, _) => _ = media.NextAsync();
        var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { previous, play, next } };

        var row = new DockPanel();
        DockPanel.SetDock(art, System.Windows.Controls.Dock.Left);
        DockPanel.SetDock(controls, System.Windows.Controls.Dock.Right);
        row.Children.Add(art);
        row.Children.Add(controls);
        row.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0), Children = { title, artist } });
        var tile = Tile(row);

        _renders.Add(() =>
        {
            var state = media.Current;
            tile.Visibility = state.HasSession ? Visibility.Visible : Visibility.Collapsed;
            if (!state.HasSession) return;
            title.Text = string.IsNullOrWhiteSpace(state.Title) ? state.SourceApp : state.Title;
            artist.Text = string.IsNullOrWhiteSpace(state.Artist) ? state.SourceApp : state.Artist;
            art.Child = state.Thumbnail is { } thumbnail
                ? new Image { Source = thumbnail, Stretch = Stretch.UniformToFill }
                : WidgetUi.Glyph("", 16, "TextSecondaryBrush");
            play.Content = state.IsPlaying ? "" : "";
            play.ToolTip = state.IsPlaying ? L.T("Pause") : L.T("Play");
            previous.IsEnabled = state.CanPrevious;
            next.IsEnabled = state.CanNext;
            play.IsEnabled = state.CanPlayPause;
        });
        return tile;
    }

    /// <summary>Screenshot, lock, desktop widgets and settings.</summary>
    private UIElement ShortcutRow()
    {
        var row = new UniformGridLike(columns: 4);
        void Add(string glyph, string tip, Action action)
        {
            var (disc, _) = WidgetUi.IconDisc(glyph, "TextPrimaryBrush", 38);
            disc.ToolTip = tip;
            disc.HorizontalAlignment = HorizontalAlignment.Center;
            disc.Margin = new Thickness(0, 0, 0, 6);
            Clickable(disc, () => CloseThen(action));
            row.Add(disc);
        }
        Add("", L.T("Screenshot"), () => LauncherWindow.Open("ms-screenclip:"));
        Add("", L.T("Lock the computer"), () => LockWorkStation());
        Add("", L.T("Show desktop widgets"), DesktopWidgets.ToggleRaised);
        Add("", L.T("Settings"), () => App.Instance.ShowSettings());
        return row.Panel;
    }

    /// <summary>Equal columns in a Grid, filled left to right.</summary>
    private sealed class UniformGridLike
    {
        private readonly int _columns;

        public UniformGridLike(int columns = 3)
        {
            _columns = columns;
            for (int i = 0; i < columns; i++) Panel.ColumnDefinitions.Add(new ColumnDefinition());
        }

        public Grid Panel { get; } = new();

        public void Add(UIElement element)
        {
            int index = Panel.Children.Count;
            if (index >= _columns) return;
            Grid.SetColumn(element, index);
            Panel.Children.Add(element);
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();
}
