using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using CustomDock.Core;

namespace CustomDock.Dock;

/// <summary>
/// How popups open and close with Liquid Glass: like a drop of glass. Opening, the panel wells up from the item it
/// belongs to, its width and height on separate springs so it wobbles like jelly before it settles; closing, it draws
/// back into the item and fades.
/// </summary>
public static class LiquidPopupMotion
{
    private const double OpenStiffnessAlong = 300, OpenDampingAlong = 0.5;
    private const double OpenStiffnessOut = 230, OpenDampingOut = 0.55;
    private const double CloseSeconds = 0.17;

    private sealed class Run
    {
        public required Popup Popup;
        public required FrameworkElement Content;
        public required DockEdge Edge;
        public FrameworkElement? Anchor;
        public Transform? OriginalTransform;
        public Point OriginalOrigin;
        public ScaleTransform Scale = new(1, 1);
        public SpringValue Along, Out;
        public double Opacity;
        public double Elapsed;
        public bool Closing;
        public bool Placed;
        public double CloseFromAlong = 1, CloseFromOut = 1, CloseFromOpacity = 1;
        public double RoomAlong, RoomOut;
        public Action? Done;
        public TimeSpan LastFrame;
    }

    private static readonly Dictionary<Popup, Run> s_runs = new();
    private static bool s_frames;

    public static bool IsClosing(Popup popup) => s_runs.TryGetValue(popup, out var run) && run.Closing;

    public static bool IsRunning(Popup popup) => s_runs.ContainsKey(popup);

    public static void AnimateOpen(Popup popup, DockEdge edge, FrameworkElement? anchor, Action? onOpened)
    {
        popup.AllowsTransparency = true;
        popup.PopupAnimation = PopupAnimation.None;
        popup.StaysOpen = true;
        var content = ContentOf(popup);
        if (content is null)
        {
            popup.IsOpen = true;
            onOpened?.Invoke();
            return;
        }

        // Opened again while closing: turn round from where it is (unless its panel was replaced meanwhile).
        if (s_runs.Remove(popup, out var previous) && !ReferenceEquals(previous.Content, content))
        {
            Restore(previous);
            previous = null;
        }
        bool reopened = previous is not null;
        var run = new Run
        {
            Popup = popup,
            Content = content,
            Edge = edge,
            Anchor = anchor,
            OriginalTransform = reopened ? previous!.OriginalTransform : content.RenderTransform,
            OriginalOrigin = reopened ? previous!.OriginalOrigin : content.RenderTransformOrigin,
            Done = onOpened,
        };
        // Along the dock it starts a little narrow, out from the dock it starts flat: it wells up from the item.
        run.Along = new SpringValue(reopened ? previous!.Along.Value : 0.72);
        run.Out = new SpringValue(reopened ? previous!.Out.Value : 0.4);
        run.Opacity = reopened ? previous!.Opacity : 0;

        run.Scale = new ScaleTransform();
        content.RenderTransform = run.Scale;
        content.RenderTransformOrigin = BaseOrigin(edge);
        Apply(run);
        s_runs[popup] = run;
        popup.IsOpen = true;
        StartFrames();
    }

    public static void ClosePopup(Popup popup, DockEdge edge, FrameworkElement? anchor, Action? onClosed)
    {
        if (!popup.IsOpen)
        {
            onClosed?.Invoke();
            return;
        }
        if (s_runs.TryGetValue(popup, out var run))
        {
            if (run.Closing) return; // already closing
        }
        else
        {
            var content = ContentOf(popup);
            if (content is null)
            {
                popup.IsOpen = false;
                onClosed?.Invoke();
                return;
            }
            run = new Run
            {
                Popup = popup,
                Content = content,
                Edge = edge,
                Anchor = anchor,
                OriginalTransform = content.RenderTransform,
                OriginalOrigin = content.RenderTransformOrigin,
                Opacity = content.Opacity,
            };
            run.Along = new SpringValue(1);
            run.Out = new SpringValue(1);
            content.RenderTransform = run.Scale;
            content.RenderTransformOrigin = BaseOrigin(edge);
            s_runs[popup] = run;
        }

        run.Closing = true;
        run.Elapsed = 0;
        run.Anchor = anchor ?? run.Anchor;
        run.CloseFromAlong = run.Along.Value;
        run.CloseFromOut = run.Out.Value;
        run.CloseFromOpacity = run.Opacity;
        run.Done = onClosed;
        StartFrames();
    }

    private static FrameworkElement? ContentOf(Popup popup)
        => popup.Child is GeniePopupHost host ? host.InnerContent : popup.Child as FrameworkElement;

    /// <summary>The panel grows out of the side that faces the dock.</summary>
    private static Point BaseOrigin(DockEdge edge) => edge switch
    {
        DockEdge.Top => new Point(0.5, 0),
        DockEdge.Left => new Point(0, 0.5),
        DockEdge.Right => new Point(1, 0.5),
        _ => new Point(0.5, 1),
    };

    private static void StartFrames()
    {
        if (s_frames) return;
        s_frames = true;
        CompositionTarget.Rendering += OnFrame;
    }

