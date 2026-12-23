using System.Numerics;
using DockHub.Core.Design;
using DockHub.Core.Motion;
using DockHub.Core.Settings;
using DockHub.UI.Design;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace DockHub.Dock;

/// <summary>
/// 1.x's liquid on the shaped glass: a droplet flows under the icon the pointer is on (DockHub.Core.Motion.LiquidDrop),
/// a glint runs along the rim with the pointer, a sweep of light crosses the glass as the pointer comes in, and
/// pressing squashes the droplet and sends a ripple out. It is made when the pointer first comes and draws nothing at rest.
/// </summary>
internal sealed partial class DockWindow
{
    private const double GlintLength = 150, GlintThickness = 1.5;
    private static readonly SpringSpec GlintSpring = new(190, 2 * 0.85 * Math.Sqrt(190));

    private readonly LiquidDrop _drop = new();
    private Spring _glint;
    private double _glintOpacity;
    private Liquid? _liquid;
    private DateTime _lastSweep;
    private int _ripples;

    /// <summary>The liquid's elements, in the window's coordinates and clipped to the bar.</summary>
    private sealed class Liquid
    {
        public readonly Canvas Layer = new() { IsHitTestVisible = false };
        public readonly Microsoft.UI.Xaml.Shapes.Path Drop = new() { Opacity = 0 };
        public readonly Rectangle Shine = new() { Opacity = 0, StrokeThickness = 1.2 };
        public readonly Rectangle Glint = new() { Opacity = 0 }, Echo = new() { Opacity = 0 };
        public readonly Ellipse Glow = new() { Opacity = 0 };
        public readonly RadialGradientBrush Light = new() { RadiusX = 0.75, RadiusY = 0.85 };
        public RectangleClip? Clip;
        public bool? Vertical;
        public bool? Dark;
    }

    private bool LiquidOn => Glass == GlassKind.Shaped;

    /// <summary>Motion as chosen, calmer while saving power.</summary>
    private MotionLevel LiquidMotion => Motion == MotionLevel.Full && !_host.PowerProfile.DecorativeMotion ? MotionLevel.Reduced : Motion;

    private void HookLiquid()
    {
        _hitArea.PointerPressed += (_, e) =>
        {
            if (_liquid is null || !_drop.Formed || !e.GetCurrentPoint(_root).Properties.IsLeftButtonPressed) return;
            _drop.Press();
            if (LiquidMotion == MotionLevel.Full) Ripple(e.GetCurrentPoint(_root).Position);
            Animate();
        };
        _hitArea.PointerReleased += (_, _) => LetGo();
        _hitArea.PointerCanceled += (_, _) => LetGo();
        _hitArea.PointerCaptureLost += (_, _) => LetGo();

        void LetGo()
        {
            if (!_drop.Pressed) return;
            _drop.Release(LiquidMotion);
            Animate();
        }
    }

    /// <summary>The pointer came to, or moved over, the dock.</summary>
    private void FlowLiquid(bool entered)
    {
        if (!LiquidOn)
        {
            if (_liquid is not null) DropLiquid();
            return;
        }
        var liquid = _liquid ??= MakeLiquid();
        StyleLiquid(liquid);
        if (entered)
        {
            if (_glintOpacity < 0.05) _glint = new Spring(_pointer);
            Sweep(liquid);
        }
        Animate();
    }

    private Liquid MakeLiquid()
    {
        var liquid = new Liquid();
        foreach (var element in new UIElement[] { liquid.Drop, liquid.Shine, liquid.Glow, liquid.Glint, liquid.Echo }) liquid.Layer.Children.Add(element);
        liquid.Light.GradientStops.Add(Stop(0x5CFFFFFF, 0));
        liquid.Light.GradientStops.Add(Stop(0x17FFFFFF, 0.5));
        liquid.Light.GradientStops.Add(Stop(0x00FFFFFF, 1));
        liquid.Shine.Fill = liquid.Light;
        // Under the items, over the glass.
        _root.Children.Insert(_root.Children.IndexOf(_tintHost) + 1, liquid.Layer);
        var visual = ElementCompositionPreview.GetElementVisual(liquid.Layer);
        visual.Clip = liquid.Clip = visual.Compositor.CreateRectangleClip();
        return liquid;
    }

    /// <summary>Another glass was chosen: the liquid goes.</summary>
    private void DropLiquid()
    {
        if (_liquid is null) return;
        _root.Children.Remove(_liquid.Layer);
        _liquid = null;
        _glintOpacity = 0;
        _ripples = 0;
        _drop.Aim(null, MotionLevel.Off);
        _drop.Step(0, MotionLevel.Off, null);
    }

