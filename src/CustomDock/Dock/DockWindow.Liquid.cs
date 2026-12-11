using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using CustomDock.Controls;
using CustomDock.Core;
using WEllipse = System.Windows.Shapes.Ellipse;
using WPoint = System.Windows.Point;
using WRect = System.Windows.Rect;

namespace CustomDock.Dock;

/// <summary>
/// Liquid Glass on the dock, which moves like liquid:
/// <list type="bullet">
/// <item>a droplet of glass flows under the item the pointer is on, on springs, so it overshoots and wobbles into
/// place, stretches as it moves and swells as it forms;</item>
/// <item>a smaller drop trails it, joined by a gooey neck, and catches up when the droplet stops;</item>
/// <item>light on the droplet and a glint along the rim follow the pointer, and a sweep of light crosses the glass
/// as the pointer comes in;</item>
/// <item>pressing squashes the droplet into the glass and sends a ripple out; it springs back on release.</item>
/// </list>
/// Real refraction of the screen behind the dock (opt-in) is in DockWindow.Refraction.cs.
/// </summary>
public partial class DockWindow
{
    // Springs (stiffness in 1/s², damping ratio): the droplet's place overshoots a little, its size more, its tail
    // follows lazily and the glint glides.
    private const double MoveStiffness = 420, MoveDamping = 0.56;
    private const double SizeStiffness = 520, SizeDamping = 0.4;
    private const double TailStiffness = 170, TailDamping = 0.9;
    private const double GlintStiffness = 190, GlintDamping = 0.85;
    private const double ShineStiffness = 160, ShineDamping = 0.9;
    private const double CalmStiffness = 900;

    /// <summary>The trailing drop's size against the droplet's.</summary>
    private const double TailRatio = 0.6;
    private const double DropletInset = 3;
    private const double GlintLength = 150, GlintThickness = 1.5;

    private bool _liquidTracking;
    private FrameworkElement? _dropletTarget;
    /// <summary>False while there is no droplet on the dock: the next item the pointer meets grows one in place.</summary>
    private bool _dropletFormed;
    private (double X, double Y, double W, double H) _dropletGoal;
    private SpringValue _dropX, _dropY, _dropW, _dropH, _tailX, _tailY, _glintPos, _shineX, _shineY;
    private double _dropOpacity, _glintOpacity;
    private WPoint? _liquidPointer;
    private bool _liquidPressed;
    private bool _liquidFrames;
    private TimeSpan _lastLiquidFrame;
    private DateTime _lastSweep;
    private bool? _glintVertical;
    private RadialGradientBrush? _shineBrush;
    private int _ripples;
    private MouseButtonEventHandler? _liquidPress, _liquidRelease;

    private bool LiquidOn => ThemeManager.IsLiquid && _surface.Backdrop != BackdropKind.Solid;