    private static void OnFrame(object? sender, EventArgs e)
    {
        var now = e is RenderingEventArgs r ? r.RenderingTime : TimeSpan.Zero;
        foreach (var run in s_runs.Values.ToList())
        {
            if (run.LastFrame == now && now != TimeSpan.Zero) continue;
            double dt = run.LastFrame == TimeSpan.Zero ? 1 / 60.0 : Math.Clamp((now - run.LastFrame).TotalSeconds, 0.001, 0.05);
            run.LastFrame = now;
            if (!run.Placed) Place(run);
            if (run.Closing ? StepClose(run, dt) : StepOpen(run, dt)) Finish(run);
        }
        if (s_runs.Count == 0)
        {
            s_frames = false;
            CompositionTarget.Rendering -= OnFrame;
        }
    }

    private static bool StepOpen(Run run, double dt)
    {
        run.Elapsed += dt;
        run.Along.Step(1, OpenStiffnessAlong, OpenDampingAlong, dt);
        run.Out.Step(1, OpenStiffnessOut, OpenDampingOut, dt);
        run.Opacity = Math.Min(1, run.Elapsed / 0.11);
        Apply(run);
        bool done = run.Opacity >= 1 && run.Along.Rests(1, 0.002, 0.02) && run.Out.Rests(1, 0.002, 0.02);
        if (!run.Popup.IsOpen) return true;
        return done || run.Elapsed > 1.5;
    }

    private static bool StepClose(Run run, double dt)
    {
        run.Elapsed += dt;
        double t = Math.Min(1, run.Elapsed / CloseSeconds);
        double eased = t * t * t; // accelerates into the item
        // The far side goes first: it narrows a little behind how fast it flattens.
        run.Out.Value = Lerp(run.CloseFromOut, 0.35, eased);
        run.Along.Value = Lerp(run.CloseFromAlong, 0.7, Math.Pow(t, 3.6));
        run.Opacity = Lerp(run.CloseFromOpacity, 0, Math.Clamp((t - 0.15) / 0.85, 0, 1));
        Apply(run);
        return t >= 1 || !run.Popup.IsOpen;
    }

    private static void Finish(Run run)
    {
        s_runs.Remove(run.Popup);
        if (run.Closing) run.Popup.IsOpen = false;
        Restore(run);
        run.Done?.Invoke();
    }

    private static void Restore(Run run)
    {
        var content = run.Content;
        content.RenderTransform = run.OriginalTransform ?? Transform.Identity;
        content.RenderTransformOrigin = run.OriginalOrigin;
        content.Opacity = 1;
    }

    /// <summary>
    /// Once the panel has a size, grows it from the point across from its item rather than its middle, and works out
    /// how far past its size it can wobble before the popup's edge would cut it (the room its margin gives).
    /// </summary>
    private static void Place(Run run)
    {
        var content = run.Content;
        if (content.ActualWidth <= 0 || content.ActualHeight <= 0) return;
        run.Placed = true;
        bool vertical = run.Edge is DockEdge.Left or DockEdge.Right;
        var origin = BaseOrigin(run.Edge);

        if (run.Anchor is { } anchor && PresentationSource.FromVisual(anchor) is not null && PresentationSource.FromVisual(content) is not null)
        {
            try
            {
                var centre = anchor.PointToScreen(new Point(anchor.ActualWidth / 2, anchor.ActualHeight / 2));
                var topLeft = content.PointToScreen(new Point(0, 0));
                var bottomRight = content.PointToScreen(new Point(content.ActualWidth, content.ActualHeight));
                if (!vertical && bottomRight.X > topLeft.X)
                    origin.X = Math.Clamp((centre.X - topLeft.X) / (bottomRight.X - topLeft.X), 0.1, 0.9);
                else if (vertical && bottomRight.Y > topLeft.Y)
                    origin.Y = Math.Clamp((centre.Y - topLeft.Y) / (bottomRight.Y - topLeft.Y), 0.1, 0.9);
            }
            catch (InvalidOperationException)
            {
                // Not on screen (yet): keep the middle.
            }
        }
        content.RenderTransformOrigin = origin;

        var m = content.Margin;
        double w = content.ActualWidth, h = content.ActualHeight;
        double roomX = Math.Min(Room(m.Left, origin.X * w), Room(m.Right, (1 - origin.X) * w));
        double roomY = Math.Min(Room(m.Top, origin.Y * h), Room(m.Bottom, (1 - origin.Y) * h));
        run.RoomAlong = vertical ? roomY : roomX;
        run.RoomOut = vertical ? roomX : roomY;

        static double Room(double margin, double reach) => reach <= 0.5 ? double.PositiveInfinity : Math.Max(0, margin) / reach;
    }

    private static void Apply(Run run)
    {
        bool vertical = run.Edge is DockEdge.Left or DockEdge.Right;
        double along = Soft(run.Along.Value, run.Placed ? run.RoomAlong : 0);
        double outward = Soft(run.Out.Value, run.Placed ? run.RoomOut : 0);
        run.Scale.ScaleX = vertical ? outward : along;
        run.Scale.ScaleY = vertical ? along : outward;
        run.Content.Opacity = run.Opacity;
    }

    /// <summary>Past full size the wobble eases off within the room there is, so the popup's edge never cuts it.</summary>
    private static double Soft(double scale, double room)
    {
        if (scale <= 1) return Math.Max(0.01, scale);
        if (double.IsPositiveInfinity(room)) return scale;
        if (room <= 0) return 1;
        return 1 + room * Math.Tanh((scale - 1) / room);
    }

    private static double Lerp(double from, double to, double t) => from + (to - from) * t;
}
