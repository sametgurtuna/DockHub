using System.Collections.Specialized;
using System.Windows.Threading;
using CustomDock.Core;
using ManagedShell.AppBar;
using static CustomDock.Native.NativeMethods;

namespace CustomDock.Shell;

/// <summary>
/// ManagedShell's full-screen list without ordinary maximized windows (see <see cref="FullscreenRules"/>). A maximized
/// window can turn into a real full-screen one without leaving the list (F11 in a browser), so while the list holds
/// one that was left out, its style is checked twice a second. Nothing runs while the list is empty.
/// </summary>
public sealed class FullscreenWatch : IDisposable
{
    private readonly FullScreenHelper _helper;
    private readonly DispatcherTimer _recheck;
    private List<FullScreenApp> _apps = new();

    public FullscreenWatch(FullScreenHelper helper)
    {
        _helper = helper;
        _recheck = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        _recheck.Tick += (_, _) => Update();
        _helper.FullScreenApps.CollectionChanged += OnListChanged;
        Update();
    }

    /// <summary>Raised when the set of real full-screen windows changes.</summary>
    public event Action? Changed;

    public bool Any => _apps.Count > 0;

    /// <summary>Is a real full-screen window on this display (or across all of them)?</summary>
    public bool IsOn(string deviceName) => _apps.Any(app =>
        app.screen.IsVirtualScreen || string.Equals(app.screen.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));

    private void OnListChanged(object? sender, NotifyCollectionChangedEventArgs e) => Update();

    private void Update()
    {
        var all = _helper.FullScreenApps.ToList();
        var real = all.Where(app => FullscreenRules.IsRealFullscreen(GetStyle(app.hWnd), IsZoomed(app.hWnd))).ToList();

        if (real.Count < all.Count) { if (!_recheck.IsEnabled) _recheck.Start(); }
        else _recheck.Stop();

        bool same = real.Count == _apps.Count && real.Zip(_apps).All(p =>
            p.First.hWnd == p.Second.hWnd && p.First.screen.DeviceName == p.Second.screen.DeviceName);
        _apps = real;
        if (!same) Changed?.Invoke();
    }

    public void Dispose()
    {
        _recheck.Stop();
        _helper.FullScreenApps.CollectionChanged -= OnListChanged;
    }
}
