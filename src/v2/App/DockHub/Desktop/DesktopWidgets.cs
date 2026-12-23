using System.Text.Json.Nodes;
using DockHub.Core.Desktop;
using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;
using DockHub.Platform;
using Microsoft.UI.Dispatching;

namespace DockHub.Desktop;

/// <summary>
/// 1.x's widgets on the desktop: under every window, on the display they were put on. A shortcut brings them over the
/// windows with the screen dimmed, and back. One window per display that has any; without desktop widgets nothing of
/// this is made.
/// </summary>
internal sealed class DesktopWidgets
{
    private readonly AppHost _host;
    private readonly Dictionary<string, DesktopWindow> _windows = new(StringComparer.OrdinalIgnoreCase);
    private DispatcherQueueTimer? _smart;

    public DesktopWidgets(AppHost host)
    {
        _host = host;
        host.Dock.PaletteChanged += Restyle;
        host.Dock.DisplaysChanged += Sync;
    }

    public bool Raised { get; private set; }

    /// <summary>The widgets are over the windows; each has a remove button and a size handle, and the arrow keys move one.</summary>
    public bool Editing { get; private set; }

    public IReadOnlyCollection<DesktopWindow> Windows => _windows.Values;

    /// <summary>Shows exactly the desktop widgets in config.json; one whose display isn't connected goes to the dock's.</summary>
    public void Sync()
    {
        var displays = Displays.All();
        string main = Displays.Find(_host.Shared.MonitorDevice)?.Device ?? "";
        var known = _host.WidgetTypes;
        var byDisplay = DesktopStacks.Cards(_host.Shared.Items.Where(i => i.Widget is { } type && known.Contains(type)))
            .GroupBy(c => c[0].Display is { } d && displays.Any(x => string.Equals(x.Device, d, StringComparison.OrdinalIgnoreCase)) ? d : main, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (string gone in _windows.Keys.Where(k => !byDisplay.ContainsKey(k)).ToArray())
        {
            _windows[gone].Close();
            _windows.Remove(gone);
        }
        foreach (var (device, cards) in byDisplay)
        {
            try
            {
                if (!_windows.TryGetValue(device, out var window)) _windows[device] = window = new DesktopWindow(_host, this, device);
                window.Sync(cards);
            }
            catch (Exception e)
            {
                Log.Error("desktop widgets", e);
            }
        }
        if (_windows.Count == 0) Raised = Editing = false;
        SmartClock();
    }

    public void Show(string id)
    {
        foreach (var window in _windows.Values) window.Show(id);
    }

    public void Dim(string? id)
    {
        foreach (var window in _windows.Values) window.Dim(id);
    }

    public void Restyle()
    {
        foreach (var window in _windows.Values) window.Restyle();
    }

    /// <summary>The shortcut: over the windows, or back under them.</summary>
    public void Toggle()
    {
        if (_windows.Count == 0) return;
        if (Raised) Editing = false;
        Raised = !Raised;
        foreach (var window in _windows.Values) window.OnStateChanged();
    }

    public void SetEditing(bool on)
    {
        if (on && _windows.Count == 0) return;
        Editing = Raised = on;
        foreach (var window in _windows.Values) window.OnStateChanged();
    }

    public void Close()
    {
        _smart?.Stop();
        _host.Dock.PaletteChanged -= Restyle;
        _host.Dock.DisplaysChanged -= Sync;
        foreach (var window in _windows.Values) window.Close();
        _windows.Clear();
    }

    /// <summary>Smart stacks look again once a minute, only while there is one.</summary>
    private void SmartClock()
    {
        if (!_windows.Values.Any(w => w.HasSmartStack))
        {
            _smart?.Stop();
            return;
        }
        if (_smart is null)
        {
            _smart = _host.Ui.CreateTimer();
            _smart.Interval = TimeSpan.FromMinutes(1);
            _smart.Tick += (_, _) =>
            {
                foreach (var window in _windows.Values) window.Rethink(DateTime.Now);
            };
        }
        if (!_smart.IsRunning) _smart.Start();
    }
}
