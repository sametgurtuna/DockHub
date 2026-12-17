using DockHub.Core.Motion;
using DockHub.Core.Power;
using DockHub.Core.Settings;

namespace DockHub.Core.Tests;

public class MotionTests
{
    [Fact]
    public void A_critical_spring_settles_without_overshoot()
    {
        var spring = new Spring(0) { Target = 100 };
        double highest = 0;
        int frames = 0;
        while (spring.Step(SpringSpec.Smooth, 1.0 / 60) && frames < 600)
        {
            highest = Math.Max(highest, spring.Value);
            frames++;
        }
        Assert.Equal(100, spring.Value);
        Assert.True(highest <= 100.0001, $"overshot to {highest}");
        Assert.InRange(frames, 10, 90); // about half a second to a second and a half at 60 Hz
    }

    [Fact]
    public void A_lively_spring_overshoots_a_little_and_still_settles()
    {
        var spring = new Spring(0) { Target = 1 };
        double highest = 0;
        for (int i = 0; i < 600 && spring.Step(SpringSpec.Lively, 1.0 / 60); i++) highest = Math.Max(highest, spring.Value);
        Assert.InRange(highest, 1.01, 1.2);
        Assert.Equal(1, spring.Value);
    }

    [Fact]
    public void A_long_frame_does_not_blow_up()
    {
        var spring = new Spring(0) { Target = 1 };
        spring.Step(SpringSpec.Snappy, 3);
        Assert.InRange(spring.Value, 0, 1.1);
    }

    [Fact]
    public void Magnification_peaks_under_the_pointer_and_fades_smoothly()
    {
        Assert.Equal(1.3, DockMath.Magnify(0, 48, 0.3), 6);
        Assert.Equal(1, DockMath.Magnify(48 * DockMath.Reach, 48, 0.3), 6);
        Assert.Equal(1, DockMath.Magnify(500, 48, 0.3));
        Assert.Equal(1, DockMath.Magnify(0, 48, 0));
        double previous = 2;
        for (double d = 0; d <= 48 * DockMath.Reach; d += 4)
        {
            double scale = DockMath.Magnify(d, 48, 0.3);
            Assert.True(scale <= previous);
            previous = scale;
        }
    }

    [Fact]
    public void Arranged_items_never_overlap_and_grown_ones_push_aside()
    {
        double[] widths = [48, 48, 48, 92];
        var (flat, flatWidth) = DockMath.Arrange(widths, [1, 1, 1, 1], 6, 10);
        Assert.Equal(10, flat[0]);
        Assert.Equal(10 + 48 * 3 + 92 + 6 * 3 + 10, flatWidth);

        var (grown, grownWidth) = DockMath.Arrange(widths, [1.1, 1.3, 1.1, 1], 6, 10);
        for (int i = 1; i < widths.Length; i++) Assert.True(grown[i] >= grown[i - 1] + widths[i - 1] * 1.1 - 1e-9);
        Assert.True(grownWidth > flatWidth);
        Assert.Equal(1, DockMath.HitTest(grown, widths, [1.1, 1.3, 1.1, 1], grown[1] + 10));
        Assert.Equal(-1, DockMath.HitTest(grown, widths, [1.1, 1.3, 1.1, 1], grown[1] - 3));
    }

    [Theory]
    [InlineData(BatterySaving.Auto, false, false, false)]
    [InlineData(BatterySaving.Auto, true, false, true)]
    [InlineData(BatterySaving.Auto, false, true, true)]
    [InlineData(BatterySaving.Never, true, true, false)]
    [InlineData(BatterySaving.Always, false, false, true)]
    public void Battery_mode_follows_the_setting_and_the_power_state(BatterySaving setting, bool battery, bool saver, bool saving)
    {
        var profile = PowerPolicy.Decide(setting, new PowerState(battery, saver, 50));
        Assert.Equal(saving, profile.Saving);
        Assert.Equal(saving ? 3 : 1, profile.WidgetIntervalFactor);
    }
}
