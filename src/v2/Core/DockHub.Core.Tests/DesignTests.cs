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
