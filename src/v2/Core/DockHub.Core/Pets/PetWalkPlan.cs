namespace DockHub.Core.Pets;

/// <summary>
/// A walk of the pet, as in 1.x: along the dock, onto an icon for a rest (on a dock at the bottom), and home. All in
/// screen pixels; <see cref="At"/> says where it is and how it looks at a moment.
/// </summary>
public sealed class PetWalkPlan
{
    private readonly record struct Leg(double Start, double Length, double X0, double Y0, double X1, double Y1, bool Hop, bool Sit, bool Left);

    public readonly record struct Pose(double X, double Y, bool Step, bool Sit, bool Left, bool Done);

    private readonly List<Leg> _legs = [];
    private readonly double _scale, _speed;
    private double _end;

    private PetWalkPlan(double scale)
    {
        _scale = scale;
        _speed = 55 * scale;
    }

    /// <summary>Seconds the walk takes.</summary>
    public double Length => _end;

    /// <summary>
    /// Plans a walk, or null when there is no room for one.
    /// </summary>
    /// <param name="home">The left side of the pet over its place on the dock.</param>
    /// <param name="min">The leftmost place it may stand.</param>
    /// <param name="max">The rightmost place it may stand.</param>
    /// <param name="ground">Its top while it walks.</param>
    /// <param name="size">The pet's width.</param>
    /// <param name="icons">Icons it may sit on (left, right, and its top while sitting there); empty on a dock at the top.</param>
    public static PetWalkPlan? Make(double home, double min, double max, double ground, double size, double scale,
        IReadOnlyList<(double Left, double Right, double Top)> icons, Random random)
    {
        if (max - min < 120 * scale) return null;
        home = Math.Clamp(home, min, max);
        double target = Math.Clamp(home + (random.Next(2) == 0 ? -1 : 1) * random.Next(140, 340) * scale, min, max);
        if (Math.Abs(target - home) < 60 * scale) target = Math.Clamp(home + (home - min > max - home ? -200 : 200) * scale, min, max);
        double? perch = null;
        var near = icons
            .Select(i => (Center: (i.Left + i.Right) / 2, i.Top))
            .Where(i => i.Center - size / 2 >= min && i.Center - size / 2 <= max
                && Math.Abs(i.Center - size / 2 - target) <= 120 * scale && Math.Abs(i.Center - size / 2 - home) > size)
            .OrderBy(i => Math.Abs(i.Center - size / 2 - target)).ToArray();
        if (near.Length > 0)
        {
            target = near[0].Center - size / 2;
            perch = near[0].Top;
        }
        var plan = new PetWalkPlan(scale);
        bool left = target < home;
        plan.Walk(home, target, ground);
        if (perch is { } top)
        {
            plan.Add(0.26, target, ground, target, top, hop: true, sit: false, left);
            plan.Add(random.Next(4, 9), target, top, target, top, hop: false, sit: true, left);
            plan.Add(0.26, target, top, target, ground, hop: true, sit: false, left);
        }
        else plan.Add(random.Next(3, 7), target, ground, target, ground, hop: false, sit: false, left);
        // It looks back before it goes home.
        plan.Add(2, target, ground, target, ground, hop: false, sit: false, !left);
        plan.Walk(target, home, ground);
        return plan;
    }

    public Pose At(double seconds)
    {
        var leg = _legs[^1];
        foreach (var l in _legs)
            if (seconds < l.Start + l.Length)
            {
                leg = l;
                break;
            }
        double t = leg.Length <= 0 ? 1 : Math.Clamp((seconds - leg.Start) / leg.Length, 0, 1);
        double x = leg.X0 + (leg.X1 - leg.X0) * t, y = leg.Y0 + (leg.Y1 - leg.Y0) * t;
        if (leg.Hop) y -= Math.Sin(Math.PI * t) * 10 * _scale;
        bool step = leg.X0 != leg.X1 && t < 1 && (int)(Math.Abs(x - leg.X0) / (_speed * 0.18)) % 2 == 0;
        return new Pose(x, y, step, leg.Sit, leg.Left, seconds >= _end);
    }

    private void Walk(double from, double to, double y) => Add(Math.Abs(to - from) / _speed, from, y, to, y, hop: false, sit: false, to < from);

    private void Add(double length, double x0, double y0, double x1, double y1, bool hop, bool sit, bool left)
    {
        _legs.Add(new Leg(_end, length, x0, y0, x1, y1, hop, sit, left));
        _end += length;
    }
}
