using DockHub.Core.Design;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DockHub.UI.Design;

/// <summary>
/// DockHub's building blocks, drawn from the design tokens with one palette: text in the type ramp, section headings,
/// cards, list rows with hover, icon buttons and pill buttons. Every window builds from these, so a heading, a card or
/// a chosen button looks the same in the Start menu, the control center and the settings.
/// </summary>
public sealed class Kit(Palette palette)
{
    public static readonly FontFamily IconFont = new(Glyphs.FontFamily);

    /// <summary>The colors: a surface that recolors in place (the notch) sets a new palette; hovers read it as they happen.</summary>
    public Palette Palette { get; set; } = palette;

    // ---------------------------------------------------------------- Text

    /// <summary>One line of text that ends in "…" when it doesn't fit.</summary>
    public TextBlock Text(string text, double size = TypeRamp.Body, uint? color = null, bool strong = false) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = Brushes.Of(color ?? Palette.Text),
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.NoWrap,
        MaxLines = 1,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>Text that wraps: a hint, a note, an answer.</summary>
    public TextBlock Paragraph(string text, double size = TypeRamp.Body, uint? color = null) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = Brushes.Of(color ?? Palette.TextDim),
        TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>A window's or a page's title.</summary>
    public TextBlock Title(string text)
    {
        var title = Text(text, TypeRamp.Display, strong: true);
        title.Margin = new Thickness(0, 0, 0, Spacing.L);
        return title;
    }

    /// <summary>The name of a section (pinned apps, a tile, a group of settings).</summary>
    public TextBlock Heading(string text, bool first = false)
    {
        var heading = Text(text, TypeRamp.Body + 1, strong: true);
        heading.Margin = new Thickness(Spacing.XS, first ? 0 : Spacing.M, 0, Spacing.XS);
        return heading;
    }

    /// <summary>A smaller name inside a section (a category of apps): small, strong and dim.</summary>
    public TextBlock Subheading(string text)
    {
        var heading = Text(text, TypeRamp.Body - 1, Palette.TextDim, strong: true);
        heading.Margin = new Thickness(Spacing.XS + 2, Spacing.S, 0, 2);
        return heading;
    }

    /// <summary>A quiet line where there is nothing to show.</summary>
    public TextBlock Note(string text)
    {
        var note = Paragraph(text, TypeRamp.Body - 0.5);
        note.Margin = new Thickness(Spacing.XS + 2, Spacing.S, Spacing.XS, Spacing.S);
        return note;
    }

