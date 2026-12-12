using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Services;
using CustomDock.Widgets;
using Windows.Devices.Radios;

namespace CustomDock.Dock;

public sealed partial class ControlCenterWindow
{
    // ------------------------------------------------------------------ Building blocks

    private static Border Tile(UIElement child, Thickness? margin = null)
    {
        var tile = new Border
        {
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(10),
            Margin = margin ?? new Thickness(0, 0, 0, 8),
            Child = child,
        };
        tile.SetResourceReference(Border.BackgroundProperty, "SubtleFillBrush");
        return tile;
    }

    /// <summary>A click target that dips when pressed and springs back, like a drop of water.</summary>
    private static void Clickable(FrameworkElement element, Action onClick)
    {
        element.Cursor = Cursors.Hand;
        var scale = new ScaleTransform(1, 1);
        element.RenderTransform = scale;
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        void Spring(double to, bool bounce)
        {
            if (Motion.IsReduced) return;
            IEasingFunction ease = bounce
                ? new ElasticEase { Oscillations = 2, Springiness = 5, EasingMode = EasingMode.EaseOut }
                : new QuadraticEase { EasingMode = EasingMode.EaseOut };
            var animation = new DoubleAnimation(to, TimeSpan.FromMilliseconds(bounce ? 520 : 90)) { EasingFunction = ease };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
        }
        element.MouseEnter += (_, _) => element.Opacity = 0.88;
        element.MouseLeave += (_, _) =>
        {
            element.Opacity = 1;
            Spring(1, bounce: true);
        };
        element.PreviewMouseLeftButtonDown += (_, _) => Spring(0.93, bounce: false);
        element.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Spring(1, bounce: true);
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
        title.TextTrimming = TextTrimming.CharacterEllipsis;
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

    /// <summary>
    /// A section that opens below its header with a spring (the chevron turns). <paramref name="fill"/> runs each time
    /// it opens, so lists such as the apps playing sound are fresh.
    /// </summary>
    private static (FrameworkElement Header, FrameworkElement Body) Collapsible(FrameworkElement headerContent, Action<StackPanel> fill)
    {
        var chevron = WidgetUi.Glyph("\uE70D", 10, "TextSecondaryBrush");
        var turn = new RotateTransform(0);
        chevron.RenderTransform = turn;
        chevron.RenderTransformOrigin = new Point(0.5, 0.5);
        chevron.Margin = new Thickness(8, 0, 2, 0);
        chevron.VerticalAlignment = VerticalAlignment.Center;
        var header = new DockPanel { Background = Brushes.Transparent, Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(chevron, System.Windows.Controls.Dock.Right);
        header.Children.Add(chevron);
        header.Children.Add(headerContent);

        var list = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        var body = new Border { Child = list, ClipToBounds = true, Visibility = Visibility.Collapsed };
        bool open = false;
        Clickable(header, () =>
        {
            open = !open;
            var duration = TimeSpan.FromMilliseconds(Motion.IsReduced ? 1 : 320);
            turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(open ? 180 : 0, duration) { EasingFunction = new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut } });
            if (open)
            {
                list.Children.Clear();
                fill(list);
                body.Visibility = Visibility.Visible;
                list.Measure(new Size(PanelWidth - 40, double.PositiveInfinity));
                var grow = new DoubleAnimation(0, list.DesiredSize.Height, duration)
                {
                    EasingFunction = new ElasticEase { Oscillations = 1, Springiness = 8, EasingMode = EasingMode.EaseOut },
                };
                grow.Completed += (_, _) =>
                {
                    body.BeginAnimation(HeightProperty, null);
                    body.Height = double.NaN;
                };
                body.BeginAnimation(HeightProperty, grow);
            }
            else
            {
                var shrink = new DoubleAnimation(body.ActualHeight, 0, TimeSpan.FromMilliseconds(Motion.IsReduced ? 1 : 180));
                shrink.Completed += (_, _) =>
                {
                    body.BeginAnimation(HeightProperty, null);
                    body.Visibility = Visibility.Collapsed;
                };
                body.BeginAnimation(HeightProperty, shrink);
            }
        });
        return (header, body);
    }

