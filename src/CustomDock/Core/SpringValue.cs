namespace CustomDock.Core;

/// <summary>
/// A value pulled towards a target by a damped spring, stepped once a frame. Below a damping ratio of 1 it overshoots
/// and wobbles into place, like liquid; at 1 it arrives as fast as it can without overshooting.
/// </summary>
public struct SpringValue
{
    /// <summary>Longest step the integrator takes: a long frame is split so stiff springs stay stable.</summary>
    private const double MaxStep = 1.0 / 240;

    public double Value;
    public double Velocity;

    public SpringValue(double value)
    {
        Value = value;
        Velocity = 0;
    }

    /// <summary>
    /// Advances <paramref name="seconds"/> towards <paramref name="target"/>. Stiffness is in 1/s² (its square root is
    /// how fast it swings), damping ratio 1 means no overshoot.
    /// </summary>
    public void Step(double target, double stiffness, double dampingRatio, double seconds)
    {
        if (seconds <= 0 || stiffness <= 0) return;
        double damping = 2 * dampingRatio * Math.Sqrt(stiffness);
        int steps = Math.Max(1, (int)Math.Ceiling(seconds / MaxStep));
        double h = seconds / steps;
        for (int i = 0; i < steps; i++)
        {
            double accel = -stiffness * (Value - target) - damping * Velocity;
            Velocity += accel * h;
            Value += Velocity * h;
        }
    }

    /// <summary>Close enough to the target and slow enough that it would not visibly move any more.</summary>
    public readonly bool Rests(double target, double tolerance = 0.25, double speed = 4)
        => Math.Abs(Value - target) < tolerance && Math.Abs(Velocity) < speed;

    public void Snap(double value)
    {
        Value = value;
        Velocity = 0;
    }

    /// <summary>Moves a plain value part of the way to a target, the part a time constant (in seconds) gives.</summary>
    public static double Approach(double value, double target, double seconds, double timeConstant)
        => timeConstant <= 0 ? target : value + (target - value) * (1 - Math.Exp(-seconds / timeConstant));
}