    /// <summary>Turns the material's parts on or off after a theme, backdrop or layout change.</summary>
    private void UpdateLiquid()
    {
        bool on = LiquidOn;
        LiquidLayer.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on && !_liquidTracking)
        {
            _liquidTracking = true;
            _liquidPress ??= OnLiquidPress;
            _liquidRelease ??= (_, _) => ReleaseLiquidPress();
            Root.MouseMove += OnLiquidMouseMove;
            Root.MouseEnter += OnLiquidMouseEnter;
            Root.MouseLeave += OnLiquidMouseLeave;
            Root.SizeChanged += OnLiquidSizeChanged;
            Root.AddHandler(PreviewMouseLeftButtonDownEvent, _liquidPress, handledEventsToo: true);
            Root.AddHandler(PreviewMouseLeftButtonUpEvent, _liquidRelease, handledEventsToo: true);
        }
        else if (!on && _liquidTracking)
        {
            _liquidTracking = false;
            Root.MouseMove -= OnLiquidMouseMove;
            Root.MouseEnter -= OnLiquidMouseEnter;
            Root.MouseLeave -= OnLiquidMouseLeave;
            Root.SizeChanged -= OnLiquidSizeChanged;
            Root.RemoveHandler(PreviewMouseLeftButtonDownEvent, _liquidPress);
            Root.RemoveHandler(PreviewMouseLeftButtonUpEvent, _liquidRelease);
            ResetLiquid();
        }
        if (on)
        {
            StyleGlints();
            ClipLiquidLayer();
        }
        UpdateRefraction();
    }

    private void ResetLiquid()
    {
        StopLiquidFrames();
        _dropletTarget = null;
        _dropletFormed = false;
        _liquidPointer = null;
        _liquidPressed = false;
        _dropOpacity = _glintOpacity = 0;
        DropletPath.Opacity = DropletShine.Opacity = 0;
        Glint.Opacity = GlintEcho.Opacity = GlintGlow.Opacity = 0;
        LiquidSweep.Opacity = 0;
        for (int i = LiquidLayer.Children.Count - 1; i >= 0; i--)
        {
            if (LiquidLayer.Children[i] is WEllipse { Tag: "ripple" } ring) LiquidLayer.Children.RemoveAt(i);
        }
        _ripples = 0;
    }

    // ---- Pointer -------------------------------------------------------------------------------------------------

    private void OnLiquidMouseMove(object sender, MouseEventArgs e)
    {
        _liquidPointer = e.GetPosition(LiquidLayer);
        var over = e.OriginalSource as DependencyObject;
        FrameworkElement? target = _editing ? null
            : (FrameworkElement?)FindAncestor<AppButton>(over) ?? FindAncestor<GroupItemView>(over);
        SetDropletTarget(target);
        // The magnifier moves items while the pointer moves, and the light follows the pointer: keep drawing.
        StartLiquidFrames();
    }

    private void OnLiquidMouseEnter(object sender, MouseEventArgs e)
    {
        var at = e.GetPosition(LiquidLayer);
        _liquidPointer = at;
        if (_glintOpacity < 0.05) _glintPos.Snap(IsVertical ? at.Y : at.X);
        PlaySweep(at);
        StartLiquidFrames();
    }

    private void OnLiquidMouseLeave(object sender, MouseEventArgs e)
    {
        _liquidPointer = null;
        _liquidPressed = false;
        SetDropletTarget(null);
        StartLiquidFrames();
    }

    private void OnLiquidSizeChanged(object sender, SizeChangedEventArgs e) => ClipLiquidLayer();

    private void SetDropletTarget(FrameworkElement? target)
    {
        if (ReferenceEquals(target, _dropletTarget)) return;
        _dropletTarget = target;
        if (target is not null && (!_dropletFormed || _dropOpacity < 0.05) && TargetRect(target) is { } rect)
        {
            // The first item the pointer meets: a drop forms right there, small, and swells to the item's size.
            var goal = DropletGoal(rect);
            _dropletGoal = goal;
            double start = Motion.IsReduced ? 1 : 0.55;
            _dropX.Snap(goal.X);
            _dropY.Snap(goal.Y);
            _dropW.Snap(goal.W * start);
            _dropH.Snap(goal.H * start);
            _tailX.Snap(goal.X);
            _tailY.Snap(goal.Y);
            _shineX.Snap(0.5);
            _shineY.Snap(0.25);
            _dropletFormed = true;
        }
        StartLiquidFrames();
    }

    private void OnLiquidPress(object sender, MouseButtonEventArgs e)
    {
        if (_editing || _dropletTarget is null || !_dropletFormed) return;
        _liquidPressed = true;
        StartLiquidFrames();
        if (!Motion.IsReduced) Ripple(e.GetPosition(LiquidLayer));
    }

    private void ReleaseLiquidPress()
    {
        if (!_liquidPressed) return;
        _liquidPressed = false;
        // Let go: it springs back past its size and wobbles, like a drop that was pushed.
        if (!Motion.IsReduced)
        {
            _dropH.Velocity += 240;
            _dropW.Velocity -= 150;
        }
        StartLiquidFrames();
    }

    // ---- Frames --------------------------------------------------------------------------------------------------

    private void StartLiquidFrames()
    {
        if (_liquidFrames || !_liquidTracking) return;
        _liquidFrames = true;
        _lastLiquidFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnLiquidFrame;
    }

    private void StopLiquidFrames()
    {
        if (!_liquidFrames) return;
        _liquidFrames = false;
        CompositionTarget.Rendering -= OnLiquidFrame;
    }

    /// <summary>Steps every spring by the time since the last frame, draws, and stops once nothing moves.</summary>
    private void OnLiquidFrame(object? sender, EventArgs e)
    {
        var now = e is RenderingEventArgs r ? r.RenderingTime : TimeSpan.Zero;
        if (now == _lastLiquidFrame && now != TimeSpan.Zero) return; // raised more than once for the same frame
        double dt = _lastLiquidFrame == TimeSpan.Zero ? 1 / 60.0 : Math.Clamp((now - _lastLiquidFrame).TotalSeconds, 0.001, 0.05);
        _lastLiquidFrame = now;

        var level = Motion.Level;
        bool still = StepDroplet(dt, level);
        still &= StepGlint(dt, level);
        DrawDroplet(level);
        DrawGlint();
        if (still) StopLiquidFrames();
    }

    private bool StepDroplet(double dt, MotionLevel level)
    {
        double targetOpacity = 0;
        if (_dropletTarget is { IsVisible: true } target && TargetRect(target) is { } rect)
        {
            targetOpacity = 1;
            _dropletGoal = DropletGoal(rect);
        }
        if (!_dropletFormed)
        {
            _dropOpacity = 0;
            return true;
        }

        var (gx, gy, gw, gh) = _dropletGoal;
        if (_liquidPressed && targetOpacity > 0)
        {
            // Pressed into the glass: wider and flatter.
            gw *= 1.08;
            gh *= 0.84;
        }

        // Where on the droplet the light falls: mostly its top, leaning towards the pointer.
        double shineX = 0.5, shineY = 0.25;
        if (_liquidPointer is { } p && _dropW.Value > 1 && _dropH.Value > 1)
        {
            shineX = 0.5 + 0.7 * (Math.Clamp((p.X - _dropX.Value) / _dropW.Value, -0.5, 0.5));
            shineY = 0.25 + 0.35 * (Math.Clamp((p.Y - _dropY.Value) / _dropH.Value, -0.5, 0.5));
        }

        if (level == MotionLevel.Off)
        {
            _dropX.Snap(gx);
            _dropY.Snap(gy);
            _dropW.Snap(gw);
            _dropH.Snap(gh);
            _tailX.Snap(gx);
            _tailY.Snap(gy);
            _shineX.Snap(shineX);
            _shineY.Snap(shineY);
            _dropOpacity = targetOpacity;
        }
        else
        {
            bool calm = level == MotionLevel.Reduced;
            _dropX.Step(gx, calm ? CalmStiffness : MoveStiffness, calm ? 1 : MoveDamping, dt);
            _dropY.Step(gy, calm ? CalmStiffness : MoveStiffness, calm ? 1 : MoveDamping, dt);
            _dropW.Step(gw, calm ? CalmStiffness : SizeStiffness, calm ? 1 : SizeDamping, dt);
            _dropH.Step(gh, calm ? CalmStiffness : SizeStiffness, calm ? 1 : SizeDamping, dt);
            if (calm)
            {
                _tailX.Snap(_dropX.Value);
                _tailY.Snap(_dropY.Value);
            }
            else
            {
                _tailX.Step(_dropX.Value, TailStiffness, TailDamping, dt);
                _tailY.Step(_dropY.Value, TailStiffness, TailDamping, dt);
                HoldTail();
            }
            _shineX.Step(shineX, ShineStiffness, ShineDamping, dt);
            _shineY.Step(shineY, ShineStiffness, ShineDamping, dt);
            _dropOpacity = SpringValue.Approach(_dropOpacity, targetOpacity, dt, targetOpacity > _dropOpacity ? 0.06 : 0.11);
        }

        bool still = Math.Abs(_dropOpacity - targetOpacity) < 0.01
                     && Math.Abs(_tailX.Value - _dropX.Value) < 0.3 && Math.Abs(_tailY.Value - _dropY.Value) < 0.3
                     && (targetOpacity == 0 || (_dropX.Rests(gx) && _dropY.Rests(gy) && _dropW.Rests(gw) && _dropH.Rests(gh)
                                                && _shineX.Rests(shineX, 0.01, 0.05) && _shineY.Rests(shineY, 0.01, 0.05)));
        if (still)
        {
            _dropOpacity = targetOpacity;
            if (targetOpacity == 0) _dropletFormed = false;
        }
        return still;
    }

    /// <summary>
    /// The trailing drop stays joined: past the furthest the neck reaches from the droplet's back, it is dragged along.
    /// </summary>
    private void HoldTail()
    {
        var (w, h) = DropletBody(MotionLevel.Full);
        double r1 = Math.Min(w, h) / 2;
        if (r1 <= 0) return;
        var (cx, cy) = DropletCap(w, h);
        double reach = r1 * 1.7;
        double dx = _tailX.Value - cx, dy = _tailY.Value - cy;
        double d = Math.Sqrt(dx * dx + dy * dy);
        if (d <= reach || d <= 0) return;
        _tailX.Value = cx + dx / d * reach;
        _tailY.Value = cy + dy / d * reach;
        _tailX.Velocity = _dropX.Velocity;
        _tailY.Velocity = _dropY.Velocity;
    }

    /// <summary>The droplet's size as drawn: with squash and stretch, longer the way it moves and thinner across.</summary>
    private (double W, double H) DropletBody(MotionLevel level)
    {
        double w = Math.Max(0, _dropW.Value), h = Math.Max(0, _dropH.Value);
        if (level != MotionLevel.Full) return (w, h);
        // About the same amount of liquid however it stretches.
        double sx = 1 + Math.Min(Math.Abs(_dropX.Velocity) / 2200, 0.3);
        double sy = 1 + Math.Min(Math.Abs(_dropY.Velocity) / 2200, 0.3);
        return (w * sx / Math.Sqrt(sy), h * sy / Math.Sqrt(sx));
    }

    /// <summary>
    /// The centre of the droplet's rounded end nearest the trailing drop: the neck grows from there, the back of the
    /// droplet, rather than its middle.
    /// </summary>
    private (double X, double Y) DropletCap(double w, double h)
    {
        double r = Math.Min(w, h) / 2;
        double spanX = Math.Max(0, w / 2 - r), spanY = Math.Max(0, h / 2 - r);
        return (Math.Clamp(_tailX.Value, _dropX.Value - spanX, _dropX.Value + spanX),
                Math.Clamp(_tailY.Value, _dropY.Value - spanY, _dropY.Value + spanY));
    }

    private bool StepGlint(double dt, MotionLevel level)
    {
        double targetOpacity = _liquidPointer is null ? 0 : 1;
        double goal = _liquidPointer is { } p ? (IsVertical ? p.Y : p.X) : _glintPos.Value;
        if (level == MotionLevel.Off)
        {
            _glintPos.Snap(goal);
            _glintOpacity = targetOpacity;
            return true;
        }
        _glintPos.Step(goal, GlintStiffness, GlintDamping, dt);
        _glintOpacity = SpringValue.Approach(_glintOpacity, targetOpacity, dt, targetOpacity > _glintOpacity ? 0.12 : 0.25);
        bool still = Math.Abs(_glintOpacity - targetOpacity) < 0.01 && (targetOpacity == 0 || _glintPos.Rests(goal));
        if (still) _glintOpacity = targetOpacity;
        return still;
    }

    // ---- Drawing -------------------------------------------------------------------------------------------------

    private void DrawDroplet(MotionLevel level)
    {
        DropletPath.Opacity = DropletShine.Opacity = _dropOpacity;
        if (_dropOpacity <= 0.002) return;

        var (w, h) = DropletBody(level);
        bool liquid = level == MotionLevel.Full;
        double radius = Math.Min(w, h) * 0.4;
        var body = new RectangleGeometry(new WRect(_dropX.Value - w / 2, _dropY.Value - h / 2, w, h), radius, radius);
        body.Freeze();

        Geometry shape = body;
        if (liquid && TailShape(w, h) is { } tail)
        {
            shape = Geometry.Combine(body, tail.Blob, GeometryCombineMode.Union, null);
            if (tail.Neck is not null) shape = Geometry.Combine(shape, tail.Neck, GeometryCombineMode.Union, null);
            shape.Freeze();
        }
        DropletPath.Data = shape;
        DropletShine.Data = body;

        if (_shineBrush is null)
        {
            _shineBrush = new RadialGradientBrush
            {
                RadiusX = 0.75,
                RadiusY = 0.85,
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0x5C, 0xFF, 0xFF, 0xFF), 0),
                    new GradientStop(Color.FromArgb(0x17, 0xFF, 0xFF, 0xFF), 0.5),
                    new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1),
                },
            };
            DropletShine.Fill = _shineBrush;
        }
        var centre = new WPoint(_shineX.Value, _shineY.Value);
        _shineBrush.Center = centre;
        _shineBrush.GradientOrigin = new WPoint(centre.X - 0.08, centre.Y - 0.1);
    }

    /// <summary>The trailing drop and the neck that joins it to the droplet; null while it sits inside the droplet.</summary>
    private (Geometry Blob, Geometry? Neck)? TailShape(double w, double h)
    {
        double r1 = Math.Min(w, h) / 2;
        var (cx, cy) = DropletCap(w, h);
        double dx = _tailX.Value - cx, dy = _tailY.Value - cy;
        double d = Math.Sqrt(dx * dx + dy * dy);
        if (d < 1 || r1 <= 1) return null;
        // The further it trails, the more it thins out.
        double r2 = r1 * TailRatio * (1 - 0.3 * Math.Min(1, d / (r1 * 2.5)));
        if (d + r2 <= r1) return null; // still inside the droplet's end
        var blob = new EllipseGeometry(new WPoint(_tailX.Value, _tailY.Value), r2, r2);
        blob.Freeze();
        if (Metaball.Bridge(cx, cy, r1, _tailX.Value, _tailY.Value, r2) is not { } n) return (blob, null);

        var neck = new StreamGeometry();
        using (var c = neck.Open())
        {
            c.BeginFigure(Pt(n.P1), isFilled: true, isClosed: true);
            c.BezierTo(Pt(n.H1), Pt(n.H3), Pt(n.P3), isStroked: true, isSmoothJoin: true);
            c.LineTo(Pt(n.P4), isStroked: true, isSmoothJoin: true);
            c.BezierTo(Pt(n.H4), Pt(n.H2), Pt(n.P2), isStroked: true, isSmoothJoin: true);
        }
        neck.Freeze();
        return (blob, neck);

        static WPoint Pt(Metaball.Point2 p) => new(p.X, p.Y);
    }

    /// <summary>
    /// The glint: a bright streak on the rim facing away from the screen edge where the light catches it near the
    /// pointer, a soft glow under it, and a fainter echo on the far rim.
    /// </summary>
    private void DrawGlint()
    {
        Glint.Opacity = _glintOpacity;
        GlintGlow.Opacity = _glintOpacity;
        GlintEcho.Opacity = _glintOpacity * 0.45;
        if (_glintOpacity <= 0.002) return;

        double width = LiquidLayer.ActualWidth, height = LiquidLayer.ActualHeight;
        double at = _glintPos.Value;
        bool vertical = IsVertical;
        // The free rim: the top of a dock at the bottom of the screen, the right side of one on the left, and so on.
        bool nearSide = _surface.Edge is DockEdge.Bottom or DockEdge.Right;
        if (!vertical)
        {
            double y = nearSide ? 0 : height - GlintThickness;
            Place(Glint, at - GlintLength / 2, y);
            Place(GlintEcho, at - GlintLength * 0.4, nearSide ? height - GlintThickness : 0);
            Place(GlintGlow, at - GlintGlow.Width / 2, (nearSide ? 0 : height) - GlintGlow.Height / 2);
        }
        else
        {
            double x = nearSide ? 0 : width - GlintThickness;
            Place(Glint, x, at - GlintLength / 2);
            Place(GlintEcho, nearSide ? width - GlintThickness : 0, at - GlintLength * 0.4);
            Place(GlintGlow, (nearSide ? 0 : width) - GlintGlow.Width / 2, at - GlintGlow.Height / 2);
        }

        static void Place(UIElement element, double left, double top)
        {
            Canvas.SetLeft(element, left);
            Canvas.SetTop(element, top);
        }
    }

    /// <summary>Sizes and paints the glint for the dock's direction; a no-op unless that changed.</summary>
    private void StyleGlints()
    {
        bool vertical = IsVertical;
        if (_glintVertical == vertical) return;
        _glintVertical = vertical;

        var along = vertical ? (new WPoint(0, 0), new WPoint(0, 1)) : (new WPoint(0, 0), new WPoint(1, 0));
        Brush Streak(byte peak)
        {
            var brush = new LinearGradientBrush
            {
                StartPoint = along.Item1,
                EndPoint = along.Item2,
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0, 0xFF, 0xFF, 0xFF), 0),
                    new GradientStop(Color.FromArgb(peak, 0xFF, 0xFF, 0xFF), 0.5),
                    new GradientStop(Color.FromArgb(0, 0xFF, 0xFF, 0xFF), 1),
                },
            };
            brush.Freeze();
            return brush;
        }

        Glint.Fill = Streak(0xE6);
        GlintEcho.Fill = Streak(0x8C);
        Glint.Width = GlintEcho.Width = vertical ? GlintThickness : GlintLength;
        Glint.Height = GlintEcho.Height = vertical ? GlintLength : GlintThickness;
        GlintEcho.Width = vertical ? GlintThickness : GlintLength * 0.8;
        GlintEcho.Height = vertical ? GlintLength * 0.8 : GlintThickness;

        var glow = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF), 0),
                new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1),
            },
        };
        glow.Freeze();
        GlintGlow.Fill = glow;
        GlintGlow.Width = vertical ? 36 : 190;
        GlintGlow.Height = vertical ? 190 : 36;
    }

    /// <summary>Clips the liquid to the glass, rounded like a floating dock.</summary>
    private void ClipLiquidLayer()
    {
        double w = Root.ActualWidth, h = Root.ActualHeight;
        if (w <= 0 || h <= 0)
        {
            LiquidLayer.Clip = null;
            return;
        }
        double r = _surface.Layout == DockLayout.Floating ? 8 : 0;
        var clip = new RectangleGeometry(new WRect(0, 0, w, h), r, r);
        clip.Freeze();
        LiquidLayer.Clip = clip;
    }

    // ---- One-off effects -----------------------------------------------------------------------------------------

    /// <summary>A band of light crosses the glass as the pointer comes in, from the side it came in on.</summary>
    private void PlaySweep(WPoint from)
    {
        if (Motion.IsReduced || (DateTime.UtcNow - _lastSweep).TotalSeconds < 1.6) return;
        double w = LiquidLayer.ActualWidth, h = LiquidLayer.ActualHeight;
        if (w <= 0 || h <= 0) return;
        _lastSweep = DateTime.UtcNow;

        bool vertical = IsVertical;
        double length = vertical ? h : w, across = vertical ? w : h;
        double band = Math.Max(60, across * 1.4);
        bool backwards = (vertical ? from.Y : from.X) > length / 2;

        var shift = new TranslateTransform();
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new WPoint(0, 0),
            EndPoint = vertical ? new WPoint(across, band) : new WPoint(band, across),
            Transform = shift,
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0, 0xFF, 0xFF, 0xFF), 0),
                new GradientStop(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF), 0.45),
                new GradientStop(Color.FromArgb(0x44, 0xFF, 0xFF, 0xFF), 0.5),
                new GradientStop(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF), 0.55),
                new GradientStop(Color.FromArgb(0, 0xFF, 0xFF, 0xFF), 1),
            },
        };
        LiquidSweep.Width = w;
        LiquidSweep.Height = h;
        LiquidSweep.Fill = brush;
        Canvas.SetLeft(LiquidSweep, 0);
        Canvas.SetTop(LiquidSweep, 0);
        LiquidSweep.Opacity = 1;

        double start = -band - across, end = length + across;
        if (backwards) (start, end) = (end, start);
        var travel = new DoubleAnimation(start, end, TimeSpan.FromMilliseconds(950))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
        };
        travel.Completed += (_, _) =>
        {
            if (ReferenceEquals(LiquidSweep.Fill, brush)) LiquidSweep.Opacity = 0;
        };
        shift.BeginAnimation(vertical ? TranslateTransform.YProperty : TranslateTransform.XProperty, travel);
    }

    /// <summary>A ring of light spreads from where the pointer pressed, over the droplet, and fades.</summary>
    private void Ripple(WPoint at)
    {
        double size = Math.Max(_dropW.Value, _dropH.Value) * 1.9;
        if (size < 8 || _ripples >= 4) return;

        var fill = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.55),
                new GradientStop(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF), 0.92),
                new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1),
            },
        };
        fill.Freeze();
        var scale = new ScaleTransform(0.2, 0.2);
        var ring = new WEllipse
        {
            Tag = "ripple",
            Width = size,
            Height = size,
            Fill = fill,
            StrokeThickness = 1.3,
            Opacity = 0,
            IsHitTestVisible = false,
            RenderTransformOrigin = new WPoint(0.5, 0.5),
            RenderTransform = scale,
        };
        ring.SetResourceReference(Shape.StrokeProperty, "LiquidRimBrush");
        Canvas.SetLeft(ring, at.X - size / 2);
        Canvas.SetTop(ring, at.Y - size / 2);
        LiquidLayer.Children.Insert(LiquidLayer.Children.IndexOf(DropletShine) + 1, ring);
        _ripples++;

        var duration = TimeSpan.FromMilliseconds(650);
        var grow = new DoubleAnimation(0.2, 1, duration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        var fade = new DoubleAnimationUsingKeyFrames { Duration = duration };
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.9, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(70))));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(duration), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
        fade.Completed += (_, _) =>
        {
            if (LiquidLayer.Children.Contains(ring))
            {
                LiquidLayer.Children.Remove(ring);
                _ripples--;
            }
        };
        ring.BeginAnimation(OpacityProperty, fade);
    }

    // ---- Geometry ------------------------------------------------------------------------------------------------

    /// <summary>The droplet's centre and size for an item's box: a little inside it.</summary>
    private static (double X, double Y, double W, double H) DropletGoal(WRect rect)
        => (rect.X + rect.Width / 2, rect.Y + rect.Height / 2,
            Math.Max(0, rect.Width - DropletInset * 2), Math.Max(0, rect.Height - DropletInset * 2));

    /// <summary>The item's box on the dock right now, with the dock's scale and the magnifier's growth.</summary>
    private WRect? TargetRect(FrameworkElement target)
    {
        try
        {
            if (!target.IsVisible || PresentationSource.FromVisual(target) is null) return null;
            return target.TransformToAncestor(Root).TransformBounds(new WRect(0, 0, target.ActualWidth, target.ActualHeight));
        }
        catch (InvalidOperationException)
        {
            return null; // left the dock (rebuilt) between frames
        }
    }
}
