using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Native;

namespace CustomDock.Settings;

/// <summary>
/// First-run welcome tour, one step at a time and skippable: what happened to the taskbar, the mode, the dock's place,
/// the theme, widgets, the notch, and the launcher and window shortcuts. Every change shows on the dock (and in the
/// preview) right away; closing the window keeps what was chosen so far.
/// </summary>
public sealed class WelcomeWindow : GlassWindow
{
    private const int LastStep = 6;

    private readonly AppConfig _config = AppServices.Config;
    private readonly ContentControl _page = new();
    private readonly Button _back;
    private readonly Button _next;
    private readonly Button _skip;
    private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly Dictionary<string, string> _addedWidgets = new();
    private int _step;
    private TaskbarMode _chosenMode;

    public WelcomeWindow()
    {
        Title = "Welcome to DockHub";
        Width = 720;
        Height = 600;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        FontFamily = (FontFamily)FindResource("UiFont");
        FontSize = 13;
        _chosenMode = _config.TaskbarMode;

        _back = new Button { Content = "Back", MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
        _next = new Button { MinWidth = 110 };
        _next.SetResourceReference(StyleProperty, "AccentButton");
        _skip = new Button { Content = "Skip the tour", Margin = new Thickness(0, 0, 16, 0) };
        _skip.SetResourceReference(StyleProperty, "GhostButton");
        _back.Click += (_, _) => Go(_step - 1);
        _next.Click += (_, _) => { if (_step == LastStep) Finish(openGallery: false); else Go(_step + 1); };
        _skip.Click += (_, _) => Finish(openGallery: false);

        var footer = new DockPanel { Margin = new Thickness(32, 0, 32, 24), LastChildFill = false };
        DockPanel.SetDock(_dots, System.Windows.Controls.Dock.Left);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { _skip, _back, _next } };
        DockPanel.SetDock(buttons, System.Windows.Controls.Dock.Right);
        footer.Children.Add(_dots);
        footer.Children.Add(buttons);

        var root = new DockPanel();
        DockPanel.SetDock(footer, System.Windows.Controls.Dock.Bottom);
        root.Children.Add(footer);
        _page.Margin = new Thickness(32, 24, 32, 12);
        root.Children.Add(_page);
        Content = root;
        Closed += (_, _) => { _config.WelcomeShown = true; AppServices.ConfigService.SaveNow(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Right && Keyboard.FocusedElement is not TextBox && _step < LastStep) { Go(_step + 1); e.Handled = true; }
            else if (e.Key == Key.Left && Keyboard.FocusedElement is not TextBox && _step > 0) { Go(_step - 1); e.Handled = true; }
        };
        Go(0);
    }

    private void Go(int step)
    {
        _step = Math.Clamp(step, 0, LastStep);
        _page.Content = _step switch
        {
            0 => WelcomePage(),
            1 => ModePage(),
            2 => PlacePage(),
            3 => ThemePage(),
            4 => WidgetsPage(),
            5 => NotchPage(),
            _ => TipsPage(),
        };
        _back.Visibility = _step == 0 ? Visibility.Hidden : Visibility.Visible;
        _skip.Visibility = _step == LastStep ? Visibility.Collapsed : Visibility.Visible;
        _next.Content = L.T(_step switch { 0 => "Get started", LastStep => "Done", _ => "Next" });

        _dots.Children.Clear();
        for (int i = 0; i <= LastStep; i++)
        {
            var dot = new Border { Width = i == _step ? 18 : 7, Height = 7, CornerRadius = new CornerRadius(3.5), Margin = new Thickness(0, 0, 6, 0) };
            dot.SetResourceReference(Border.BackgroundProperty, i == _step ? "AccentBrush" : "SubtleFillBrush");
            _dots.Children.Add(dot);
        }
        if (_page.Content is FrameworkElement page) Motion.Appear(page, fromScale: 0.98, milliseconds: 200);
    }

    // ------------------------------------------------------------------ Pages

    private static TextBlock Heading(string text) => new()
    {
        Text = text, FontSize = 26, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
        FontFamily = (FontFamily)Application.Current.FindResource("DisplayFont"),
    };