    // ------------------------------------------------------------------ Tiles

    /// <summary>Wi-Fi, Bluetooth and airplane mode on the left; Do Not Disturb, stage manager and dark mode on the right.</summary>
    private UIElement TopRow()
    {
        var radios = AppServices.Radios;
        _ = radios.EnsureStartedAsync();
        Watch(a => radios.Changed += a, a => radios.Changed -= a);
        var center = AppServices.NotificationCenter;
        center.EnsureStarted();
        Watch(a => center.Changed += a, a => center.Changed -= a);
        Watch(a => ThemeManager.ThemeChanged += a, a => ThemeManager.ThemeChanged -= a);
        Watch(a => FocusSounds.Changed += a, a => FocusSounds.Changed -= a);
        FrameworkElement? soundRow = null;
        soundRow = ToggleRow(FocusSounds.ButtonGlyph, L.T("Focus sound"), () => FocusSounds.Playing != FocusSound.None,
            () => FocusSounds.Playing is var playing and not FocusSound.None ? FocusSounds.Name(playing) : null,
            () => FocusSoundPicker.Show(soundRow));
        System.ComponentModel.PropertyChangedEventHandler onConfig = (_, e) =>
        {
            if (e.PropertyName is nameof(AppConfig.StageManager) or nameof(AppConfig.Theme)) Dispatcher.BeginInvoke(RenderAll);
        };
        AppServices.Config.PropertyChanged += onConfig;
        _unsubscribe.Add(() => AppServices.Config.PropertyChanged -= onConfig);

        var connectivity = new StackPanel
        {
            Children =
            {
                ToggleRow("\uE701", "Wi-Fi", () => radios.WiFi, () => radios.WiFi == true ? WifiName() ?? L.T("On") : null,
                    () => ToggleRadio(RadioKind.WiFi)),
                ToggleRow("\uE702", "Bluetooth", () => radios.Bluetooth, null, () => ToggleRadio(RadioKind.Bluetooth)),
                ToggleRow("\uE709", L.T("Airplane mode"), () => false, () => L.T("Settings"),
                    () => CloseThen(() => NetworkStatusIconView.OpenSettings("ms-settings:network-airplanemode"))),
            },
        };

        // Windows lets no app switch Do Not Disturb, so the row shows it and opens the notification center.
        var modes = new StackPanel
        {
            Children =
            {
                ToggleRow("\uE708", L.T("Do not disturb"), () => center.DoNotDisturb, null,
                    () => CloseThen(() => AppServices.Shell.ShowNotificationCenter())),
                ToggleRow("\uE71C", L.T("Focus"), () => FocusMode.Active, () => FocusMode.Until is { } until ? L.T("Until {0}", until.ToString("t")) : null,
                    FocusMode.Toggle),
                soundRow,
                ToggleRow("\uE737", L.T("Stage manager"), () => AppServices.Config.StageManager, null,
                    () => AppServices.Config.StageManager = !AppServices.Config.StageManager),
                ToggleRow("\uE793", L.T("Dark mode"), () => ThemeManager.IsDark, null, ToggleDarkMode),
            },
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var left = Tile(connectivity, new Thickness(0, 0, 4, 8));
        var right = Tile(modes, new Thickness(4, 0, 0, 8));
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    /// <summary>The Wi-Fi network's name, when Windows tells it (it may need location access on newer builds).</summary>
    private static string? WifiName()
    {
        try
        {
            var profile = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
            return profile is { IsWlanConnectionProfile: true } && !string.IsNullOrWhiteSpace(profile.ProfileName) ? profile.ProfileName : null;
        }
        catch
        {
            return null;
        }
    }

    private async void ToggleRadio(RadioKind kind)
    {
        if (await AppServices.Radios.ToggleAsync(kind)) return;
        CloseThen(() => NetworkStatusIconView.OpenSettings(kind == RadioKind.WiFi ? "ms-settings:network-wifi" : "ms-settings:bluetooth"));
    }

    /// <summary>Switches Windows (apps and taskbar) between dark and light, and DockHub with it.</summary>
    private static void ToggleDarkMode() => SetDarkMode(!ThemeManager.IsDark);

    /// <summary>Dark or light for Windows and DockHub (the control center's switch and automations).</summary>
    public static void SetDarkMode(bool dark)
    {
        WindowsTheme.SetDark(dark);
        var config = AppServices.Config;
        // "Same as Windows" follows by itself; a fixed or automatic choice is set to match.
        if (config.Theme != ThemePreference.System) config.Theme = dark ? ThemePreference.Dark : ThemePreference.Light;
        else ThemeManager.Apply(ThemePreference.System);
    }

    /// <summary>
    /// The Wi-Fi networks in range (join one, with its password if Windows doesn't know it) and the paired Bluetooth
    /// devices, each in a section that loads when it opens.
    /// </summary>
    private UIElement NetworksTile()
    {
        var wifiTitle = WidgetUi.Text("TitleText", L.T("Wi-Fi networks"), 12.5);
        var (wifiHeader, wifiBody) = Collapsible(wifiTitle, list => _ = FillNetworks(list));
        var btTitle = WidgetUi.Text("TitleText", L.T("Bluetooth devices"), 12.5);
        var (btHeader, btBody) = Collapsible(btTitle, list => _ = FillBluetooth(list));
        wifiHeader.Margin = new Thickness(0);
        return Tile(new StackPanel { Children = { wifiHeader, wifiBody, btHeader, btBody } });
    }

    private static TextBlock Note(string text)
    {
        var note = WidgetUi.Text("CaptionText", text);
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(2, 3, 0, 3);
        return note;
    }

    private async Task FillNetworks(StackPanel list)
    {
        list.Children.Add(Note(L.T("Looking for networks…")));
        var wifi = AppServices.WifiNetworks;
        var networks = await wifi.ScanAsync();
        list.Children.Clear();
        if (networks.Count == 0)
        {
            list.Children.Add(Note(wifi.Available ? L.T("No networks found.") : L.T("Windows didn't let DockHub see the networks.")));
        }
        foreach (var network in networks.Take(10))
            list.Children.Add(NetworkRow(list, network));
        list.Children.Add(WidgetUi.HoverRow(Note(L.T("More Wi-Fi settings")), () =>
            CloseThen(() => NetworkStatusIconView.OpenSettings("ms-settings:network-wifi"))));
    }

    private FrameworkElement NetworkRow(StackPanel list, WifiNetworksService.Network network)
    {
        string bars = network.Bars switch { <= 1 => "\uE872", 2 => "\uE873", 3 => "\uE874", _ => "\uE701" };
        var signal = WidgetUi.Glyph(bars, 13, network.Connected ? "AccentBrush" : "TextPrimaryBrush");
        signal.Width = 22;
        var name = WidgetUi.Text("CaptionText", network.Ssid);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        if (network.Connected) name.FontWeight = FontWeights.SemiBold;
        var state = WidgetUi.Text("CaptionText", network.Connected ? L.T("Connected") : network.Secured ? "\uE72E" : "");
        if (!network.Connected && network.Secured) state.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        state.Margin = new Thickness(8, 0, 2, 0);
        var line = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
        DockPanel.SetDock(signal, System.Windows.Controls.Dock.Left);
        DockPanel.SetDock(state, System.Windows.Controls.Dock.Right);
        line.Children.Add(signal);
        line.Children.Add(state);
        line.Children.Add(name);
        var holder = new StackPanel();
        holder.Children.Add(WidgetUi.HoverRow(line, () => _ = Join(holder, network, null)));
        return holder;
    }

    /// <summary>Joins (or for the connected one, leaves) a network; asks for the password under its row when needed.</summary>
    private async Task Join(StackPanel holder, WifiNetworksService.Network network, string? password)
    {
        var wifi = AppServices.WifiNetworks;
        while (holder.Children.Count > 1) holder.Children.RemoveAt(1);
        if (network.Connected)
        {
            await wifi.DisconnectAsync();
            RenderAll();
            return;
        }
        var status = Note(L.T("Connecting…"));
        holder.Children.Add(status);
        var result = await wifi.JoinAsync(network, password);
        holder.Children.Remove(status);
        switch (result)
        {
            case WifiNetworksService.JoinResult.Joined:
                holder.Children.Add(Note(L.T("Connected")));
                RenderAll();
                break;
            case WifiNetworksService.JoinResult.NeedsPassword:
            case WifiNetworksService.JoinResult.WrongPassword:
                if (result == WifiNetworksService.JoinResult.WrongPassword) holder.Children.Add(Note(L.T("Wrong password, try again.")));
                var box = new PasswordBox { Height = 28, Margin = new Thickness(22, 2, 6, 4), VerticalContentAlignment = VerticalAlignment.Center };
                var join = WidgetUi.IconButton("\uE72A", L.T("Connect"), 28, 12);
                var row = new DockPanel();
                DockPanel.SetDock(join, System.Windows.Controls.Dock.Right);
                row.Children.Add(join);
                row.Children.Add(box);
                void Submit()
                {
                    if (box.Password.Length > 0) _ = Join(holder, network, box.Password);
                }
                join.Click += (_, _) => Submit();
                box.KeyDown += (_, e) =>
                {
                    if (e.Key != Key.Enter) return;
                    e.Handled = true;
                    Submit();
                };
                holder.Children.Add(row);
                Activate();
                box.Focus();
                break;
            default:
                holder.Children.Add(Note(L.T("Couldn't connect.")));
                break;
        }
    }

    private async Task FillBluetooth(StackPanel list)
    {
        list.Children.Add(Note(L.T("Looking for devices…")));
        var devices = await AppServices.BluetoothDevices.PairedAsync();
        list.Children.Clear();
        if (devices.Count == 0) list.Children.Add(Note(L.T("No paired devices.")));
        foreach (var device in devices.Take(10))
        {
            var icon = WidgetUi.Glyph(GlyphFor(device.Name), 13, device.Connected ? "AccentBrush" : "TextSecondaryBrush");
            icon.Width = 22;
            var name = WidgetUi.Text("CaptionText", device.Name);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var state = WidgetUi.Text("CaptionText", device.Connected ? L.T("Connected") : L.T("Not connected"));
            state.Margin = new Thickness(8, 0, 2, 0);
            var line = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            DockPanel.SetDock(icon, System.Windows.Controls.Dock.Left);
            DockPanel.SetDock(state, System.Windows.Controls.Dock.Right);
            line.Children.Add(icon);
            line.Children.Add(state);
            line.Children.Add(name);
            // A connected headset becomes the sound output; anything else opens Bluetooth settings (Windows lets apps
            // connect a device only from there).
            var output = AppServices.Audio.Devices.FirstOrDefault(o => o.Name.Contains(device.Name, StringComparison.CurrentCultureIgnoreCase));
            list.Children.Add(WidgetUi.HoverRow(line, () =>
            {
                if (device.Connected && output is not null)
                {
                    AppServices.Audio.SetDefaultDevice(output.Id);
                    RenderAll();
                    return;
                }
                CloseThen(() => NetworkStatusIconView.OpenSettings("ms-settings:bluetooth"));
            }));
        }
        list.Children.Add(WidgetUi.HoverRow(Note(L.T("More Bluetooth settings")), () =>
            CloseThen(() => NetworkStatusIconView.OpenSettings("ms-settings:bluetooth"))));
    }

    private static string GlyphFor(string name)
    {
        string n = name.ToLowerInvariant();
        if (n.Contains("bud") || n.Contains("head") || n.Contains("pod") || n.Contains("ear") || n.Contains("wh-") || n.Contains("wf-")) return "\uE7F6";
        if (n.Contains("keyboard") || n.Contains("klavye")) return "\uE765";
        if (n.Contains("mouse") || n.Contains("mx ")) return "\uE962";
        if (n.Contains("controller") || n.Contains("xbox") || n.Contains("dualsense")) return "\uE7FC";
        if (n.Contains("speaker") || n.Contains("jbl") || n.Contains("boom")) return "\uE7F5";
        if (n.Contains("phone") || n.Contains("iphone") || n.Contains("galaxy")) return "\uE8EA";
        return "\uE702";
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
        var sun = WidgetUi.Glyph("\uE706", 16, "AccentYellowBrush");
        sun.Margin = new Thickness(2, 0, 10, 0);
        var value = WidgetUi.Text("CaptionText");
        value.MinWidth = 34;
        value.TextAlignment = TextAlignment.Right;
        value.VerticalAlignment = VerticalAlignment.Center;
        var row = new DockPanel();
        DockPanel.SetDock(sun, System.Windows.Controls.Dock.Left);
        DockPanel.SetDock(value, System.Windows.Controls.Dock.Right);
        row.Children.Add(sun);
        row.Children.Add(value);
        row.Children.Add(slider);
        var tile = Tile(new StackPanel { Children = { WidgetUi.Text("TitleText", L.T("Brightness"), 12.5), row } });
        tile.Visibility = Visibility.Collapsed;
        _renders.Add(() =>
        {
            tile.Visibility = brightness.Level is null ? Visibility.Collapsed : Visibility.Visible;
            sun.Text = brightness.NightLight ? "\uE708" : "\uE706";
            sun.ToolTip = brightness.NightLight ? L.T("Night light is on") : null;
            if (brightness.Level is not { } level) return;
            value.Text = $"{level.ToString(CultureInfo.CurrentCulture)}%";
            if (slider.IsMouseCaptureWithin) return;
            updating = true;
            slider.Value = level;
            updating = false;
        });
        return tile;
    }

    /// <summary>Volume and mute, the microphone, the output device to choose from, and every app's own volume.</summary>
    private UIElement SoundTile()
    {
        var audio = AppServices.Audio;
        var mic = AppServices.Microphone;
        mic.EnsureStarted();
        Watch(a => mic.Changed += a, a => mic.Changed -= a);
        EventHandler changed = (_, _) => Dispatcher.BeginInvoke(RenderAll);
        audio.VolumeChanged += changed;
        audio.DevicesChanged += changed;
        _unsubscribe.Add(() =>
        {
            audio.VolumeChanged -= changed;
            audio.DevicesChanged -= changed;
        });

        // Title row: "Sound" and the microphone switch.
        var (micDisc, micGlyph) = WidgetUi.IconDisc("\uE720", "TextPrimaryBrush", 26);
        Clickable(micDisc, () =>
        {
            mic.ToggleMute();
            RenderAll();
        });
        var titleRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(micDisc, System.Windows.Controls.Dock.Right);
        titleRow.Children.Add(micDisc);
        var soundTitle = WidgetUi.Text("TitleText", L.T("Sound"), 12.5);
        soundTitle.VerticalAlignment = VerticalAlignment.Center;
        titleRow.Children.Add(soundTitle);

        var slider = NewSlider();
        bool updating = false;
        slider.ValueChanged += (_, e) =>
        {
            if (!updating) audio.Volume = (float)(e.NewValue / 100.0);
        };
        var speaker = WidgetUi.Glyph("\uE767", 16);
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

        // The output device: its name, opening to the list of devices to choose from.
        var device = WidgetUi.Text("CaptionText");
        device.TextTrimming = TextTrimming.CharacterEllipsis;
        var (outputsHeader, outputsBody) = Collapsible(device, list =>
        {
            foreach (var output in audio.Devices)
            {
                var check = WidgetUi.Glyph(output.IsDefault ? "\uE73E" : "", 11, "AccentBrush");
                check.Width = 18;
                var name = WidgetUi.Text("CaptionText", output.Name);
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                var line = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                DockPanel.SetDock(check, System.Windows.Controls.Dock.Left);
                line.Children.Add(check);
                line.Children.Add(name);
                string id = output.Id;
                list.Children.Add(WidgetUi.HoverRow(line, () =>
                {
                    audio.SetDefaultDevice(id);
                    RenderAll();
                }));
            }
        });

        // Every app's volume, read fresh each time the list opens.
        var appsTitle = WidgetUi.Text("CaptionText", L.T("App volume"));
        var (appsHeader, appsBody) = Collapsible(appsTitle, list =>
        {
            var sessions = audio.GetAudioSessions().Where(s => !s.IsSystemSounds).OrderByDescending(s => s.IsActive).ToList();
            if (sessions.Count == 0)
            {
                list.Children.Add(WidgetUi.Text("CaptionText", L.T("No app is playing sound.")));
                return;
            }
            foreach (var session in sessions.Take(8))
                list.Children.Add(SessionRow(audio, session));
        });

        _renders.Add(() =>
        {
            bool muted = audio.IsMuted;
            int percent = (int)Math.Round(audio.Volume * 100);
            speaker.Text = muted || percent == 0 ? "\uE74F" : percent < 34 ? "\uE993" : percent < 67 ? "\uE994" : "\uE995";
            value.Text = muted ? L.T("Muted") : $"{percent.ToString(CultureInfo.CurrentCulture)}%";
            device.Text = $"{L.T("Output device")}: {audio.DefaultDevice?.Name ?? L.T("Not available")}";
            bool micOn = mic.DefaultDevice is not null && !mic.IsMuted;
            Light(micDisc, micGlyph, mic.DefaultDevice is null ? null : micOn);
            micGlyph.Text = micOn || mic.DefaultDevice is null ? "\uE720" : "\uF781";
            micDisc.ToolTip = $"{L.T("Microphone")}: {(mic.DefaultDevice is null ? L.T("Not available") : mic.IsMuted ? L.T("Muted") : L.T("On"))}";
            if (slider.IsMouseCaptureWithin) return;
            updating = true;
            slider.Value = percent;
            updating = false;
        });
        return Tile(new StackPanel { Children = { titleRow, row, outputsHeader, outputsBody, appsHeader, appsBody } });
    }

    /// <summary>One app in the volume list: its name, mute on the icon, and a slider.</summary>
    private static FrameworkElement SessionRow(AudioService audio, AudioService.AudioSessionInfo session)
    {
        string name = string.IsNullOrWhiteSpace(session.DisplayName) ? session.ProcessName : session.DisplayName;
        var icon = WidgetUi.Glyph(session.IsMuted ? "\uE74F" : "\uE767", 12, session.IsActive ? "TextPrimaryBrush" : "TextTertiaryBrush");
        icon.Width = 20;
        bool muted = session.IsMuted;
        Clickable(icon, () =>
        {
            muted = !muted;
            audio.SetSessionMute(session, muted);
            icon.Text = muted ? "\uE74F" : "\uE767";
        });
        var label = WidgetUi.Text("CaptionText", name);
        label.Width = 96;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.ToolTip = name;
        var slider = NewSlider();
        slider.Value = Math.Round(session.Volume * 100);
        slider.ValueChanged += (_, e) => audio.SetSessionVolume(session, (float)(e.NewValue / 100.0));
        var line = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
        DockPanel.SetDock(icon, System.Windows.Controls.Dock.Left);
        DockPanel.SetDock(label, System.Windows.Controls.Dock.Left);
        line.Children.Add(icon);
        line.Children.Add(label);
        line.Children.Add(slider);
        return line;
    }

    /// <summary>The Windows power mode as three buttons, with the battery under them on laptops.</summary>
    private UIElement? PowerTile()
    {
        var power = AppServices.PowerMode;
        power.EnsureStarted();
        power.Refresh();
        Watch(a => power.Changed += a, a => power.Changed -= a);
        if (!power.Supported && !power.HasBattery) return null;

        var buttons = new EqualColumns();
        foreach (var mode in new[] { PowerMode.BestEfficiency, PowerMode.Balanced, PowerMode.BestPerformance })
        {
            var label = WidgetUi.Text("CaptionText", mode switch
            {
                PowerMode.BestEfficiency => L.T("Efficiency"),
                PowerMode.BestPerformance => L.T("Performance"),
                _ => L.T("Balanced"),
            });
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var button = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(4, 7, 4, 7), Margin = new Thickness(2), Child = label };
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
        // The battery health report: capacity, cycles and the last 30 days of charge.
        var health = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 6, 0, 0), Cursor = Cursors.Hand };
        health.Children.Add(WidgetUi.Glyph("\uE83F", 12, "AccentBlueBrush"));
        var healthText = WidgetUi.Text("CaptionText", L.T("Battery health"));
        healthText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBlueBrush");
        healthText.Margin = new Thickness(6, 0, 0, 0);
        health.Children.Add(healthText);
        health.Visibility = power.HasBattery ? Visibility.Visible : Visibility.Collapsed;
        health.ToolTip = L.T("Capacity, charge cycles and the last 30 days of charge");
        Clickable(health, () => CloseThen(BatteryReportWindow.Open));
        return Tile(new StackPanel { Children = { WidgetUi.Text("TitleText", L.T("Power mode"), 12.5), buttons.Panel, battery, health } });
    }