    private void StyleLiquid(Liquid liquid)
    {
        if (liquid.Dark != IsDark)
        {
            liquid.Dark = IsDark;
            liquid.Drop.Fill = IsDark ? Fade(vertical: true, (0x2EFFFFFF, 0), (0x0DFFFFFF, 0.5), (0x1AFFFFFF, 1)) : Fade(vertical: true, (0x80FFFFFF, 0), (0x33FFFFFF, 0.5), (0x1AFFFFFF, 1));
            liquid.Shine.Stroke = IsDark ? Fade(vertical: true, (0x99FFFFFF, 0), (0x1AFFFFFF, 0.5), (0x40FFFFFF, 1)) : Fade(vertical: true, (0xFFFFFFFF, 0), (0x66FFFFFF, 0.5), (0xCCFFFFFF, 1));
        }
        if (liquid.Vertical == Vertical) return;
        liquid.Vertical = Vertical;
        liquid.Glint.Fill = Fade(Vertical, (0x00FFFFFF, 0), (0xE6FFFFFF, 0.5), (0x00FFFFFF, 1));
        liquid.Echo.Fill = Fade(Vertical, (0x00FFFFFF, 0), (0x8CFFFFFF, 0.5), (0x00FFFFFF, 1));
        var glow = new RadialGradientBrush();
        glow.GradientStops.Add(Stop(0x38FFFFFF, 0));
        glow.GradientStops.Add(Stop(0x00FFFFFF, 1));
        liquid.Glow.Fill = glow;
        Size(liquid.Glint, GlintLength, GlintThickness);
        Size(liquid.Echo, GlintLength * 0.8, GlintThickness);
        Size(liquid.Glow, 190, 36);

        void Size(FrameworkElement e, double along, double across) => (e.Width, e.Height) = Vertical ? (across, along) : (along, across);
    }

    private static GradientStop Stop(uint color, double offset) => new() { Color = Brushes.ToColor(color), Offset = offset };

