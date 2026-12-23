using DockHub.Core.Design;

namespace DockHub.Core.Motion;

/// <summary>
/// The droplet of 1.x's Liquid Glass: it flows under the item the pointer is on, on springs, so it overshoots and
/// wobbles into place, stretches as it moves and swells as it forms; a smaller drop trails it, joined by a gooey neck,
/// and light on it leans toward the pointer. Only numbers here; the dock draws them.
/// </summary>
public sealed class LiquidDrop
{
    private static SpringSpec Of(double stiffness, double ratio) => new(stiffness, 2 * ratio * Math.Sqrt(stiffness));

    private static readonly SpringSpec Move = Of(420, 0.56), Size = Of(520, 0.4), Tail = Of(170, 0.9), Light = Of(160, 0.9), Calm = Of(900, 1);

    /// <summary>The trailing drop's size against the droplet's.</summary>
    private const double TailRatio = 0.6;

    private Spring _x, _y, _w, _h, _tailX, _tailY, _shineX = new(0.5), _shineY = new(0.25);
    private (double X, double Y, double W, double H) _goal;
    private double _wanted;

    public double X => _x.Value;
    public double Y => _y.Value;
    public double TailX => _tailX.Value;
    public double TailY => _tailY.Value;
    public double ShineX => _shineX.Value;
    public double ShineY => _shineY.Value;
    public double Opacity { get; private set; }

    /// <summary>False while there is no droplet: the next item the pointer meets grows one in place.</summary>
    public bool Formed { get; private set; }

    /// <summary>Pressed into the glass: wider and flatter until let go.</summary>
    public bool Pressed { get; private set; }

    /// <summary>The item to lie under (its center and size), or null to dry up. Call again as the item moves or grows.</summary>
    public void Aim((double X, double Y, double W, double H)? goal, MotionLevel level)
    {
        _wanted = goal is null ? 0 : 1;
        if (goal is not { } g) return;
        _goal = g;
        if (Formed && Opacity >= 0.05) return;
        // The first item the pointer meets: a drop forms right there, small, and swells to the item's size.
        double start = level == MotionLevel.Full ? 0.55 : 1;
        (_x, _y, _w, _h) = (new Spring(g.X), new Spring(g.Y), new Spring(g.W * start), new Spring(g.H * start));
        (_tailX, _tailY) = (new Spring(g.X), new Spring(g.Y));
        (_shineX, _shineY) = (new Spring(0.5), new Spring(0.25));
        Formed = true;
    }

    public void Press()
    {
        if (Formed && _wanted > 0) Pressed = true;
    }

    /// <summary>Let go: it springs back past its size and wobbles, like a drop that was pushed.</summary>
    public void Release(MotionLevel level)
    {
        if (!Pressed) return;
        Pressed = false;
        if (level != MotionLevel.Full) return;
        _h.Velocity += 240;
        _w.Velocity -= 150;
    }

