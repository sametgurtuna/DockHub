using DockHub.Core.Diagnostics;
using DockHub.Core.Focus;
using DockHub.Platform;
using Microsoft.UI.Dispatching;

namespace DockHub.Focus;

/// <summary>
/// 1.x's focus mode: started by hand (for a while or until turned off), by an automation, or with every focus timer
/// session. While it is on DockHub pauses the apps and sites chosen, holds its notifications and, if asked, hides the
/// dock. Made the first time something needs it; while off it watches nothing. UI thread.
/// </summary>
internal sealed class FocusMode
{
    private const string Glyph = "\uE71C";
    private static readonly TimeSpan Allowance = TimeSpan.FromMinutes(5);

    private readonly AppHost _host;
    private readonly HashSet<string> _sessions = [];
    private readonly Dictionary<string, DateTime> _allowed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _lastPaused = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _held = [];
    private readonly DispatcherQueueTimer _tick;
    private DateTime? _until;

    public FocusMode(AppHost host)
    {
        _host = host;
        _tick = host.Ui.CreateTimer();
        _tick.Interval = TimeSpan.FromSeconds(2);
        _tick.Tick += (_, _) => Tick();
        Stats = new FocusStats(host, this);
        Sounds = new FocusSounds(host, this);
    }

    public FocusStats Stats { get; }
    public FocusSounds Sounds { get; }

    public bool Active { get; private set; }

    /// <summary>Started by hand or by an automation (not only by a focus timer).</summary>
    public bool Manual { get; private set; }

    /// <summary>When a focus started by hand ends; null for "until turned off".</summary>
    public DateTime? Until => Manual ? _until : null;

    /// <summary>A focus timer widget counts a focus session (not a break).</summary>
    public bool TimerRuns => _sessions.Count > 0;

    public bool HoldsNotifications => Active && !_host.Shared.FocusKeepNotifications;

    /// <summary>What was paused last in this focus, to allow it for a while.</summary>
    public string? LastPaused { get; private set; }

    /// <summary>Raised when focus or a timer session starts or ends.</summary>
    public event Action? Changed;

    public void Begin(TimeSpan? length)
    {
        Manual = true;
        _until = length is { } l && l > TimeSpan.Zero ? DateTime.Now + l : null;
        Update(force: true);
    }

    /// <summary>Ends a focus started by hand (a timer session keeps it on until the session ends).</summary>
    public void End()
    {
        if (!Manual) return;
        Manual = false;
        _until = null;
        Update(force: true);
    }

    public void Toggle()
    {
        if (Manual) End();
        else Begin(null);
    }

    /// <summary>A focus timer widget says whether a session runs in it.</summary>
    public void Report(string widget, bool focusing)
    {
        if (focusing ? !_sessions.Add(widget) : !_sessions.Remove(widget)) return;
        Update(force: true);
    }

    /// <summary>The widget process stopped, and its timers with it.</summary>
    public void ForgetSessions()
    {
        if (_sessions.Count == 0) return;
        _sessions.Clear();
        Update(force: true);
    }

    /// <summary>The widgets that run now: a session of one that is gone ended with it.</summary>
    public void KeepSessions(IEnumerable<string> widgets)
    {
        if (_sessions.Count == 0) return;
        if (_sessions.RemoveWhere(s => !widgets.Contains(s)) > 0) Update(force: true);
    }

    /// <summary>A notification that waits for focus to end.</summary>
    public void Hold(string title)
    {
        if (_held.Count < 50) _held.Add(title);
    }

    public void OnSettingChanged(string name)
    {
        switch (name)
        {
            case "focusModeWithTimer":
                Update();
                break;
            case "focusHideDock":
                HideDocks();
                break;
            case "focusBlockedApps" or "focusBlockedSites" when Active:
                CheckForeground();
                break;
            case "focusSound" or "focusSoundVolume":
                Sounds.OnSettingChanged(name);
                break;
        }
    }

    private void Update(bool force = false)
    {
        bool active = Manual || (_host.Shared.FocusModeWithTimer && TimerRuns);
        if (active == Active)
        {
            if (force) Changed?.Invoke();
            return;
        }
        Active = active;
        Log.Info(active ? "focus mode on" : "focus mode off");
        if (active)
        {
            _host.Dock.RunningChanged += CheckForeground;
            _tick.Start();
            _host.Notch?.ShowMessage(Glyph, Strings.L("Focus"), Until is { } until ? Strings.L("Until {0}", until.ToString("t")) : "");
            CheckForeground();
        }
        else
        {
            _host.Dock.RunningChanged -= CheckForeground;
            _tick.Stop();
            _allowed.Clear();
            _lastPaused.Clear();
            LastPaused = null;
            ShowHeld();
        }
        HideDocks();
        Changed?.Invoke();
    }

    public void HideDocks()
    {
        bool hide = Active && _host.Shared.FocusHideDock;
        foreach (var dock in _host.Docks) dock.SetFocusHides(hide);
    }

    private void Tick()
    {
        if (Manual && _until is { } until && DateTime.Now >= until)
        {
            End();
            _host.Notch?.ShowMessage(Glyph, Strings.L("Focus ended"), Strings.L("Nice work."));
            return;
        }
        // A new tab in the same browser window changes no window in front: its title is read again.
        if (_host.Shared.FocusBlockedSites.Count > 0) CheckForeground();
    }

    private void ShowHeld()
    {
        if (_held.Count == 0) return;
        string detail = _held.Count == 1 ? _held[0] : Strings.L("{0} notifications waited: {1}", _held.Count, string.Join(", ", _held.Distinct().Take(3)));
        _held.Clear();
        _host.Notch?.ShowMessage(Glyph, Strings.L("While you focused"), detail);
    }

    /// <summary>Five more minutes for an app or a site that was paused.</summary>
    public void Allow(string what)
    {
        _allowed[what] = DateTime.Now + Allowance;
        if (LastPaused == what) LastPaused = null;
        Changed?.Invoke();
    }

    /// <summary>Minimizes the window in front if it is a paused app or shows a paused site.</summary>
    private void CheckForeground()
    {
        if (!Active) return;
        var apps = _host.Shared.FocusBlockedApps;
        var sites = _host.Shared.FocusBlockedSites;
        if (apps.Count == 0 && sites.Count == 0) return;
        if (ForegroundApp.Read() is not { } front || front.ProcessId == (uint)Environment.ProcessId) return;
        string? what = FocusRules.IsBlockedApp(front.Exe, apps) ? front.Exe : FocusRules.BlockedSite(front.Exe, WindowTracker.TitleOf(front.Window), sites);
        if (what is null) return;
        var now = DateTime.Now;
        if (_allowed.TryGetValue(what, out var allowedUntil) && allowedUntil > now) return;

        WindowTracker.Minimize(front.Window);
        LastPaused = what;
        Log.Info("focus mode paused " + what);
        if (_lastPaused.TryGetValue(what, out var last) && now - last < TimeSpan.FromSeconds(20)) return;
        _lastPaused[what] = now;
        // Also in the Start menu's search and the settings, for when the notch is off.
        _host.Notch?.ShowMessage(Glyph, Strings.L("Paused for focus"), what, new Notch.NotchAction(Strings.L("Allow 5 minutes"), () => Allow(what)));
    }

    public void Exit()
    {
        Stats.Save();
        Sounds.StopNow();
    }
}
