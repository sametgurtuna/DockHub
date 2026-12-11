using CustomDock.Controls;
using CustomDock.Native;

namespace CustomDock.Tests;

public class IconRasterTests
{
    [Fact]
    public void Shrinking_halves_until_close_then_lands_on_the_exact_size()
    {
        Assert.Equal(new[] { (128, 128), (64, 64), (32, 32), (30, 30) }, IconRaster.Steps(256, 256, 30, 30));
        Assert.Equal(new[] { (48, 48), (30, 30) }, IconRaster.Steps(96, 96, 30, 30));
        Assert.Equal(new[] { (45, 45) }, IconRaster.Steps(64, 64, 45, 45));
    }

    [Fact]
    public void Every_step_shrinks_by_at_most_half()
    {
        double previous = 256;
        foreach (var (width, _) in IconRaster.Steps(256, 256, 13, 13))
        {
            Assert.True(width >= previous / 2, $"{previous} to {width}");
            previous = width;
        }
        Assert.Equal(13, previous);
    }

    [Fact]
    public void A_color_brighter_than_its_alpha_is_not_premultiplied()
    {
        Assert.True(ShellIcons.IsPremultiplied(new byte[] { 10, 20, 30, 40, 0, 0, 0, 0 }));
        Assert.False(ShellIcons.IsPremultiplied(new byte[] { 200, 20, 30, 40 }));
    }
}