    /// <summary>One frame; <paramref name="pointer"/> is where the light leans to. False once it rests.</summary>
    public bool Step(double dt, MotionLevel level, (double X, double Y)? pointer)
    {
        if (!Formed)
        {
            Opacity = 0;
            return false;
        }
        (_x.Target, _y.Target) = (_goal.X, _goal.Y);
        (_w.Target, _h.Target) = Pressed && _wanted > 0 ? (_goal.W * 1.08, _goal.H * 0.84) : (_goal.W, _goal.H);
        (_shineX.Target, _shineY.Target) = (0.5, 0.25);
        if (pointer is { } p && _w.Value > 1 && _h.Value > 1)
        {
            _shineX.Target = 0.5 + 0.7 * Math.Clamp((p.X - _x.Value) / _w.Value, -0.5, 0.5);
            _shineY.Target = 0.25 + 0.35 * Math.Clamp((p.Y - _y.Value) / _h.Value, -0.5, 0.5);
        }

        bool moving = false;
        if (level == MotionLevel.Off)
        {
            _x.Snap(); _y.Snap(); _w.Snap(); _h.Snap(); _shineX.Snap(); _shineY.Snap();
            FollowAtOnce();
            Opacity = _wanted;
        }
        else
        {
            bool calm = level == MotionLevel.Reduced;
            moving |= _x.Step(calm ? Calm : Move, dt, 0.05);
            moving |= _y.Step(calm ? Calm : Move, dt, 0.05);
            moving |= _w.Step(calm ? Calm : Size, dt, 0.05);
            moving |= _h.Step(calm ? Calm : Size, dt, 0.05);
            moving |= _shineX.Step(Light, dt, 0.002);
            moving |= _shineY.Step(Light, dt, 0.002);
            if (calm) FollowAtOnce();
            else
            {
                (_tailX.Target, _tailY.Target) = (_x.Value, _y.Value);
                moving |= _tailX.Step(Tail, dt, 0.05);
                moving |= _tailY.Step(Tail, dt, 0.05);
                HoldTail();
            }
            double pace = _wanted > Opacity ? 0.06 : 0.11;
            Opacity += (_wanted - Opacity) * (1 - Math.Exp(-dt / pace));
            if (Math.Abs(Opacity - _wanted) < 0.01) Opacity = _wanted;
            else moving = true;
        }
        if (_wanted == 0 && Opacity == 0)
        {
            Formed = Pressed = false;
            return false;
        }
        return moving;
    }

    private void FollowAtOnce() => (_tailX, _tailY) = (new Spring(_x.Value), new Spring(_y.Value));

    /// <summary>The size as drawn: with squash and stretch, longer the way it moves and thinner across, about the same amount of liquid.</summary>
    public (double W, double H) Body(MotionLevel level)
    {
        double w = Math.Max(0, _w.Value), h = Math.Max(0, _h.Value);
        if (level != MotionLevel.Full) return (w, h);
        double sx = 1 + Math.Min(Math.Abs(_x.Velocity) / 2200, 0.3);
        double sy = 1 + Math.Min(Math.Abs(_y.Velocity) / 2200, 0.3);
        return (w * sx / Math.Sqrt(sy), h * sy / Math.Sqrt(sx));
    }

    /// <summary>The trailing drop's radius and the neck that joins it; null while it sits inside the droplet.</summary>
    public (double Radius, Metaball.Neck? Neck)? Trail()
    {
        var (w, h) = Body(MotionLevel.Full);
        double r1 = Math.Min(w, h) / 2;
        var (cx, cy) = Cap(w, h);
        double d = Distance(_tailX.Value - cx, _tailY.Value - cy);
        if (d < 1 || r1 <= 1) return null;
        // The further it trails, the more it thins out.
        double r2 = r1 * TailRatio * (1 - 0.3 * Math.Min(1, d / (r1 * 2.5)));
        if (d + r2 <= r1) return null;
        return (r2, Metaball.Bridge(cx, cy, r1, _tailX.Value, _tailY.Value, r2));
    }

    /// <summary>The trailing drop stays joined: past the furthest the neck reaches it is dragged along.</summary>
    private void HoldTail()
    {
        var (w, h) = Body(MotionLevel.Full);
        double reach = Math.Min(w, h) / 2 * 1.7;
        if (reach <= 0) return;
        var (cx, cy) = Cap(w, h);
        double dx = _tailX.Value - cx, dy = _tailY.Value - cy, d = Distance(dx, dy);
        if (d <= reach) return;
        (_tailX.Value, _tailY.Value) = (cx + dx / d * reach, cy + dy / d * reach);
        (_tailX.Velocity, _tailY.Velocity) = (_x.Velocity, _y.Velocity);
    }

    /// <summary>The center of the droplet's rounded end nearest the trailing drop: the neck grows from its back, not its middle.</summary>
    private (double X, double Y) Cap(double w, double h)
    {
        double r = Math.Min(w, h) / 2, spanX = Math.Max(0, w / 2 - r), spanY = Math.Max(0, h / 2 - r);
        return (Math.Clamp(_tailX.Value, _x.Value - spanX, _x.Value + spanX), Math.Clamp(_tailY.Value, _y.Value - spanY, _y.Value + spanY));
    }

    private static double Distance(double x, double y) => Math.Sqrt(x * x + y * y);
}