    public FontIcon Icon(string glyph, double size = 14, uint? color = null) => new()
    {
        Glyph = glyph,
        FontFamily = IconFont,
        FontSize = size,
        Foreground = Brushes.Of(color ?? Palette.Text),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    // ---------------------------------------------------------------- Surfaces

    /// <summary>A card: a raised surface with a thin rim, for a tile in a panel or a setting in a list.</summary>
    public Border Card(UIElement child, double padding = Spacing.M) => new()
    {
        CornerRadius = new CornerRadius(Radius.Panel),
        Padding = new Thickness(padding),
        Background = Brushes.Of(Palette.Fill),
        BorderBrush = Brushes.Of(Palette.CardBorder),
        BorderThickness = new Thickness(1),
        Child = child,
    };

    /// <summary>
    /// The surface of a window that opens from the dock, as 1.x's popups: its color, a little light at the top, and a
    /// thin rim that is brightest there. The corners are Windows' own (8 DIP).
    /// </summary>
    public void Popup(Grid root, bool acrylic)
    {
        bool night = (Palette.Text & 0xFF) > 0x80;
        uint fill = Palette.Popup(acrylic);
        root.Background = Fade(Blend(fill, night ? 0x12FFFFFFu : 0x66FFFFFFu), fill);
        root.BorderBrush = night ? Fade(0x59FFFFFF, 0x24FFFFFF) : Fade(0x1A000000, 0x2E000000);
        root.BorderThickness = new Thickness(1);
        root.CornerRadius = new CornerRadius(8);
    }

    private static LinearGradientBrush Fade(uint top, uint below)
    {
        var brush = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1) };
        brush.GradientStops.Add(new GradientStop { Color = Brushes.ToColor(top), Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = Brushes.ToColor(below), Offset = 0.5 });
        return brush;
    }

    /// <summary>A line in a list: clear until the pointer is on it.</summary>
    public Border Row(UIElement child, Thickness? padding = null) => new()
    {
        CornerRadius = new CornerRadius(Radius.Item - 2),
        Padding = padding ?? new Thickness(Spacing.S, Spacing.XS + 2, Spacing.S, Spacing.XS + 2),
        Background = Brushes.Of(0x00000000),
        Child = child,
    };

    /// <summary>A round badge behind an icon: the user's picture, a toggle's state.</summary>
    public Border Disc(string glyph, double size, uint background, uint? color = null) => new()
    {
        Width = size,
        Height = size,
        CornerRadius = new CornerRadius(size / 2),
        Background = Brushes.Of(background),
        Child = Icon(glyph, size * 0.45, color ?? Accents.TextOn(background)),
    };

    /// <summary>The thin line between parts of a panel.</summary>
    public Border Divider() => new()
    {
        Height = 0.5,
        Background = Brushes.Of(Palette.Separator),
        Margin = new Thickness(0, Spacing.S, 0, Spacing.S),
    };

    /// <summary>
    /// Hover lights it; a tap does the action. rest is its color without the pointer (a chosen row stays lit).
    /// </summary>
    public void Hover(Border element, Action? tap, Func<uint>? rest = null)
    {
        rest ??= () => 0x00000000;
        element.PointerEntered += (_, _) => element.Background = Brushes.Of(Blend(rest(), Palette.Highlight));
        element.PointerExited += (_, _) => element.Background = Brushes.Of(rest());
        if (tap is null) return;
        element.Tapped += (_, e) =>
        {
            e.Handled = true;
            tap();
        };
    }

    /// <summary>A second highlight over a color: the hover of something already lit.</summary>
    public static uint Blend(uint under, uint over)
    {
        if ((under >> 24) == 0) return over;
        double a = (over >> 24) / 255.0;
        byte Mix(int shift) => (byte)Math.Round(((under >> shift) & 0xFF) * (1 - a) + ((over >> shift) & 0xFF) * a);
        return (under & 0xFF000000) | ((uint)Mix(16) << 16) | ((uint)Mix(8) << 8) | Mix(0);
    }

    // ---------------------------------------------------------------- Buttons

    /// <summary>A button that is only an icon, with its name as the tooltip and for screen readers.</summary>
    public Button IconButton(string glyph, string name, Action? click, double size = 34)
    {
        var button = new Button
        {
            Content = Icon(glyph, 15),
            Width = size + 4,
            Height = size,
            Padding = new Thickness(0),
            Background = Brushes.Of(0x00000000),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(Radius.Item - 2),
        };
        ToolTipService.SetToolTip(button, name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
        if (click is not null) button.Click += (_, _) => click();
        return button;
    }

    /// <summary>A text button; the main one of a choice is filled with the accent.</summary>
    public Button Pill(string text, Action click, bool accent = false)
    {
        var button = new Button
        {
            Content = text,
            CornerRadius = new CornerRadius(Radius.Item - 2),
            Padding = new Thickness(Spacing.M, 5, Spacing.M, 6),
        };
        if (accent)
        {
            button.Background = Brushes.Of(Palette.Accent);
            button.Foreground = Brushes.Of(Accents.TextOn(Palette.Accent));
            button.BorderThickness = new Thickness(0);
        }
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>
    /// A few choices side by side, the chosen one filled with the accent (1.x's segmented control). A tap or an arrow
    /// key chooses.
    /// </summary>
    public Border Segments(IReadOnlyList<string> labels, int chosen, Action<int> choose)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var parts = new List<Button>();
        for (int i = 0; i < labels.Count; i++)
        {
            int index = i;
            var part = new Button
            {
                Content = labels[i],
                FontSize = TypeRamp.Body - 0.5,
                Padding = new Thickness(14, 4, 14, 5),
                Margin = new Thickness(2),
                MinWidth = 0,
                CornerRadius = new CornerRadius(Radius.Small),
                BorderThickness = new Thickness(0),
            };
            part.Click += (_, _) => Choose(index);
            parts.Add(part);
            row.Children.Add(part);
        }
        row.KeyDown += (_, e) =>
        {
            int step = e.Key switch { Windows.System.VirtualKey.Left => -1, Windows.System.VirtualKey.Right => 1, _ => 0 };
            if (step == 0) return;
            e.Handled = true;
            int next = Math.Clamp(chosen + step, 0, parts.Count - 1);
            Choose(next);
            parts[next].Focus(FocusState.Keyboard);
        };
        Paint();
        return new Border
        {
            Child = row,
            Background = Brushes.Of(Palette.Fill),
            BorderBrush = Brushes.Of(Palette.CardBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        void Choose(int index)
        {
            if (index == chosen) return;
            chosen = index;
            Paint();
            choose(index);
        }

        void Paint()
        {
            for (int i = 0; i < parts.Count; i++)
            {
                bool on = i == chosen;
                uint fill = on ? Palette.Accent : 0x00FFFFFF, over = on ? (Palette.Accent & 0x00FFFFFF) | 0xE6000000 : Palette.Highlight, ink = on ? Accents.TextOn(Palette.Accent) : Palette.TextDim;
                var r = parts[i].Resources;
                r["ButtonBackground"] = Brushes.Of(fill);
                r["ButtonBackgroundPointerOver"] = r["ButtonBackgroundPressed"] = Brushes.Of(over);
                r["ButtonForeground"] = Brushes.Of(ink);
                r["ButtonForegroundPointerOver"] = r["ButtonForegroundPressed"] = Brushes.Of(on ? ink : Palette.Text);
                parts[i].Background = Brushes.Of(fill);
                parts[i].Foreground = Brushes.Of(ink);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(parts[i], on ? "selected" : "");
            }
        }
    }

    // ---------------------------------------------------------------- WinUI's own controls

    /// <summary>
    /// WinUI's controls (switches, sliders, check boxes, the focus of a box) under root take DockHub's accent instead of
    /// Windows' own: their templates look the accent brushes up through the tree, so these win over the app's.
    /// </summary>
    public void TintControls(FrameworkElement root)
    {
        uint accent = Palette.Accent;
        bool dark = root.ActualTheme == ElementTheme.Dark || (root.RequestedTheme == ElementTheme.Dark);
        uint Shade(double amount) => amount >= 0 ? Mix(accent, 0xFFFFFFFF, amount) : Mix(accent, 0xFF000000, -amount);
        var r = root.Resources;
        r["SystemAccentColor"] = Brushes.ToColor(accent);
        r["SystemAccentColorLight1"] = Brushes.ToColor(Shade(0.2));
        r["SystemAccentColorLight2"] = Brushes.ToColor(Shade(0.4));
        r["SystemAccentColorLight3"] = Brushes.ToColor(Shade(0.6));
        r["SystemAccentColorDark1"] = Brushes.ToColor(Shade(-0.2));
        r["SystemAccentColorDark2"] = Brushes.ToColor(Shade(-0.4));
        r["SystemAccentColorDark3"] = Brushes.ToColor(Shade(-0.6));
        r["AccentFillColorDefaultBrush"] = new SolidColorBrush(Brushes.ToColor(accent));
        r["AccentFillColorSecondaryBrush"] = new SolidColorBrush(Brushes.ToColor((accent & 0x00FFFFFF) | 0xE6000000));
        r["AccentFillColorTertiaryBrush"] = new SolidColorBrush(Brushes.ToColor((accent & 0x00FFFFFF) | 0xCC000000));
        r["AccentTextFillColorPrimaryBrush"] = new SolidColorBrush(Brushes.ToColor(dark ? Shade(0.4) : Shade(-0.3)));
        r["TextOnAccentFillColorPrimaryBrush"] = new SolidColorBrush(Brushes.ToColor(Accents.TextOn(accent)));
        // The controls' own brushes: WinUI's theme resolves them to the accent inside the app's dictionaries, where a
        // window's resources can't reach, so each is set here.
        var fill = new SolidColorBrush(Brushes.ToColor(accent));
        var hover = new SolidColorBrush(Brushes.ToColor((accent & 0x00FFFFFF) | 0xE6000000));
        var pressed = new SolidColorBrush(Brushes.ToColor((accent & 0x00FFFFFF) | 0xCC000000));
        var onAccent = new SolidColorBrush(Brushes.ToColor(Accents.TextOn(accent)));
        foreach (string key in new[]
                 {
                     "SliderTrackValueFill", "SliderThumbBackground", "ToggleSwitchFillOn", "ToggleSwitchStrokeOn",
                     "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundStrokeChecked",
                     "RadioButtonOuterEllipseCheckedFill", "RadioButtonOuterEllipseCheckedStroke",
                     "NavigationViewSelectionIndicatorForeground", "AccentButtonBackground", "ProgressBarForeground",
                     "ProgressRingForegroundThemeBrush", "TextControlBorderBrushFocused", "ComboBoxItemPillFillBrush",
                     "ListViewItemSelectionIndicatorBrush",
                 })
            r[key] = fill;
        // A focused text box took the app theme's colors: white in a dark Start menu.
        void Paint(uint color, params string[] keys)
        {
            foreach (string key in keys) r[key] = new SolidColorBrush(Brushes.ToColor(color));
        }
        Paint(dark ? 0x0FFFFFFF : 0xB3FFFFFF, "TextControlBackground");
        Paint(dark ? 0x15FFFFFF : 0x80F9F9F9, "TextControlBackgroundPointerOver");
        Paint(dark ? 0xB31E1E1E : 0xFFFFFFFF, "TextControlBackgroundFocused");
        Paint(dark ? 0xFFFFFFFF : 0xE4000000, "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused",
            "TextControlButtonForeground", "TextControlButtonForegroundPointerOver");
        Paint(dark ? 0xC5FFFFFF : 0x9E000000, "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver");
        Paint(dark ? 0x87FFFFFF : 0x72000000, "TextControlPlaceholderForegroundFocused");
        foreach (string key in new[]
                 {
                     "SliderTrackValueFillPointerOver", "SliderThumbBackgroundPointerOver", "ToggleSwitchFillOnPointerOver",
                     "ToggleSwitchStrokeOnPointerOver", "CheckBoxCheckBackgroundFillCheckedPointerOver",
                     "RadioButtonOuterEllipseCheckedFillPointerOver", "AccentButtonBackgroundPointerOver",
                 })
            r[key] = hover;
        foreach (string key in new[]
                 {
                     "SliderTrackValueFillPressed", "SliderThumbBackgroundPressed", "ToggleSwitchFillOnPressed",
                     "ToggleSwitchStrokeOnPressed", "CheckBoxCheckBackgroundFillCheckedPressed",
                     "RadioButtonOuterEllipseCheckedFillPressed", "AccentButtonBackgroundPressed",
                 })
            r[key] = pressed;
        foreach (string key in new[]
                 {
                     "ToggleSwitchKnobFillOn", "ToggleSwitchKnobFillOnPointerOver", "ToggleSwitchKnobFillOnPressed",
                     "CheckBoxCheckGlyphForegroundChecked", "AccentButtonForeground", "AccentButtonForegroundPointerOver",
                     "AccentButtonForegroundPressed",
                 })
            r[key] = onAccent;
    }

    private static uint Mix(uint a, uint b, double t)
    {
        byte Channel(int shift) => (byte)Math.Round(((a >> shift) & 0xFF) * (1 - t) + ((b >> shift) & 0xFF) * t);
        return 0xFF000000 | ((uint)Channel(16) << 16) | ((uint)Channel(8) << 8) | Channel(0);
    }
}
