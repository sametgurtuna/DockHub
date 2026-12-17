using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using SysComp = Windows.UI.Composition;

namespace DockHub.Spike;

/// <summary>The four ways the spike tries to put glass behind the dock.</summary>
internal enum GlassMode
{
    /// <summary>See-through window; the blurred desktop is cut to the bar's rounded shape on the GPU.</summary>
    Shaped,
    /// <summary>The Windows App SDK's desktop Acrylic, kept on while the window isn't active.</summary>
    Acrylic,
    /// <summary>DockHub 1.x's SetWindowCompositionAttribute blur over the whole window.</summary>
    Accent,
    /// <summary>No blur: a see-through window and a translucent color. Always works.</summary>
    Color,
}

/// <summary>The system compositor (Windows.UI.Composition), which a system backdrop's brush must come from.</summary>
internal static class SystemCompositor
{
    private static SysComp.Compositor? _compositor;

    public static SysComp.Compositor Instance
    {
        get
        {
            if (_compositor is null)
            {
                Native.EnsureSystemDispatcherQueue();
                _compositor = new SysComp.Compositor();
            }
            return _compositor;
        }
    }
}

/// <summary>A fully transparent backdrop: what isn't drawn shows the desktop.</summary>
internal sealed class ClearBackdrop : SystemBackdrop
{
    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(target, xamlRoot);
        target.SystemBackdrop = SystemCompositor.Instance.CreateColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        var old = target.SystemBackdrop;
        target.SystemBackdrop = null;
        old?.Dispose();
        base.OnTargetDisconnected(target);
    }
}

/// <summary>
/// The blurred desktop (a host backdrop brush) masked by a rounded rectangle, so glass can take any shape and the rest
/// of the window stays see-through. The mask is a shape visual rendered into a visual surface; its geometry can be
/// moved and resized every frame.
/// </summary>
internal sealed class ShapedGlassBackdrop : SystemBackdrop
{
    private SysComp.CompositionRoundedRectangleGeometry? _geometry;
    private SysComp.CompositionVisualSurface? _surface;
    private SysComp.ShapeVisual? _shapes;
    private (float X, float Y, float W, float H, float R, float WindowW, float WindowH) _shape;

