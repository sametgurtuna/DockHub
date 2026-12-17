using DockHub.Core.Diagnostics;
using DockHub.Platform;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using SysComp = Windows.UI.Composition;

namespace DockHub.UI.Glass;

/// <summary>The system compositor (Windows.UI.Composition), which a system backdrop's brush must come from.</summary>
public static class SystemCompositor
{
    private static SysComp.Compositor? _compositor;

    public static SysComp.Compositor Instance
    {
        get
        {
            if (_compositor is null)
            {
                Win32.EnsureSystemDispatcherQueue();
                _compositor = new SysComp.Compositor();
            }
            return _compositor;
        }
    }

    public static SysComp.CompositionColorBrush Clear() => Instance.CreateColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
}

/// <summary>A fully transparent backdrop: what isn't drawn shows the desktop.</summary>
public sealed class ClearBackdrop : SystemBackdrop
{
    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(target, xamlRoot);
        target.SystemBackdrop = SystemCompositor.Clear();
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        var old = target.SystemBackdrop;
        target.SystemBackdrop = null;
        old?.Dispose();
        base.OnTargetDisconnected(target);
    }

    // The base implementation asks WinUI about the target again and throws "The parameter is incorrect" when the
    // theme changes (seen on Windows Server 2025). This glass has no theme of its own: nothing to do.
    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
    }
}

/// <summary>
/// DockHub 2.0's glass: the blurred desktop (a host backdrop brush) cut to a rounded rectangle on the GPU, so glass
/// takes the bar's shape and the rest of the window stays see-through. The cut is a shape visual rendered into a
/// visual surface, used as an alpha mask by a Win2D effect; its geometry can move every frame.
/// </summary>
public sealed class ShapedGlassBackdrop : SystemBackdrop
{
    private SysComp.CompositionRoundedRectangleGeometry? _geometry;
    private SysComp.CompositionVisualSurface? _surface;
    private SysComp.ShapeVisual? _shapes;
    private (float X, float Y, float W, float H, float R, float WindowW, float WindowH) _shape;

    /// <summary>"ok (way)" once the brush is in place, otherwise why it isn't.</summary>
    public string Status { get; private set; } = "not connected";

    /// <summary>Which effect made the cut.</summary>
    public string Way { get; private set; } = "";

    public bool Working => Status.StartsWith("ok", StringComparison.Ordinal);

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
            target.SystemBackdrop = CreateMaskedBackdrop(c, mask);
            Apply();
            Status = "ok (" + Way + ")";
        }
        catch (Exception e)
        {
            Status = "failed: " + e.GetType().Name + ": " + e.Message;
            Log.Warn("shaped glass: " + Status);
            target.SystemBackdrop = SystemCompositor.Clear();
        }
    }

    /// <summary>A mask brush won't take a backdrop brush as its source, so the cut is an effect. The first the compositor accepts wins.</summary>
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
        };
        var failures = new List<string>();
        foreach (var (name, create) in attempts)
        {
            try
            {
                var brush = create();
                Way = name;
                if (failures.Count > 0) Log.Warn("shaped glass: " + string.Join("; ", failures));
                return brush;
            }
            catch (Exception e)
            {
                failures.Add($"{name}: {e.Message.Split('\n')[^1].Trim()}");
            }
        }
        throw new InvalidOperationException(string.Join("; ", failures));
    }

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

    // The base implementation asks WinUI about the target again and throws "The parameter is incorrect" when the
    // theme changes (seen on Windows Server 2025). This glass has no theme of its own: nothing to do.
    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
    }

    /// <summary>The glass rectangle and the window's size, in physical pixels.</summary>
    public void SetShape(float x, float y, float w, float h, float radius, float windowW, float windowH)
    {
        var shape = (x, y, w, h, radius, windowW, windowH);
        if (shape == _shape) return;
        _shape = shape;
        Apply();
    }

    private void Apply()
    {
        if (_geometry is null || _surface is null || _shapes is null || _shape.WindowW <= 0) return;
        var size = new System.Numerics.Vector2(_shape.WindowW, _shape.WindowH);
        _shapes.Size = size;
        _surface.SourceSize = size;
        _geometry.Offset = new System.Numerics.Vector2(_shape.X, _shape.Y);
        _geometry.Size = new System.Numerics.Vector2(Math.Max(0, _shape.W), Math.Max(0, _shape.H));
        _geometry.CornerRadius = new System.Numerics.Vector2(_shape.R, _shape.R);
    }
}

/// <summary>Desktop Acrylic that stays on while the dock isn't the active window (it never is).</summary>
public sealed class AlwaysOnAcrylicBackdrop : SystemBackdrop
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

    // Follows the theme (light or dark acrylic), staying "active" so it never fades to a flat color. The base
    // implementation throws on theme changes (seen on Windows Server 2025), so it isn't called.
    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        if (_controller is null) return;
        try
        {
            var config = GetDefaultSystemBackdropConfiguration(target, xamlRoot);
            config.IsInputActive = true;
            _controller.SetSystemBackdropConfiguration(config);
        }
        catch (Exception e)
        {
            DockHub.Core.Diagnostics.Log.Warn("acrylic theme: " + e.Message);
        }
    }
}