    private static LinearGradientBrush Fade(bool vertical, params (uint Color, double Offset)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = vertical ? new Point(0, 1) : new Point(1, 0) };
        foreach (var (color, offset) in stops) brush.GradientStops.Add(Stop(color, offset));
        return brush;
    }

    // ---------------------------------------------------------------- Frames

    /// <summary>One frame of the droplet and the glint; false when they rest.</summary>
    private bool StepLiquid(double dt)
    {
        if (_liquid is null) return false;
        var level = LiquidMotion;
        var over = _pointerOver && _dragged is null ? ItemAt(_pointer) : null;
        _drop.Aim(over is { Magnifies: true } ? DropGoal(over) : null, level);
        var light = OnBar(_pointer);
        bool moving = _drop.Step(dt, level, _pointerOver ? (light.X, light.Y) : null);

        double wanted = _pointerOver ? 1 : 0;
        if (_pointerOver) _glint.Target = _pointer;
        if (level == MotionLevel.Off)
        {
            _glint.Snap();
            _glintOpacity = wanted;
        }
        else
        {
            moving |= _glint.Step(GlintSpring, dt, 0.1);
            _glintOpacity += (wanted - _glintOpacity) * (1 - Math.Exp(-dt / (wanted > _glintOpacity ? 0.12 : 0.25)));
            if (Math.Abs(_glintOpacity - wanted) < 0.01) _glintOpacity = wanted;
            else moving = true;
        }
        return moving;
    }

    /// <summary>A place along the bar as a point in the window, in the middle of the bar's thickness.</summary>
    private Point OnBar(double main)
    {
        var (w, h) = WindowDip;
        var (ax, ay) = DockGeometry.Anchor(Edge, w, h);
        var box = DockGeometry.Place(Edge, main, 0, BarCross, Metrics.Thickness).Offset(ax, ay);
        return new Point(box.X + box.Width / 2, box.Y + box.Height / 2);
    }

    /// <summary>An icon's box as drawn now, with a little room around it.</summary>
    private (double X, double Y, double W, double H) DropGoal(DockItemView item)
    {
        var (w, h) = WindowDip;
        var (ax, ay) = DockGeometry.Anchor(Edge, w, h);
        var box = DockGeometry.Place(Edge, item.Pos.Value + item.Offset, item.Length, BarCross + (Metrics.Thickness - item.Depth) / 2, item.Depth).Offset(ax, ay);
        var (ox, oy) = DockGeometry.GrowOrigin(Edge);
        double gw = box.Width * item.Scale, gh = box.Height * item.Scale;
        double x = box.X + box.Width * ox * (1 - item.Scale), y = box.Y + box.Height * oy * (1 - item.Scale);
        double room = Math.Min(10, Metrics.Pad);
        return (x + gw / 2, y + gh / 2, gw + room, gh + room);
    }

    private void DrawLiquid()
    {
        if (_liquid is not { } liquid) return;
        var bar = BarBox(withHeadroom: false);
        if (liquid.Clip is { } clip)
        {
            (clip.Left, clip.Top, clip.Right, clip.Bottom) = ((float)bar.X, (float)bar.Y, (float)bar.Right, (float)bar.Bottom);
            var corner = new Vector2((float)Metrics.Corner);
            clip.TopLeftRadius = clip.TopRightRadius = clip.BottomLeftRadius = clip.BottomRightRadius = corner;
        }

        liquid.Drop.Opacity = liquid.Shine.Opacity = _drop.Opacity;
        if (_drop.Opacity > 0.002)
        {
            var level = LiquidMotion;
            var (w, h) = _drop.Body(level);
            double radius = Math.Min(w, h) * 0.4, left = _drop.X - w / 2, top = _drop.Y - h / 2;
            liquid.Drop.Data = DropShape(left, top, w, h, radius, level == MotionLevel.Full);
            (liquid.Shine.Width, liquid.Shine.Height) = (w, h);
            liquid.Shine.RadiusX = liquid.Shine.RadiusY = radius;
            Put(liquid.Shine, left, top);
            liquid.Light.Center = new Point(_drop.ShineX, _drop.ShineY);
            liquid.Light.GradientOrigin = new Point(_drop.ShineX - 0.08, _drop.ShineY - 0.1);
        }

        liquid.Glint.Opacity = liquid.Glow.Opacity = _glintOpacity;
        liquid.Echo.Opacity = _glintOpacity * 0.45;
        if (_glintOpacity <= 0.002) return;
        var at = OnBar(_glint.Value);
        // The rim away from the screen edge catches the light; the far one a fainter echo.
        bool near = Edge is DockEdge.Bottom or DockEdge.Right;
        if (!Vertical)
        {
            Put(liquid.Glint, at.X - GlintLength / 2, near ? bar.Y : bar.Bottom - GlintThickness);
            Put(liquid.Echo, at.X - GlintLength * 0.4, near ? bar.Bottom - GlintThickness : bar.Y);
            Put(liquid.Glow, at.X - liquid.Glow.Width / 2, (near ? bar.Y : bar.Bottom) - liquid.Glow.Height / 2);
        }
        else
        {
            Put(liquid.Glint, near ? bar.X : bar.Right - GlintThickness, at.Y - GlintLength / 2);
            Put(liquid.Echo, near ? bar.Right - GlintThickness : bar.X, at.Y - GlintLength * 0.4);
            Put(liquid.Glow, (near ? bar.X : bar.Right) - liquid.Glow.Width / 2, at.Y - liquid.Glow.Height / 2);
        }
    }

    private static void Put(UIElement element, double left, double top)
    {
        Canvas.SetLeft(element, left);
        Canvas.SetTop(element, top);
    }

    /// <summary>The droplet, its trailing drop and the neck as one shape: every figure runs clockwise, so overlaps fill once.</summary>
    private PathGeometry DropShape(double x, double y, double w, double h, double r, bool trails)
    {
        var shape = new PathGeometry { FillRule = FillRule.Nonzero };
        var body = Figure(x + r, y);
        LineTo(body, x + w - r, y);
        ArcTo(body, x + w, y + r, r);
        LineTo(body, x + w, y + h - r);
        ArcTo(body, x + w - r, y + h, r);
        LineTo(body, x + r, y + h);
        ArcTo(body, x, y + h - r, r);
        LineTo(body, x, y + r);
        ArcTo(body, x + r, y, r);
        shape.Figures.Add(body);
        if (!trails || _drop.Trail() is not { } trail) return shape;

        double tx = _drop.TailX, ty = _drop.TailY, tr = trail.Radius;
        var blob = Figure(tx, ty - tr);
        ArcTo(blob, tx, ty + tr, tr);
        ArcTo(blob, tx, ty - tr, tr);
        shape.Figures.Add(blob);
        if (trail.Neck is not { } n) return shape;

        // Twice the signed area of the neck's four corners says which way round it runs.
        double turn = (n.P1.X * n.P3.Y - n.P3.X * n.P1.Y) + (n.P3.X * n.P4.Y - n.P4.X * n.P3.Y) + (n.P4.X * n.P2.Y - n.P2.X * n.P4.Y) + (n.P2.X * n.P1.Y - n.P1.X * n.P2.Y);
        PathFigure neck;
        if (turn >= 0)
        {
            neck = Figure(n.P1.X, n.P1.Y);
            CurveTo(neck, n.H1, n.H3, n.P3);
            LineTo(neck, n.P4.X, n.P4.Y);
            CurveTo(neck, n.H4, n.H2, n.P2);
        }
        else
        {
            neck = Figure(n.P2.X, n.P2.Y);
            CurveTo(neck, n.H2, n.H4, n.P4);
            LineTo(neck, n.P3.X, n.P3.Y);
            CurveTo(neck, n.H3, n.H1, n.P1);
        }
        shape.Figures.Add(neck);
        return shape;

        static PathFigure Figure(double px, double py) => new() { StartPoint = new Point(px, py), IsClosed = true, IsFilled = true };
        static void LineTo(PathFigure f, double px, double py) => f.Segments.Add(new LineSegment { Point = new Point(px, py) });
        static void ArcTo(PathFigure f, double px, double py, double radius) => f.Segments.Add(new ArcSegment { Point = new Point(px, py), Size = new Windows.Foundation.Size(radius, radius), SweepDirection = SweepDirection.Clockwise });
        static void CurveTo(PathFigure f, Metaball.Point2 a, Metaball.Point2 b, Metaball.Point2 to)
            => f.Segments.Add(new BezierSegment { Point1 = new Point(a.X, a.Y), Point2 = new Point(b.X, b.Y), Point3 = new Point(to.X, to.Y) });
    }

    // ---------------------------------------------------------------- One-off effects (the compositor runs them alone)

    /// <summary>A band of light crosses the glass as the pointer comes in, from the side it came in on.</summary>
    private void Sweep(Liquid liquid)
    {
        if (LiquidMotion != MotionLevel.Full || (DateTime.UtcNow - _lastSweep).TotalSeconds < 1.6) return;
        _lastSweep = DateTime.UtcNow;
        var bar = BarBox(withHeadroom: false);
        double length = Vertical ? bar.Height : bar.Width, across = Vertical ? bar.Width : bar.Height, band = Math.Max(60, across * 1.4);
        var light = new Rectangle
        {
            Width = Vertical ? across : band,
            Height = Vertical ? band : across,
            Fill = Fade(Vertical, (0x00FFFFFF, 0), (0x30FFFFFF, 0.45), (0x44FFFFFF, 0.5), (0x30FFFFFF, 0.55), (0x00FFFFFF, 1)),
            RenderTransform = Vertical ? new SkewTransform { AngleY = 18 } : new SkewTransform { AngleX = -18 },
        };
        Put(light, bar.X, bar.Y);
        ElementCompositionPreview.SetIsTranslationEnabled(light, true);
        liquid.Layer.Children.Add(light);
        var visual = ElementCompositionPreview.GetElementVisual(light);
        var c = visual.Compositor;
        float from = (float)(-band - across * 0.4), to = (float)(length + across * 0.4);
        if (_pointer > 0) (from, to) = (to, from);
        var travel = c.CreateVector3KeyFrameAnimation();
        travel.InsertKeyFrame(0, Along(from));
        travel.InsertKeyFrame(1, Along(to), c.CreateCubicBezierEasingFunction(new Vector2(0.65f, 0), new Vector2(0.35f, 1)));
        travel.Duration = TimeSpan.FromMilliseconds(950);
        Run(c, () => visual.StartAnimation("Translation", travel), () => liquid.Layer.Children.Remove(light));

        Vector3 Along(float at) => Vertical ? new Vector3(0, at, 0) : new Vector3(at, 0, 0);
    }

    /// <summary>A ring of light spreads from where the pointer pressed and fades.</summary>
    private void Ripple(Point at)
    {
        if (_liquid is not { } liquid || _ripples >= 4) return;
        double size = Metrics.Icon * 2;
        var ring = new Ellipse { Width = size, Height = size, Stroke = liquid.Shine.Stroke, StrokeThickness = 1.3 };
        Put(ring, at.X - size / 2, at.Y - size / 2);
        liquid.Layer.Children.Add(ring);
        _ripples++;
        var visual = ElementCompositionPreview.GetElementVisual(ring);
        visual.CenterPoint = new Vector3((float)(size / 2), (float)(size / 2), 0);
        var c = visual.Compositor;
        var duration = TimeSpan.FromMilliseconds(650);
        var grow = c.CreateVector3KeyFrameAnimation();
        grow.InsertKeyFrame(0, new Vector3(0.2f, 0.2f, 1));
        grow.InsertKeyFrame(1, Vector3.One, c.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.8f), new Vector2(0.4f, 1)));
        grow.Duration = duration;
        var fade = c.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(0.1f, 0.9f);
        fade.InsertKeyFrame(1, 0);
        fade.Duration = duration;
        Run(c, () =>
        {
            visual.StartAnimation("Scale", grow);
            visual.StartAnimation("Opacity", fade);
        }, () =>
        {
            liquid.Layer.Children.Remove(ring);
            if (ReferenceEquals(liquid, _liquid)) _ripples--;
        });
    }

    private static void Run(Compositor c, Action start, Action done)
    {
        var batch = c.CreateScopedBatch(CompositionBatchTypes.Animation);
        start();
        batch.Completed += (_, _) => done();
        batch.End();
    }
}
