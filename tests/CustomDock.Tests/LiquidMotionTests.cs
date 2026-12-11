using CustomDock.Core;

namespace CustomDock.Tests;

public class SpringValueTests
{
    private static (double Peak, double End) Run(double from, double to, double stiffness, double damping, double seconds, double frame = 1 / 60.0)
    {
        var spring = new SpringValue(from);
        double peak = from;
        for (double t = 0; t < seconds; t += frame)
        {
            spring.Step(to, stiffness, damping, frame);
            peak = Math.Max(peak, spring.Value);
        }
        return (peak, spring.Value);
    }

    [Fact]
    public void Underdamped_spring_overshoots_then_settles()
    {
        var (peak, end) = Run(0, 100, 420, 0.56, 2);
        Assert.True(peak > 103, $"peak {peak}");
        Assert.True(peak < 125, $"peak {peak}");
        Assert.Equal(100, end, 1);
    }

    [Fact]
    public void Critically_damped_spring_never_overshoots()
    {
        var (peak, end) = Run(0, 100, 900, 1, 2);
        Assert.True(peak <= 100.0001, $"peak {peak}");
        Assert.Equal(100, end, 1);
    }

    [Fact]
    public void Long_frames_stay_stable()
    {
        // A stalled frame (a fifth of a second) must not blow a stiff spring up.
        var (peak, end) = Run(0, 50, 900, 0.4, 3, frame: 0.2);
        Assert.True(peak < 80, $"peak {peak}");
        Assert.Equal(50, end, 1);
    }

    [Fact]
    public void Rests_only_when_close_and_slow()
    {
        var spring = new SpringValue(10) { Velocity = 100 };
        Assert.False(spring.Rests(10));
        spring.Velocity = 0;
        Assert.True(spring.Rests(10.1));
        Assert.False(spring.Rests(11));
    }

    [Fact]
    public void Approach_moves_part_way_by_time_constant()
    {
        Assert.Equal(1 - Math.Exp(-1), SpringValue.Approach(0, 1, 0.1, 0.1), 6);
        Assert.Equal(5, SpringValue.Approach(0, 5, 0.016, 0));
    }
}

public class MetaballTests
{
    private static double Dist(Metaball.Point2 p, double x, double y) => Math.Sqrt((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y));

    [Fact]
    public void Neck_joins_nearby_circles_on_their_rims()
    {
        var neck = Metaball.Bridge(0, 0, 20, 30, 0, 12);
        Assert.NotNull(neck);
        var n = neck!.Value;
        Assert.Equal(20, Dist(n.P1, 0, 0), 6);
        Assert.Equal(20, Dist(n.P2, 0, 0), 6);
        Assert.Equal(12, Dist(n.P3, 30, 0), 6);
        Assert.Equal(12, Dist(n.P4, 30, 0), 6);
    }

    [Fact]
    public void Neck_is_symmetric_about_the_line_between_centres()
    {
        var n = Metaball.Bridge(0, 0, 20, 35, 0, 12)!.Value;
        Assert.Equal(n.P1.X, n.P2.X, 6);
        Assert.Equal(n.P1.Y, -n.P2.Y, 6);
        Assert.Equal(n.P3.X, n.P4.X, 6);
        Assert.Equal(n.P3.Y, -n.P4.Y, 6);
        Assert.Equal(n.H1.Y, -n.H2.Y, 6);
        Assert.Equal(n.H3.Y, -n.H4.Y, 6);
    }

    [Fact]
    public void No_neck_when_too_far_apart_or_one_inside_the_other()
    {
        Assert.Null(Metaball.Bridge(0, 0, 20, Metaball.MaxDistance(20, 12) + 1, 0, 12));
        Assert.Null(Metaball.Bridge(0, 0, 20, 3, 0, 12));
        Assert.Null(Metaball.Bridge(0, 0, 0, 10, 0, 12));
    }

    [Fact]
    public void Neck_follows_any_direction()
    {
        var n = Metaball.Bridge(10, 10, 20, 10, 45, 12)!.Value;
        Assert.Equal(20, Dist(n.P1, 10, 10), 6);
        Assert.Equal(12, Dist(n.P3, 10, 45), 6);
        // Mirrored about the vertical line through both centres.
        Assert.Equal(n.P1.Y, n.P2.Y, 6);
        Assert.Equal(n.P1.X - 10, -(n.P2.X - 10), 6);
    }
}
