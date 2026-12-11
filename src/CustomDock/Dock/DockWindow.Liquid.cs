using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CustomDock.Controls;
using CustomDock.Core;
using WRect = System.Windows.Rect;

namespace CustomDock.Dock;

/// <summary>
/// Liquid Glass on the dock: a droplet of glass that slides under the item the pointer is on and stretches to its size
/// as the dock magnifies it, and (opt-in) real refraction of the screen behind the dock (DockWindow.Refraction.cs).
/// </summary>
public partial class DockWindow
{
    /// <summary>How far the droplet moves towards its target each frame at 60 Hz (it eases in, then settles).</summary>
    private const double DropletFollow = 0.28;

    private bool _liquidTracking;
    private FrameworkElement? _dropletTarget;
    private WRect _dropletRect = WRect.Empty;
    private TimeSpan _lastDropletFrame;

    private bool LiquidOn => ThemeManager.IsLiquid && _surface.Backdrop != BackdropKind.Solid;

    /// <summary>Turns the material's parts on or off after a theme, backdrop or layout change.</summary>
    private void UpdateLiquid()
    {
        bool on = LiquidOn;
        LiquidLayer.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on && !_liquidTracking)
        {
            _liquidTracking = true;
            Root.MouseMove += OnLiquidMouseMove;
            Root.MouseLeave += OnLiquidMouseLeave;
        }
        else if (!on && _liquidTracking)
        {
            _liquidTracking = false;
            Root.MouseMove -= OnLiquidMouseMove;
            Root.MouseLeave -= OnLiquidMouseLeave;
            SetDropletTarget(null);
            Droplet.Opacity = 0;
        }
        UpdateRefraction();
    }

    private void OnLiquidMouseMove(object sender, MouseEventArgs e)
    {
        var over = e.OriginalSource as DependencyObject;
        FrameworkElement? target = _editing ? null
            : (FrameworkElement?)FindAncestor<AppButton>(over) ?? FindAncestor<GroupItemView>(over);
        SetDropletTarget(target);
        // The magnifier moves items while the pointer moves: follow them.
        if (target is not null) StartDropletFrames();
    }

    private void OnLiquidMouseLeave(object sender, MouseEventArgs e) => SetDropletTarget(null);

    private void SetDropletTarget(FrameworkElement? target)
    {
        if (ReferenceEquals(target, _dropletTarget)) return;
        _dropletTarget = target;
        if (target is not null && _dropletRect.IsEmpty)
        {
            // The first item the pointer meets: the droplet forms right there instead of flying in.
            _dropletRect = TargetRect(target) ?? WRect.Empty;
            if (!_dropletRect.IsEmpty) PlaceDroplet(_dropletRect);
        }
        StartDropletFrames();
    }

    private bool _dropletFrames;

    private void StartDropletFrames()
    {
        if (_dropletFrames) return;
        _dropletFrames = true;
        _lastDropletFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnDropletFrame;
    }

    private void StopDropletFrames()
    {
        if (!_dropletFrames) return;
        _dropletFrames = false;
        CompositionTarget.Rendering -= OnDropletFrame;
    }

    /// <summary>
    /// Each frame the droplet goes part of the way to the item under the pointer (where the magnifier has it now), so
    /// it trails and stretches a little like liquid; it fades in on an item and out when the pointer leaves the dock.
    /// </summary>
    private void OnDropletFrame(object? sender, EventArgs e)
    {
        var now = e is RenderingEventArgs r ? r.RenderingTime : TimeSpan.Zero;
        double frames = _lastDropletFrame == TimeSpan.Zero ? 1 : Math.Clamp((now - _lastDropletFrame).TotalMilliseconds / 16.667, 0.25, 4);
        _lastDropletFrame = now;
        double follow = Motion.Level == MotionLevel.Off ? 1 : 1 - Math.Pow(1 - DropletFollow, frames);

        double targetOpacity = 0;
        if (_dropletTarget is { IsVisible: true } target && TargetRect(target) is { } goal)
        {
            targetOpacity = 1;
            _dropletRect = _dropletRect.IsEmpty ? goal : new WRect(
                Lerp(_dropletRect.X, goal.X, follow), Lerp(_dropletRect.Y, goal.Y, follow),
                Lerp(_dropletRect.Width, goal.Width, follow), Lerp(_dropletRect.Height, goal.Height, follow));
            PlaceDroplet(_dropletRect);
        }
        Droplet.Opacity = Lerp(Droplet.Opacity, targetOpacity, Motion.Level == MotionLevel.Off ? 1 : 1 - Math.Pow(0.8, frames));

        bool settled = Math.Abs(Droplet.Opacity - targetOpacity) < 0.01 &&
                       (targetOpacity == 0 || _dropletTarget is null || TargetRect(_dropletTarget) is not { } g || Near(_dropletRect, g));
        if (!settled) return;
        Droplet.Opacity = targetOpacity;
        if (targetOpacity == 0) _dropletRect = WRect.Empty;
        // Resting on an item: frames stop until the pointer moves (the magnifier moves it only while the pointer does).
        StopDropletFrames();
    }

    private void PlaceDroplet(WRect rect)
    {
        // A little inset from the item, rounded like a drop.
        const double inset = 3;
        double width = Math.Max(0, rect.Width - inset * 2), height = Math.Max(0, rect.Height - inset * 2);
        Droplet.Width = width;
        Droplet.Height = height;
        Droplet.CornerRadius = new CornerRadius(Math.Min(width, height) * 0.34);
        System.Windows.Controls.Canvas.SetLeft(Droplet, rect.X + inset);
        System.Windows.Controls.Canvas.SetTop(Droplet, rect.Y + inset);
    }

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

    private static bool Near(WRect a, WRect b)
        => Math.Abs(a.X - b.X) < 0.3 && Math.Abs(a.Y - b.Y) < 0.3 && Math.Abs(a.Width - b.Width) < 0.3 && Math.Abs(a.Height - b.Height) < 0.3;

    private static double Lerp(double from, double to, double t) => from + (to - from) * t;
}
