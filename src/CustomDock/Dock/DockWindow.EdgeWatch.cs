using System.Windows.Threading;
using CustomDock.Native;
using static CustomDock.Native.NativeMethods;

namespace CustomDock.Dock;

public partial class DockWindow
{
    /// <summary>
    /// A safety net for auto-hide. The thin edge window normally reveals the dock, but another always-on-top window
    /// (a game overlay, a screen recorder, a window created after it) can cover it, and a pointer that is already at the
    /// edge when the dock hides never "enters" it. While the dock is hidden, this checks the pointer a few times a second:
    /// resting at the edge, along the dock, reveals it and puts the edge window back on top.
    /// </summary>
    private static readonly TimeSpan EdgeWatchInterval = TimeSpan.FromMilliseconds(300);

    private DispatcherTimer? _edgeWatch;
    private RECT _triggerRect;
    private int _edgeHits;

    private void SetEdgeWatch(bool active)
    {
        if (!active)
        {
            _edgeWatch?.Stop();
            _edgeHits = 0;
            return;
        }
        if (_edgeWatch is null)
        {
            _edgeWatch = new DispatcherTimer(DispatcherPriority.Background) { Interval = EdgeWatchInterval };
            _edgeWatch.Tick += (_, _) => CheckEdge();
        }
        if (!_edgeWatch.IsEnabled) _edgeWatch.Start();
    }

    private void CheckEdge()
    {
        if (_shown || _closing || !_surface.AutoHide || IsFullscreenBlocked || !GetCursorPos(out var p))
        {
            _edgeHits = 0;
            return;
        }
        var r = _triggerRect;
        bool atEdge = p.X >= r.Left && p.X < Math.Max(r.Right, r.Left + 1) && p.Y >= r.Top && p.Y < Math.Max(r.Bottom, r.Top + 1);
        if (!atEdge)
        {
            _edgeHits = 0;
            return;
        }
        // Two checks in a row: the pointer rests there, it is not just crossing to another display.
        if (++_edgeHits < 2) return;
        _edgeHits = 0;
        if (_trigger is not null) _trigger.Place(r);
        Reveal();
    }
}