    /// <summary>What is playing, with previous, play or pause, and next. Hidden when nothing plays.</summary>
    private UIElement? MediaTile()
    {
        var media = AppServices.Media;
        _ = media.EnsureStartedAsync();
        Watch(a => media.Changed += a, a => media.Changed -= a);

        var art = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(10), ClipToBounds = true };
        art.SetResourceReference(Border.BackgroundProperty, "SubtleFillBrush");
        var title = WidgetUi.Text("TitleText", "", 12.5);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var artist = WidgetUi.Text("CaptionText");
        artist.TextTrimming = TextTrimming.CharacterEllipsis;
        var previous = WidgetUi.IconButton("\uE892", L.T("Previous"), 28, 12);
        var play = WidgetUi.IconButton("\uE768", L.T("Play"), 32, 14);
        var next = WidgetUi.IconButton("\uE893", L.T("Next"), 28, 12);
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
        tile.Visibility = Visibility.Collapsed;

        _renders.Add(() =>
        {
            var state = media.Current;
            tile.Visibility = state.HasSession ? Visibility.Visible : Visibility.Collapsed;
            if (!state.HasSession) return;
            title.Text = string.IsNullOrWhiteSpace(state.Title) ? state.SourceApp : state.Title;
            artist.Text = string.IsNullOrWhiteSpace(state.Artist) ? state.SourceApp : state.Artist;
            art.Child = state.Thumbnail is { } thumbnail
                ? new Image { Source = thumbnail, Stretch = Stretch.UniformToFill }
                : WidgetUi.Glyph("\uE8D6", 16, "TextSecondaryBrush");
            play.Content = state.IsPlaying ? "\uE769" : "\uE768";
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
        var row = new EqualColumns(columns: 4);
        void Add(string glyph, string tip, Action action)
        {
            var (disc, _) = WidgetUi.IconDisc(glyph, "TextPrimaryBrush", 40);
            disc.ToolTip = tip;
            disc.HorizontalAlignment = HorizontalAlignment.Center;
            disc.Margin = new Thickness(0, 0, 0, 6);
            Clickable(disc, () => CloseThen(action));
            row.Add(disc);
        }
        Add("\uF7ED", L.T("Screenshot"), () => LauncherWindow.Open("ms-screenclip:"));
        Add("\uE72E", L.T("Lock the computer"), () => LockWorkStation());
        Add("\uE8A9", L.T("Show desktop widgets"), DesktopWidgets.ToggleRaised);
        Add("\uE713", L.T("Settings"), () => App.Instance.ShowSettings());
        return row.Panel;
    }

    /// <summary>Equal columns in a Grid, filled left to right.</summary>
    private sealed class EqualColumns
    {
        private readonly int _columns;

        public EqualColumns(int columns = 3)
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
