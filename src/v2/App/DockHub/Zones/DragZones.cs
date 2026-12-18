using DockHub.Core.Diagnostics;
using DockHub.Core.Windowing;
using DockHub.Platform;
using Microsoft.UI.Dispatching;

namespace DockHub.Zones;

/// <summary>
/// 1.x's drag zones: drag another app's window by its title bar and hold Shift, and the zones of the display under
/// the pointer appear; let go over one and the window fills it. Each display keeps its own layout (1.x's
/// "zoneLayouts"); "dragZonesOff" turns the whole thing off. Costs nothing between drags: a WinEvent hook that only
/// wakes at the start and end of a move, and a 30 ms check while one is going on.
/// </summary>
internal sealed class DragZones : IDisposable
{
    private readonly AppHost _host;
    private readonly WindowDrags _drags;
    private readonly DispatcherQueueTimer _timer;
    private ZoneOverlay? _overlay;

    public DragZones(AppHost host)
    {
        _host = host;
        _drags = new WindowDrags(OnStarted, OnEnded);
        _timer = host.Ui.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(30);
        _timer.Tick += (_, _) => Track();
    }

    public bool Watching => _drags.Watching;

    /// <summary>The overlay as it is now (measurement).</summary>
    public ZoneOverlay? Overlay => _overlay;

    /// <summary>Drags seen since the start (measurement).</summary>
    public int DragsSeen { get; private set; }

    /// <summary>A window was put in a zone after a drop.</summary>
    public event Action<nint, ScreenBox>? Placed;

    /// <summary>Watches window drags, or stops, as the setting says.</summary>
    public void Sync()
    {
        if (!_host.Shared.DragZonesOff)
        {
            if (!_drags.Watching && !_drags.Start()) Log.Warn("drag zones: the window move hook could not be set");
            return;
        }
        _drags.Stop();
        _timer.Stop();
        _overlay?.HideZones();
    }

    public void Dispose()
    {
        _drags.Dispose();
        _timer.Stop();
        _overlay?.Close();
        _overlay = null;
    }

    private void OnStarted(nint hwnd)
    {
        DragsSeen++;
        _timer.Start();
    }

    private void Track()
    {
        if (_drags.Dragged == 0)
        {
            _timer.Stop();
            _overlay?.HideZones();
            return;
        }
        if (!WindowDrags.ShiftHeld)
        {
            _overlay?.HideZones();
            return;
        }
        if (WindowDrags.UnderPointer() is not { } at || at.Work.IsEmpty) return;
        var zones = WindowLayout.Zones(_host.Shared.ZoneLayoutFor(at.Device, at.Screen), at.Work);
        _overlay ??= new ZoneOverlay();
        _overlay.ShowZones(at.Work, zones, WindowLayout.HitZone(zones, at.X, at.Y), _host.Dock.Palette, _host.Dock.IsDark);
    }

    private void OnEnded(nint hwnd)
    {
        _timer.Stop();
        var zone = _overlay?.Chosen;
        _overlay?.HideZones();
        if (zone is not { } target) return;
        // After Windows has finished its own move (and its snap, which Shift doesn't start).
        _host.Ui.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            WindowPlacer.Remember(hwnd);
            if (WindowPlacer.Place(hwnd, target)) Placed?.Invoke(hwnd, target);
        });
    }
}
