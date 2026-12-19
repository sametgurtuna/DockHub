using System.Numerics;
using DockHub.Core.Design;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace DockHub.UI.Motion;

/// <summary>
/// How DockHub's panels come in, from the design tokens (MotionSpec): a fade, and a short rise from the dock's edge
/// or a slight growth from the corner it opens from. Reduced motion keeps the fade only; off shows the panel at once.
/// </summary>
public static class Appear
{
    /// <summary>Fades in while rising from the dock's side: from is the direction it comes from (-1, 0 or 1 on each axis).</summary>
    public static void Rise(UIElement element, MotionLevel level, Vector2 from)
    {
        if (level == MotionLevel.Off) return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var c = visual.Compositor;
        Fade(visual, c);
        var travel = MotionSpec.DurationFor(MotionSpec.Normal, level, movement: true);
        if (travel == TimeSpan.Zero) return;
        var rise = c.CreateVector3KeyFrameAnimation();
        rise.InsertKeyFrame(0, new Vector3(from.X * MotionSpec.Travel, from.Y * MotionSpec.Travel, 0));
        rise.InsertKeyFrame(1, Vector3.Zero, Easing(c, MotionSpec.Enter));
        rise.Duration = travel;
        visual.StartAnimation("Offset", rise);
    }

    /// <summary>Fades in while growing a little from a point (the corner nearest the button that opened it).</summary>
    public static void Grow(UIElement element, MotionLevel level, Vector2 center)
    {
        if (level == MotionLevel.Off) return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var c = visual.Compositor;
        Fade(visual, c);
        var travel = MotionSpec.DurationFor(MotionSpec.Normal, level, movement: true);
        if (travel == TimeSpan.Zero) return;
        visual.CenterPoint = new Vector3(center, 0);
        var grow = c.CreateVector3KeyFrameAnimation();
        grow.InsertKeyFrame(0, new Vector3(MotionSpec.StartScale, MotionSpec.StartScale, 1));
        grow.InsertKeyFrame(1, Vector3.One, Easing(c, MotionSpec.Enter));
        grow.Duration = travel;
        visual.StartAnimation("Scale", grow);
    }

    public static CubicBezierEasingFunction Easing(Compositor c, Ease ease) =>
        c.CreateCubicBezierEasingFunction(new Vector2(ease.X1, ease.Y1), new Vector2(ease.X2, ease.Y2));

    private static void Fade(Visual visual, Compositor c)
    {
        var fade = c.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1, Easing(c, MotionSpec.Enter));
        fade.Duration = MotionSpec.Fast + TimeSpan.FromMilliseconds(40);
        visual.StartAnimation("Opacity", fade);
    }
}
