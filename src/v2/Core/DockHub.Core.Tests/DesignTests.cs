using DockHub.Core.Design;
using DockHub.Core.Settings;

namespace DockHub.Core.Tests;

public class DesignTests
{
    [Theory]
    [InlineData(DockSize.Small, 40)]
    [InlineData(DockSize.Medium, 48)]
    [InlineData(DockSize.Large, 56)]
    public void Sizes_give_whole_pixel_icons_and_a_bar_around_them(DockSize size, double icon)
    {
        var m = DockMetrics.For(size, DockLayout.Floating, 6, 16);
        Assert.Equal(icon, m.Icon);
        Assert.Equal(icon + 2 * m.Pad, m.Thickness);
        Assert.True(m.WidgetHeight < m.Thickness && m.WidgetHeight >= icon - 8);
        Assert.Equal(6, m.Margin);
        Assert.True(m.Corner > 0);
    }

    [Fact]
    public void An_attached_dock_has_no_margin_or_corners_and_no_headroom_without_magnification()
    {
        var m = DockMetrics.For(DockSize.Small, DockLayout.Attached, 6, 0);
        Assert.Equal(0, m.Margin);
        Assert.Equal(0, m.Corner);
        Assert.Equal(0, m.Headroom);
        Assert.True(DockMetrics.For(DockSize.Small, DockLayout.Attached, 6, 40).Headroom >= 40 * 0.4);
    }

    [Fact]
    public void Tones_map_to_the_palette_and_unknown_ones_to_text()
    {
        Assert.Equal(Palette.Dark.Good, Palette.Dark.Tone("good"));
        Assert.Equal(Palette.Light.Bad, Palette.Light.Tone("bad"));
        Assert.Equal(Palette.Dark.Text, Palette.Dark.Tone("sparkly"));
        Assert.Equal(Palette.Dark.Text, Palette.Dark.Tone(null));
    }

    [Fact]
    public void Tint_opacity_scales_the_alpha_and_keeps_the_color()
    {
        var p = Palette.Dark;
        Assert.Equal(p.GlassTint, p.TintWith(0.55, solid: false));
        Assert.Equal(0u, p.TintWith(0, solid: false) >> 24);
        Assert.Equal(p.GlassTint & 0xFFFFFF, p.TintWith(1, solid: false) & 0xFFFFFF);
        Assert.True(p.TintWith(1, solid: false) >> 24 > p.GlassTint >> 24);
        Assert.True(p.TintWith(1, solid: true) >> 24 <= 255);
    }

    [Fact]
    public void Text_styles_have_sizes()
    {
        Assert.True(TypeRamp.Size("display") > TypeRamp.Size("title"));
        Assert.True(TypeRamp.Size("title") > TypeRamp.Size("body"));
        Assert.True(TypeRamp.Size("body") > TypeRamp.Size("caption"));
        Assert.Equal(TypeRamp.Body, TypeRamp.Size(null));
        Assert.True(TypeRamp.Strong("title"));
        Assert.False(TypeRamp.Strong("caption"));
    }

    [Theory]
    [InlineData("TwentyFourHour", "TwentyFourHour")]
    [InlineData("TwelveHour", "TwelveHour")]
    [InlineData("Weird", "System")]
    [InlineData(null, "System")]
    public void The_time_format_is_read_as_1x_writes_it(string? stored, string expected)
    {
        var config = SharedConfig.CreateDefault();
        if (stored is not null) config.Root["timeFormat"] = stored;
        Assert.Equal(expected, config.TimeFormat);
    }
}

public class DesignLanguageTests
{
    [Fact]
    public void Accent_is_1x_themeAccent_and_left_out_when_following_windows()
    {
        var root = new System.Text.Json.Nodes.JsonObject { ["themeAccent"] = "#ff7eb6" };
        var config = new DockHub.Core.Settings.SharedConfig(root);
        Assert.Equal("#FF7EB6", config.ThemeAccent);
        var changed = new List<string>();
        config.Changed += changed.Add;
        config.ThemeAccent = null;
        Assert.False(root.ContainsKey("themeAccent"));
        Assert.Equal(["themeAccent"], changed);
        config.ThemeAccent = "not a color";
        Assert.False(root.ContainsKey("themeAccent"));
        config.ThemeAccent = "#4CD58A";
        Assert.Equal("#4CD58A", (string?)root["themeAccent"]);
        Assert.Null(new DockHub.Core.Settings.SharedConfig(new System.Text.Json.Nodes.JsonObject { ["themeAccent"] = "" }).ThemeAccent);
    }

