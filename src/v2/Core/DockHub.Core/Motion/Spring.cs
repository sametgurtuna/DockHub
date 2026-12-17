namespace DockHub.Core.Motion;

/// <summary>
/// The springs of DockHub 2.0's single motion system: everything that moves uses one of these, so motion feels the
/// same across the dock, panels and widgets. Stiffness and damping as in physics, for a mass of 1.
/// </summary>
public readonly record struct SpringSpec(double Stiffness, double Damping)
{
    /// <summary>Following the pointer: quick, no overshoot (magnification, hover).</summary>
    public static readonly SpringSpec Snappy = Critical(900);

    /// <summary>Layout changes: items moving aside, the bar growing (a little softer).</summary>
    public static readonly SpringSpec Smooth = Critical(320);

    /// <summary>Things arriving: panels opening, an icon added (a small overshoot).</summary>
    public static readonly SpringSpec Lively = new(420, 2 * Math.Sqrt(420) * 0.72);

    /// <summary>No overshoot and the fastest settling for its stiffness.</summary>
    public static SpringSpec Critical(double stiffness) => new(stiffness, 2 * Math.Sqrt(stiffness));
}

/// <summary>A value moving toward a target. Step it once per frame; it says when it has come to rest.</summary>
public struct Spring(double value)
{
    public double Value = value;
    public double Velocity;
    public double Target = value;

    /// <summary>Close enough to the target, and slow enough, to stop drawing frames for it.</summary>
    public readonly bool AtRest(double epsilon = 0.001) => Math.Abs(Value - Target) < epsilon && Math.Abs(Velocity) < epsilon * 10;

    /// <summary>Jumps to the target (reduced motion, or the first placement).</summary>
    public void Snap()
    {
        Value = Target;
        Velocity = 0;
    }

    /// <summary>Advances by dt seconds; long frames are split so a hitch never makes the spring explode. True while moving.</summary>
    public bool Step(SpringSpec spec, double dt, double epsilon = 0.001)
    {
        if (!(dt > 0)) return !AtRest(epsilon);
        dt = Math.Min(dt, 0.1);
        int steps = (int)Math.Ceiling(dt / (1.0 / 240));
        double h = dt / steps;
        for (int i = 0; i < steps; i++)
        {
            // Semi-implicit Euler: stable for these stiffnesses at 240 steps per second.
            double force = -spec.Stiffness * (Value - Target) - spec.Damping * Velocity;
            Velocity += force * h;
            Value += Velocity * h;
        }
        if (AtRest(epsilon))
        {
            Snap();
            return false;
        }
        return true;
    }
}
