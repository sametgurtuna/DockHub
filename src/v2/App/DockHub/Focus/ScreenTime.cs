using System.Text.Json;
using DockHub.Core.Diagnostics;
using DockHub.Core.Focus;
using DockHub.Core.Settings;
using DockHub.Platform;
using Microsoft.UI.Dispatching;

namespace DockHub.Focus;

/// <summary>
/// 1.x's screen time: how long each app is in front while the PC is used, and the time in focus mode. Only while its
/// setting is on (off by default); kept in screen-time.json on this PC and never sent anywhere.
/// </summary>
internal sealed class ScreenTime
{
    private static readonly TimeSpan Step = TimeSpan.FromSeconds(15), Idle = TimeSpan.FromMinutes(3);

    private readonly AppHost _host;
    private readonly DispatcherQueueTimer _timer;
    private ScreenTimeLog? _log;
    private DateTime _last;
    private bool _dirty;
    private int _sinceSave;

    public ScreenTime(AppHost host)
    {
        _host = host;
        _timer = host.Ui.CreateTimer();
        _timer.Interval = Step;
        _timer.Tick += (_, _) => Sample();
    }

    private string File => Path.Combine(_host.Store.Paths.Root, "screen-time.json");

    public ScreenTimeLog Data => _log ??= Load();

    public void Apply()
    {
        bool on = _host.Shared.ScreenTime;
        if (on == _timer.IsRunning) return;
        if (on)
        {
            _last = DateTime.Now;
            _timer.Start();
        }
        else
        {
            _timer.Stop();
            Save();
        }
    }

    public void Clear()
    {
        _log = new ScreenTimeLog();
        _dirty = true;
        Save();
    }

    private void Sample()
    {
        var now = DateTime.Now;
        int seconds = (int)Math.Round((now - _last).TotalSeconds);
        _last = now;
        // A long gap is sleep, not use.
        if (seconds <= 0 || seconds > 60 || ForegroundApp.IdleFor() > Idle) return;
        // The desktop's lock screen isn't an app.
        if (ForegroundApp.Read() is { } front && front.Exe is not ("lockapp" or "idle" or "logonui"))
        {
            Data.Add(now, front.Exe, seconds);
            if (!Data.Names.ContainsKey(front.Exe) && ForegroundApp.NameOf(front.ProcessId) is { } name) Data.Names[front.Exe] = name;
            _dirty = true;
        }
        if (_host.FocusIfStarted?.Active == true)
        {
            Data.Add(now, ScreenTimeLog.FocusKey, seconds);
            _dirty = true;
        }
        if (++_sinceSave >= 20) Save();
    }

    public void Save()
    {
        _sinceSave = 0;
        if (!_dirty || _log is null) return;
        try
        {
            _log.Prune(DateTime.Today);
            JsonFiles.WriteAtomic(File, JsonSerializer.Serialize(_log));
            _dirty = false;
        }
        catch (Exception e)
        {
            Log.Warn("screen time not saved: " + e.Message);
        }
    }

    private ScreenTimeLog Load()
    {
        try
        {
            if (System.IO.File.Exists(File)) return JsonSerializer.Deserialize<ScreenTimeLog>(System.IO.File.ReadAllText(File)) ?? new ScreenTimeLog();
        }
        catch (Exception e)
        {
            Log.Warn("screen time: " + e.Message);
        }
        return new ScreenTimeLog();
    }
}