    [Theory]
    [InlineData("#5B8CFF", 0xFF5B8CFFu)]
    [InlineData("2f6bff", 0xFF2F6BFFu)]
    public void Accent_colors_are_read_as_1x_writes_them(string text, uint color) => Assert.Equal(color, Accents.Parse(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("blue")]
    [InlineData("#12345")]
    public void Anything_else_follows_Windows(string? text) => Assert.Null(Accents.Parse(text));

    [Fact]
    public void A_set_color_takes_its_shade_for_the_theme()
    {
        Assert.Equal(0xFF2F6BFFu, Accents.ForTheme(0xFF5B8CFF, dark: false));
        Assert.Equal(0xFF5B8CFFu, Accents.ForTheme(0xFF2F6BFF, dark: true));
        Assert.Equal(0xFF123456u, Accents.ForTheme(0xFF123456, dark: true));
        Assert.Equal("#2F6BFF", Accents.Format(0xFF2F6BFF));
        Assert.Equal("purple", Accents.NameOf(0xFF7C4DFF));
    }

    [Fact]
    public void Text_on_an_accent_is_readable()
    {
        Assert.Equal(0xFFFFFFFFu, Accents.TextOn(0xFF2F6BFF));
        Assert.Equal(0xFF1C1C1Eu, Accents.TextOn(0xFFFFD43B));
    }

    [Fact]
    public void Every_choice_reads_well_on_its_own_theme()
    {
        foreach (var (name, dark, light) in Accents.Choices)
        {
            Assert.True(Contrast(dark, 0xFF202127) >= 3, name + " on dark");
            Assert.True(Contrast(light, 0xFFFAFAFC) >= 3, name + " on light");
        }
    }

    [Fact]
    public void Reduced_motion_keeps_fades_and_drops_travel()
    {
        Assert.Equal(MotionSpec.Normal, MotionSpec.DurationFor(MotionSpec.Normal, MotionLevel.Reduced, movement: false));
        Assert.Equal(TimeSpan.Zero, MotionSpec.DurationFor(MotionSpec.Normal, MotionLevel.Reduced, movement: true));
        Assert.Equal(TimeSpan.Zero, MotionSpec.DurationFor(MotionSpec.Fast, MotionLevel.Off, movement: false));
        Assert.Equal(MotionSpec.Slow, MotionSpec.DurationFor(MotionSpec.Slow, MotionLevel.Full, movement: true));
    }

    [Fact]
    public void A_new_accent_keeps_the_rest_of_the_palette()
    {
        var p = Palette.Dark.WithAccent(0x00FF0000);
        Assert.Equal(0xFFFF0000u, p.Accent);
        Assert.Equal(Palette.Dark.Text, p.Text);
        Assert.NotEqual(Palette.Dark, p);
    }

    [Fact]
    public void Glyphs_are_single_private_use_characters()
    {
        foreach (var field in typeof(Glyphs).GetFields().Where(f => f.Name != nameof(Glyphs.FontFamily)))
        {
            string glyph = (string)field.GetValue(null)!;
            Assert.True(glyph.Length == 1 && glyph[0] >= '\uE000' && glyph[0] <= '\uF8FF', field.Name);
        }
    }

    private static double Contrast(uint a, uint b)
    {
        static double L(uint c)
        {
            double Ch(int s)
            {
                double v = ((c >> s) & 0xFF) / 255.0;
                return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Ch(16) + 0.7152 * Ch(8) + 0.0722 * Ch(0);
        }
        double x = L(a), y = L(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}

public class NotchPaletteTests
{
    [Fact]
    public void Black_pill_keeps_1x_green_until_an_accent_is_chosen()
    {
        var black = DockHub.Core.Media.NotchPalette.For(DockHub.Core.Media.NotchStyle.Black, Palette.Light, null, null);
        Assert.Equal(DockHub.Core.Media.NotchPalette.BlackPill, black.Surface);
        Assert.Equal(DockHub.Core.Media.NotchPalette.Green, black.Accent);
        Assert.Equal(0xFFFFFFFFu, black.Text);
        var pink = DockHub.Core.Media.NotchPalette.For(DockHub.Core.Media.NotchStyle.Black, Palette.Light, null, 0xFFD6336C);
        Assert.Equal(0xFFFF7EB6u, pink.Accent);
    }

    [Fact]
    public void Cover_and_theme_styles()
    {
        var cover = DockHub.Core.Media.NotchPalette.For(DockHub.Core.Media.NotchStyle.CoverColor, Palette.Dark, 0xFF3366CC, null);
        Assert.Equal(DockHub.Core.Media.CoverColors.Background(0xFF3366CC), cover.Surface);
        Assert.Equal(DockHub.Core.Media.CoverColors.Accent(0xFF3366CC), cover.Accent);
        var noCover = DockHub.Core.Media.NotchPalette.For(DockHub.Core.Media.NotchStyle.CoverColor, Palette.Dark, null, null);
        Assert.Equal(DockHub.Core.Media.NotchPalette.BlackPill, noCover.Surface);
        var theme = DockHub.Core.Media.NotchPalette.For(DockHub.Core.Media.NotchStyle.Theme, Palette.Light.WithAccent(0xFF1E9E5A), null, null);
        Assert.Equal(Palette.Light.Text, theme.Text);
        Assert.Equal(0xFF1E9E5Au, theme.Accent);
        Assert.Equal(0xFFu, theme.Surface >> 24);
    }
}
