using DockHub.Core.Pets;

namespace DockHub.Core.Tests;

public class PetWalkTests
{
    [Fact]
    public void A_walk_stays_on_the_dock_and_ends_at_home()
    {
        for (int seed = 0; seed < 60; seed++)
        {
            double home = 100 + seed * 12;
            var plan = PetWalkPlan.Make(home, 100, 900, 500, 44, 1, Array.Empty<(double, double, double)>(), new Random(seed))!;
            for (double t = 0; t <= plan.Length; t += 0.1)
            {
                var pose = plan.At(t);
                Assert.InRange(pose.X, 100, 900);
                Assert.Equal(500, pose.Y);
                Assert.False(pose.Sit);
            }
            Assert.Equal(Math.Min(home, 900), plan.At(plan.Length).X, 3);
            Assert.True(plan.At(plan.Length).Done);
            Assert.True(plan.Length > 5);
        }
    }

    [Fact]
    public void It_rests_on_an_icon_near_where_it_was_going()
    {
        var icons = Enumerable.Range(0, 14).Select(i => (100.0 + i * 60, 144.0 + i * 60, 470.0)).ToArray();
        var plan = PetWalkPlan.Make(500, 100, 900, 500, 44, 1, icons, new Random(3))!;
        var poses = Enumerable.Range(0, (int)(plan.Length * 10)).Select(i => plan.At(i / 10.0)).ToArray();
        var rest = poses.First(p => p.Sit);
        Assert.Equal(470, rest.Y);
        Assert.Contains(icons, i => Math.Abs((i.Item1 + i.Item2) / 2 - 22 - rest.X) < 0.01);
        Assert.Contains(poses, p => p.Step);
    }

    [Fact]
    public void A_short_dock_has_no_walk() =>
        Assert.Null(PetWalkPlan.Make(10, 0, 100, 0, 44, 1, Array.Empty<(double, double, double)>(), new Random(1)));

    [Fact]
    public void Looking_left_mirrors_the_picture()
    {
        var right = PetArt.Sprite(false, "gray", false, false, step: true).Rows;
        var left = PetArt.Sprite(false, "gray", false, false, step: true, left: true).Rows;
        Assert.Equal(right[3], new string(left[3].Reverse().ToArray()));
        Assert.NotEqual(right[3], left[3]);
    }
}
