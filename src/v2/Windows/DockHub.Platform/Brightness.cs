using System.Management;
using DockHub.Core.Diagnostics;

namespace DockHub.Platform;

/// <summary>
/// A laptop panel's brightness through WMI, as 1.x reads, sets and watches it: the brightness keys raise
/// WmiMonitorBrightnessEvent. External screens do not report through WMI, and then nothing is told and
/// <see cref="Watching"/> stays false. Events come on WMI's threads and are handed to <c>post</c> (the UI thread).
/// </summary>
public sealed class Brightness : IDisposable
{
    private readonly Action<Action> _post;
    private ManagementEventWatcher? _watcher;

    public Brightness(Action<Action> post)
    {
        _post = post;
        try
        {
            var watcher = new ManagementEventWatcher(new ManagementScope(@"root\WMI"), new EventQuery("SELECT * FROM WmiMonitorBrightnessEvent"));
            watcher.EventArrived += OnEvent;
            watcher.Start();
            _watcher = watcher;
        }
        catch (Exception e)
        {
            Problem = e.Message.Split('\n')[0].Trim();
            Log.Info("brightness events: " + Problem);
        }
    }

    /// <summary>The panel's brightness changed (0-100).</summary>
    public event Action<int>? Changed;

    public bool Watching => _watcher is not null;

    /// <summary>Why it does not watch, if it does not (measurement).</summary>
    public string? Problem { get; private set; }

    private void OnEvent(object sender, EventArrivedEventArgs e)
    {
        int percent;
        try
        {
            percent = Math.Clamp(Convert.ToInt32(e.NewEvent["Brightness"]), 0, 100);
        }
        catch (Exception)
        {
            return;
        }
        _post(() => Changed?.Invoke(percent));
    }

    /// <summary>The panel's brightness now, or null where WMI has none.</summary>
    public static int? Read()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            foreach (var item in searcher.Get())
                using (item)
                    return Math.Clamp(Convert.ToInt32(item["CurrentBrightness"]), 0, 100);
        }
        catch (Exception e)
        {
            Log.Info("brightness: " + e.Message.Split('\n')[0].Trim());
        }
        return null;
    }

    /// <summary>Sets the panel's brightness, off the UI thread (WMI can take a moment).</summary>
    public static Task SetAsync(int percent) => Task.Run(() =>
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
            foreach (ManagementObject item in searcher.Get())
                using (item)
                    item.InvokeMethod("WmiSetBrightness", [(uint)1, (byte)Math.Clamp(percent, 0, 100)]);
        }
        catch (Exception e)
        {
            Log.Info("brightness not set: " + e.Message.Split('\n')[0].Trim());
        }
    });

    public void Dispose()
    {
        var watcher = _watcher;
        _watcher = null;
        if (watcher is null) return;
        try
        {
            watcher.EventArrived -= OnEvent;
            watcher.Stop();
            watcher.Dispose();
        }
        catch (Exception e)
        {
            Log.Info("brightness events not stopped: " + e.Message.Split('\n')[0].Trim());
        }
    }
}
