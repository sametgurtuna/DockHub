using DockHub.Core.Design;
using DockHub.Core.Motion;
using DockHub.Core.Settings;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DockHub.Dock;

/// <summary>
/// Auto-hide (1.x's autoHide setting): the dock slides past its screen edge a moment after the pointer leaves, and
/// comes back when the pointer reaches that edge. With see-through glass only the bar moves (every part of it is
/// placed from <see cref="BarCross"/>) and the window keeps a thin strip at the screen edge that takes the pointer;
/// with glass over the whole window, the window itself becomes that strip. No screen edge is reserved meanwhile.
/// </summary>
internal sealed partial class DockWindow
{
    private static readonly TimeSpan HideAfter = TimeSpan.FromMilliseconds(700);
    private static readonly TimeSpan HideAfterStart = TimeSpan.FromMilliseconds(1500);

    private readonly Border _edgeTrigger = new() { Background = new SolidColorBrush(Colors.Transparent), Visibility = Microsoft.UI.Xaml.Visibility.Collapsed };
    private Spring _hide = new(0);
    private DispatcherQueueTimer? _hideTimer;
    private bool _hidden;
    private bool _pointerOver;

    public bool Hidden => _hidden;

    /// <summary>How often hiding was put off or planned (measurement).</summary>
    public int HideAsked { get; private set; }

    /// <summary>What keeps the dock shown now (measurement).</summary>
    public string KeptBy => $"hides {AutoHides}, menu {!_noActivate}, pointer {_pointerOver}, preview {PreviewShown}, timer {_hideTimer?.IsRunning}, planned {HideAsked} times, moves left out {Pointing.MousePlace.Ignored}: {Pointing.MousePlace.LastIgnored}";

    private bool AutoHides => _surface.AutoHide && !_fullscreenHidden;

    /// <summary>How far the bar has moved past the screen edge, in DIP (0 when shown).</summary>
    private double HideShift => SeeThrough ? _hide.Value * (Metrics.Margin + Metrics.Thickness + 4) : 0;

    /// <summary>The strip that brings the dock back, in physical pixels: thin, but one a flick of the mouse finds.</summary>
    private int TriggerPixels => 2;

    private void HookAutoHide()
    {
        _root.Children.Add(_edgeTrigger);
        _edgeTrigger.PointerEntered += (_, e) =>
        {
            var r = WindowRect;
            if (Pointing.MousePlace.IsIn(e, _root, r.X, r.Y, r.Width, r.Height)) Reveal();
        };
        _hideTimer = _ui.CreateTimer();
        _hideTimer.IsRepeating = false;
        _hideTimer.Tick += (_, _) => HideNow();
    }

    public DockSurface Surface => _surface;

    /// <summary>Focus mode with "hide the dock" started or ended.</summary>
    public void SetFocusHides(bool hides)
    {
        if (_surface.FocusHides == hides) return;
        bool before = _surface.AutoHide;
        _surface.FocusHides = hides;
        if (_surface.AutoHide != before) OnSettingChanged(IsBar ? "topBar.autoHide" : "autoHide");
    }

    /// <summary>Auto-hide turned on or off, or the dock just started with it on.</summary>
    private void ApplyAutoHide(TimeSpan? after = null)
    {
        if (AutoHides) ScheduleHide(after ?? HideAfter);
        else Reveal(rescheduled: false);
    }

    private void ScheduleHide(TimeSpan after)
    {
        if (_hideTimer is null || !AutoHides) return;
        _hideTimer.Stop();
        _hideTimer.Interval = after;
        HideAsked++;
        _hideTimer.Start();
    }

    private void CancelHide() => _hideTimer?.Stop();

    private void HideNow()
    {
        // Not while a menu is open or the pointer is on the dock.
        if (!AutoHides || _hidden || !_noActivate || _pointerOver || PreviewShown) return;
        _hidden = true;
        _hide.Target = 1;
        if (Motion != MotionLevel.Full) _hide.Snap();
        PlaceTrigger();
        if (!SeeThrough) PlaceWindow();
        Animate();
    }

    /// <summary>Shows the dock again (the pointer reached the edge, DockHub was started again, or auto-hide went off).</summary>
    public void Reveal() => Reveal(rescheduled: true);

    private void Reveal(bool rescheduled)
    {
        if (!_hidden)
        {
            if (rescheduled) ScheduleHide(HideAfterStart);
            return;
        }
        _hidden = false;
        _hide.Target = 0;
        if (Motion != MotionLevel.Full) _hide.Snap();
        PlaceTrigger();
        ClearRegion();
        PlaceWindow();
        Animate();
        // Hidden again unless the pointer comes onto the dock (Hover cancels this).
        if (rescheduled) ScheduleHide(HideAfterStart);
    }

    /// <summary>The strip along the window's screen-edge side that takes the pointer while the dock is hidden.</summary>
    private void PlaceTrigger()
    {
        if (!_hidden)
        {
            _edgeTrigger.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            return;
        }
        var box = TriggerBox();
        Canvas.SetLeft(_edgeTrigger, box.X);
        Canvas.SetTop(_edgeTrigger, box.Y);
        _edgeTrigger.Width = box.Width;
        _edgeTrigger.Height = box.Height;
        _edgeTrigger.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
    }

    private Box TriggerBox()
    {
        var (w, h) = WindowDip;
        var (ax, ay) = DockGeometry.Anchor(Edge, w, h);
        double length = Vertical ? h : w;
        return DockGeometry.Place(Edge, -length / 2, length, 0, TriggerPixels / DpiScale).Offset(ax, ay);
    }
}