    private static TextBlock Paragraph(string text, double top = 10)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0), LineHeight = 20, FontSize = 13.5 };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        return block;
    }

    private static TextBlock Label(string text, double top = 16) => new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 0) };

    /// <summary>The live preview of the dock on the wallpaper, as in Settings › Appearance.</summary>
    private MiniDockPreview Preview()
    {
        var preview = new MiniDockPreview { Height = 140, Margin = new Thickness(0, 14, 0, 0) };
        preview.Bind(_config);
        return preview;
    }

    private UIElement WelcomePage() => new StackPanel
    {
        Children =
        {
            new Image
            {
                Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/DockHub;component/Assets/DockHub.ico")),
                Width = 72, Height = 72, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 18),
            },
            Heading("Welcome to DockHub"),
            Paragraph("DockHub has taken the place of your Windows taskbar: Start, search, your apps, the tray and live widgets now live in one dock."),
            Paragraph("Your taskbar isn't gone. It comes back whenever DockHub closes, crashes or is uninstalled, and Settings › General has a button to bring it back at any time."),
            Paragraph("This short tour sets it up with you, step by step. Every change shows right away, and you can change everything later in Settings."),
        },
    };

    private UIElement ModePage()
    {
        var replace = Choice("Replace the taskbar", "Recommended. The dock takes over Start, running apps and the tray; the Windows taskbar hides.",
            "\uE7F4", _chosenMode == TaskbarMode.Replace, () => _chosenMode = TaskbarMode.Replace);
        var both = Choice("Keep both", "The dock sits above the Windows taskbar, which stays as it is.",
            "\uE8A9", _chosenMode == TaskbarMode.ShowBoth, () => _chosenMode = TaskbarMode.ShowBoth);
        return new StackPanel
        {
            Children =
            {
                Heading("How should DockHub work?"),
                Paragraph("Switching modes later restarts DockHub. The mode you pick is used when the tour ends.", 6),
                new UniformGrid { Columns = 2, Margin = new Thickness(0, 22, 0, 0), Children = { replace, both } },
            },
        };
    }

    private UIElement PlacePage()
    {
        var edges = new UniformGrid { Columns = 4, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (edge, name, glyph) in new[] { (DockEdge.Bottom, "Bottom", "\uE74B"), (DockEdge.Top, "Top", "\uE74A"), (DockEdge.Left, "Left", "\uE72B"), (DockEdge.Right, "Right", "\uE72A") })
        {
            var e = edge;
            edges.Children.Add(Choice(name, "", glyph, _config.Edge == edge, () => _config.Edge = e, compact: true));
        }

        var presets = new UniformGrid { Columns = 4, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var preset in LayoutPresets.All)
        {
            var p = preset;
            presets.Children.Add(Choice(preset.Name, "", "\uE771", false, () => LayoutPresets.Apply(p, AppServices.ConfigService), compact: true, group: "preset"));
        }

        return new StackPanel
        {
            Children =
            {
                Heading("Where should the dock be?"),
                Preview(),
                Label("Screen edge"),
                edges,
                Label("Start from a layout (optional)", 6),
                presets,
            },
        };
    }

    private UIElement ThemePage()
    {
        var themes = new UniformGrid { Columns = 3, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (theme, name, glyph) in new[] { (ThemePreference.Dark, "Dark", "\uE708"), (ThemePreference.Light, "Light", "\uE706"), (ThemePreference.Auto, "Auto", "\uE823") })
        {
            var t = theme;
            themes.Children.Add(Choice(name, "", glyph, _config.Theme == theme, () => _config.Theme = t, compact: true));
        }

        var liquid = Toggle("\uE91B", "Liquid Glass", "A bright rim, a clear sheen and a droplet of glass under the item you point at.",
            _config.LiquidGlass, on => _config.LiquidGlass = on);

        var swatches = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var color in new string?[] { null, "#0A84FF", "#3DDC97", "#FF8A5B", "#E0567F", "#8E6CEF", "#FFD60A" })
            swatches.Children.Add(Swatch(color, swatches));

        return new StackPanel
        {
            Children =
            {
                Heading("Pick a look"),
                Preview(),
                Label("Theme"),
                themes,
                Label("Accent color", 6),
                swatches,
                liquid,
                Paragraph("More looks made by others are in Settings › Appearance › Theme store.", 8),
            },
        };
    }

    /// <summary>A round color button; the first (null) follows the Windows accent color.</summary>
    private FrameworkElement Swatch(string? color, Panel siblings)
    {
        var parsed = ThemeColors.Parse(color);
        var dot = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(2) };
        if (parsed is { } c) dot.Background = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
        else
        {
            dot.SetResourceReference(Border.BackgroundProperty, "SubtleFillBrush");
            dot.Child = new TextBlock { Text = "A", FontSize = 11, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        }
        var button = new Button
        {
            Content = dot, Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand, Tag = color,
            ToolTip = color is null ? L.T("Windows accent color") : color,
            Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) },
        };
        void Mark()
        {
            foreach (var b in siblings.Children.OfType<Button>())
                if (b.Content is Border d)
                {
                    if ((string?)b.Tag == _config.ThemeAccent) d.SetResourceReference(Border.BorderBrushProperty, "TextPrimaryBrush");
                    else d.BorderBrush = Brushes.Transparent;
                }
        }
        button.Click += (_, _) => { _config.ThemeAccent = color; _config.ThemeName = null; Mark(); };
        button.Loaded += (_, _) => Mark();
        return button;
    }

    private static readonly (string Id, string Name, string Glyph)[] TourWidgets =
    {
        ("weather", "Weather", "\uE706"), ("media", "Now playing", "\uE8D6"), ("calendar", "Calendar", "\uE787"),
        ("todo", "To do", "\uE73A"), ("notes", "Sticky note", "\uE70B"), ("system", "CPU and memory", "\uE9D9"),
    };

    private UIElement WidgetsPage()
    {
        var grid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 12, 0, 0) };
        var existing = ItemDataStore.Flatten(_config.Items).Where(i => i.Kind == DockItemKind.Widget).Select(i => i.Widget).ToHashSet();
        foreach (var (id, name, glyph) in TourWidgets)
        {
            string widget = id;
            bool had = existing.Contains(id) && !_addedWidgets.ContainsKey(id);
            var row = Toggle(glyph, name, had ? L.T("Already on your dock") : "", had || _addedWidgets.ContainsKey(id), on =>
            {
                if (on)
                {
                    var item = DockItem.ForWidget(widget);
                    AppServices.ConfigService.AddItem(item);
                    _addedWidgets[widget] = item.Id;
                }
                else if (_addedWidgets.Remove(widget, out var itemId))
                {
                    AppServices.ConfigService.RemoveItem(itemId);
                }
            });
            row.IsEnabled = !had;
            row.Margin = new Thickness(0, 0, 10, 8);
            grid.Children.Add(row);
        }
        return new StackPanel
        {
            Children =
            {
                Heading("Add a few widgets"),
                Paragraph("They show live information right on the dock. Each one has its own settings (right-click it), and the widget gallery has many more.", 6),
                grid,
            },
        };
    }

    private UIElement NotchPage() => new StackPanel
    {
        Children =
        {
            Heading("The notch"),
            Paragraph("A small island at the top of the screen: the song that plays with its cover, lyrics and controls, timers, calls and other live activities.", 6),
            Toggle("\uE8D6", "Media notch", "Shows what's playing; point at it to open it.", _config.MediaNotch, on => _config.MediaNotch = on, top: 18),
            Toggle("\uEC4F", "Lyrics", "The words of the song in the open notch, in time with the music (from LRCLIB).", !_config.NotchLyricsOff, on => _config.NotchLyricsOff = !on),
            Toggle("\uE767", "Volume and brightness indicator", "Volume, brightness and a mixer for every app slide out of the right edge.", _config.VolumeIndicator, on => _config.VolumeIndicator = on),
        },
    };

    private UIElement TipsPage()
    {
        string Key(string action) => _config.GetHotkey(action)?.ToString() ?? L.T("not set");
        var gallery = new Button { Content = "Open the widget gallery", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 18, 0, 0) };
        gallery.Click += (_, _) => Finish(openGallery: true);
        return new StackPanel
        {
            Children =
            {
                Heading("A few shortcuts"),
                Tip("\uE721", L.T("Launcher: {0}", Key(HotkeyActions.OpenLauncher)),
                    L.T("Search apps, files and settings, calculate, or type todo or not to add a task or a note: \"todo call mom tomorrow 18:00\".")),
                Tip("\uE8A9", L.T("Windows: {0} and the arrow keys", "Ctrl+Alt"),
                    L.T("Put the front window on a half, a third or a corner; press again to change its size. Hold Shift while dragging a window to drop it into a zone.")),
                Tip("\uE8F1", L.T("Scenes"), L.T("Save the apps and windows of your desktop as a scene and open it again from the launcher or a shortcut.")),
                Tip("\uE8A0", L.T("Right-click the dock"), L.T("Add widgets, pin apps, change the position, or undo your last change.")),
                gallery,
            },
        };
    }

    private static UIElement Tip(string glyph, string title, string text)
    {
        var icon = new TextBlock { Text = glyph, FontSize = 18, Width = 34, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        var body = new StackPanel { Children = { new TextBlock { Text = title, FontWeight = FontWeights.SemiBold }, Paragraph(text, 2) } };
        return new DockPanel { Margin = new Thickness(0, 16, 0, 0), Children = { icon, body } };
    }

    /// <summary>A card with an icon, a title, a line of text and a switch.</summary>
    private static FrameworkElement Toggle(string glyph, string title, string description, bool on, Action<bool> changed, double top = 8)
    {
        var icon = new TextBlock { Text = glyph, FontSize = 18, Width = 34, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        var toggle = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        toggle.SetResourceReference(StyleProperty, "ToggleSwitch");
        toggle.Click += (_, _) => changed(toggle.IsChecked == true);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap } } };
        if (description.Length > 0) text.Children.Add(Paragraph(description, 2));
        DockPanel.SetDock(icon, System.Windows.Controls.Dock.Left);
        DockPanel.SetDock(toggle, System.Windows.Controls.Dock.Right);
        var card = new Border
        {
            CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, top, 0, 0),
            Child = new DockPanel { Children = { icon, toggle, text } },
            Cursor = Cursors.Hand,
        };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "SurfaceBorderBrush");
        card.MouseLeftButtonUp += (_, e) =>
        {
            if (!card.IsEnabled || e.OriginalSource is DependencyObject source && IsInside(source, toggle)) return;
            toggle.IsChecked = toggle.IsChecked != true;
            changed(toggle.IsChecked == true);
        };
        return card;
    }

    private static bool IsInside(DependencyObject element, DependencyObject ancestor)
    {
        for (var e = element; e is not null; e = VisualTreeHelper.GetParent(e))
            if (e == ancestor) return true;
        return false;
    }

    /// <summary>A selectable card (radio button look).</summary>
    private static FrameworkElement Choice(string title, string description, string glyph, bool selected, Action onSelect, bool compact = false, string group = "choice")
    {
        var icon = new TextBlock { Text = glyph, FontSize = compact ? 18 : 22, Margin = new Thickness(0, 0, 0, compact ? 6 : 10) };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        var content = new StackPanel { Children = { icon, new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap } } };
        if (description.Length > 0) content.Children.Add(Paragraph(description, 4));

        var card = new RadioButton
        {
            GroupName = group + Guid.NewGuid().ToString("N")[..4],
            IsChecked = selected,
            Content = content,
            Margin = new Thickness(0, 0, 10, 10),
            Padding = new Thickness(compact ? 12 : 16),
            Cursor = Cursors.Hand,
            HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        card.Template = CardTemplate();
        card.Checked += (_, _) =>
        {
            // Uncheck siblings (group names are unique per page build).
            if (card.Parent is Panel panel)
                foreach (var other in panel.Children.OfType<RadioButton>().Where(r => r != card)) other.IsChecked = false;
            onSelect();
        };
        return card;
    }

    private static ControlTemplate CardTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border), "Card");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1.5));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(PaddingProperty));
        border.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "SurfaceBorderBrush");
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        border.AppendChild(presenter);

        var template = new ControlTemplate(typeof(RadioButton)) { VisualTree = border };
        var checkedTrigger = new Trigger { Property = System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, Value = true };
        checkedTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("AccentBrush"), "Card"));
        template.Triggers.Add(checkedTrigger);
        var hoverTrigger = new Trigger { Property = IsMouseOverProperty, Value = true };
        hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("SurfaceHoverBrush"), "Card"));
        template.Triggers.Add(hoverTrigger);
        return template;
    }

    private void Finish(bool openGallery)
    {
        var mode = _chosenMode;
        Close();
        if (openGallery) App.Instance.ShowSettings("gallery");
        // Changing the mode restarts DockHub (after its own confirmation), so it goes last.
        if (mode != _config.TaskbarMode) _config.TaskbarMode = mode;
    }
}