    /// <summary>"ok" once the brush is in place, otherwise why it isn't.</summary>
    public string Status { get; private set; } = "not connected";

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(target, xamlRoot);
        try
        {
            var c = SystemCompositor.Instance;
            _geometry = c.CreateRoundedRectangleGeometry();
            var sprite = c.CreateSpriteShape(_geometry);
            sprite.FillBrush = c.CreateColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255));
            _shapes = c.CreateShapeVisual();
            _shapes.Shapes.Add(sprite);
            _surface = c.CreateVisualSurface();
            _surface.SourceVisual = _shapes;
            var mask = c.CreateSurfaceBrush(_surface);
            mask.Stretch = SysComp.CompositionStretch.Fill;
            var brush = CreateMaskedBackdrop(c, mask);
            target.SystemBackdrop = brush;
            Apply();
            Status = "ok (" + Way + ")";
        }
        catch (Exception e)
        {
            Status = "failed: " + e.GetType().Name + ": " + e.Message;
            Log.Write("shaped glass: " + Status);
            target.SystemBackdrop = SystemCompositor.Instance.CreateColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        }
    }

    /// <summary>
    /// A mask brush won't take a backdrop brush as its source, so the cut is done by an effect. Tried in order, the
    /// first that the compositor accepts wins (Status says which).
    /// </summary>
    private SysComp.CompositionBrush CreateMaskedBackdrop(SysComp.Compositor c, SysComp.CompositionBrush mask)
    {
        var attempts = new (string Name, Func<SysComp.CompositionBrush> Create)[]
        {
            ("alpha mask", () =>
            {
                var effect = new AlphaMaskEffect
                {
                    Source = new SysComp.CompositionEffectSourceParameter("backdrop"),
                    AlphaMask = new SysComp.CompositionEffectSourceParameter("mask"),
                };
                var brush = c.CreateEffectFactory(effect).CreateBrush();
                brush.SetSourceParameter("backdrop", c.CreateHostBackdropBrush());
                brush.SetSourceParameter("mask", mask);
                return brush;
            }),
            ("composite", () =>
            {
                var effect = new CompositeEffect { Mode = Microsoft.Graphics.Canvas.CanvasComposite.DestinationIn };
                effect.Sources.Add(new SysComp.CompositionEffectSourceParameter("backdrop"));
                effect.Sources.Add(new SysComp.CompositionEffectSourceParameter("mask"));
                var brush = c.CreateEffectFactory(effect).CreateBrush();
                brush.SetSourceParameter("backdrop", c.CreateHostBackdropBrush());
                brush.SetSourceParameter("mask", mask);
                return brush;
            }),
            ("mask over effect", () =>
            {
                var effect = new OpacityEffect { Opacity = 1, Source = new SysComp.CompositionEffectSourceParameter("backdrop") };
                var inner = c.CreateEffectFactory(effect).CreateBrush();
                inner.SetSourceParameter("backdrop", c.CreateHostBackdropBrush());
                var brush = c.CreateMaskBrush();
                brush.Source = inner;
                brush.Mask = mask;
                return brush;
            }),
        };
        var failures = new List<string>();
        foreach (var (name, create) in attempts)
        {
            try
            {
                var brush = create();
                Way = name;
                if (failures.Count > 0) Log.Write("shaped glass: " + string.Join("; ", failures));
                return brush;
            }
            catch (Exception e)
            {
                failures.Add($"{name}: {e.Message.Split('\n')[^1].Trim()}");
            }
        }
        throw new InvalidOperationException(string.Join("; ", failures));
    }

    /// <summary>Which effect made the cut.</summary>
    public string Way { get; private set; } = "";

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        var old = target.SystemBackdrop;
        target.SystemBackdrop = null;
        old?.Dispose();
        _geometry = null;
        _surface = null;
        _shapes = null;
        base.OnTargetDisconnected(target);
    }

    /// <summary>The glass rectangle and the window's size, in physical pixels.</summary>
    public void SetShape(float x, float y, float w, float h, float radius, float windowW, float windowH)
    {
        _shape = (x, y, w, h, radius, windowW, windowH);
        Apply();
    }

    private void Apply()
    {
        if (_geometry is null || _surface is null || _shapes is null || _shape.WindowW <= 0) return;
        var size = new System.Numerics.Vector2(_shape.WindowW, _shape.WindowH);
        _shapes.Size = size;
        _surface.SourceSize = size;
        _geometry.Offset = new System.Numerics.Vector2(_shape.X, _shape.Y);
        _geometry.Size = new System.Numerics.Vector2(_shape.W, _shape.H);
        _geometry.CornerRadius = new System.Numerics.Vector2(_shape.R, _shape.R);
    }
}

/// <summary>Desktop Acrylic that stays on when the dock isn't the active window (the dock never is).</summary>
internal sealed class AlwaysOnAcrylicBackdrop : SystemBackdrop
{
    private DesktopAcrylicController? _controller;

    public string Status { get; private set; } = "not connected";

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(target, xamlRoot);
        if (!DesktopAcrylicController.IsSupported())
        {
            Status = "not supported";
            return;
        }
        _controller = new DesktopAcrylicController { Kind = DesktopAcrylicKind.Thin };
        _controller.AddSystemBackdropTarget(target);
        _controller.SetSystemBackdropConfiguration(new SystemBackdropConfiguration { IsInputActive = true });
        Status = "ok";
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        _controller?.RemoveAllSystemBackdropTargets();
        _controller?.Dispose();
        _controller = null;
        base.OnTargetDisconnected(target);
    }
}
