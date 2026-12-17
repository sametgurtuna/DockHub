using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;
using static DockHub.Platform.Win32;

namespace DockHub.Platform;

/// <summary>
/// Hides the Windows taskbar while DockHub replaces it, and always brings it back.
/// <list type="bullet">
/// <item>Hiding: the taskbar is set to auto-hide (its screen space is freed) and its windows are hidden. Its earlier
/// state goes to session.json first, the file DockHub 1.x uses for the same thing.</item>
/// <item>Explorer shows it again by itself at times (a restart, a setting change); it is hidden again, but not while
/// Start, search or quick settings are open, which need it.</item>
/// <item>Restoring: on every exit, from any thread, more than once is fine. After a crash, the next start of either
/// version restores it from session.json before anything else (<see cref="RecoverFromLastSession"/>).</item>
/// </list>
/// </summary>
public sealed class Taskbar : IDisposable
{
    private static readonly HashSet<string> ShellFlyouts = new(StringComparer.Ordinal)
    {
        "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow", "ControlCenterWindow",
        "Shell_InputSwitchTopLevelWindow",
    };

    private static readonly TimeSpan SlowCheck = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan FastCheck = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan FastFor = TimeSpan.FromSeconds(5);

    private readonly SessionFile _session;
    private readonly Lock _gate = new();
    private readonly Timer _timer;
    private int _originalState;
    private int _visibleChecks;
    private DateTime _fastUntil;
    private WinEventProc? _showProc;
    private nint _showHook;

    public Taskbar(SessionFile session)
    {
        _session = session;
        _timer = new Timer(_ => Enforce());
    }

    public bool IsHidden { get; private set; }

    /// <summary>For DockHub's own launcher: while it is open the taskbar isn't fought over.</summary>
    public Func<bool>? LauncherOpen { get; set; }

    /// <summary>Call on the UI thread (the show hook needs its message loop).</summary>
    public void Hide()
    {
        lock (_gate)
        {
            if (IsHidden) return;
            nint tray = FindWindow("Shell_TrayWnd", null);
            if (tray == 0)
            {
                Log.Warn("Windows taskbar not found");
                return;
            }
            _originalState = GetState(tray);
            _session.TaskbarHidden(_originalState);
            SetState(tray, ABS_AUTOHIDE | (_originalState & ABS_ALWAYSONTOP));
            SetVisible(tray, false);
            IsHidden = true;
            _timer.Change(SlowCheck, SlowCheck);
            Log.Info($"Windows taskbar hidden (its state was {_originalState})");
        }
        _showProc ??= OnShown;
        if (_showHook == 0)
            _showHook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, 0, _showProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
    }

    /// <summary>Puts the taskbar back as it was. Safe from any thread, any number of times, also while exiting.</summary>
    public void Restore()
    {
        lock (_gate)
        {
            if (!IsHidden) return;
            IsHidden = false;
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
            nint tray = FindWindow("Shell_TrayWnd", null);
            if (tray != 0) SetState(tray, _originalState);
            SetVisible(tray, true);
            _session.TaskbarRestored();
            Log.Info("Windows taskbar restored");
        }
    }

    /// <summary>Unhooks the show watcher. On the UI thread; Restore alone is enough from elsewhere.</summary>
    public void StopWatching()
    {
        if (_showHook == 0) return;
        UnhookWinEvent(_showHook);
        _showHook = 0;
    }

    private void OnShown(nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != OBJID_WINDOW || idChild != 0 || !IsHidden) return;
        if (ClassOf(hwnd) is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd")) return;
        lock (_gate)
        {
            if (!IsHidden) return;
            _fastUntil = DateTime.UtcNow + FastFor;
            _timer.Change(FastCheck, FastCheck);
        }
    }

    private void Enforce()
    {
        lock (_gate)
        {
            if (!IsHidden) return;
            if (DateTime.UtcNow > _fastUntil) _timer.Change(SlowCheck, SlowCheck);

            nint tray = FindWindow("Shell_TrayWnd", null);
            bool visible = (tray != 0 && IsWindowVisible(tray)) || AnySecondaryVisible();
            if (!visible || LauncherOpen?.Invoke() == true || ShellFlyouts.Contains(ClassOf(GetForegroundWindow())))
            {
                _visibleChecks = 0;
                return;
            }
            // Twice in a row: a menu that is just opening gets a moment.
            if (++_visibleChecks < 2) return;
            _visibleChecks = 0;
            if ((GetState(tray) & ABS_AUTOHIDE) == 0) SetState(tray, ABS_AUTOHIDE | (_originalState & ABS_ALWAYSONTOP));
            SetVisible(tray, false);
        }
    }

    /// <summary>Before anything else at startup: if the last DockHub (1.x or 2.0) died with the taskbar hidden, bring it back.</summary>
    public static bool RecoverFromLastSession(SessionFile session)
    {
        if (session.HiddenTaskbarState is not int state) return false;
        Log.Warn("the last session left the taskbar hidden: restoring it");
        ForceShow(session, state);
        return true;
    }

    /// <summary>Emergency: shows the taskbar whatever state it is in.</summary>
    public static void ForceShow(SessionFile session, int? state = null)
    {
        nint tray = FindWindow("Shell_TrayWnd", null);
        if (tray != 0 && (state ?? session.HiddenTaskbarState) is int s) SetState(tray, s);
        SetVisible(tray, true);
        session.TaskbarRestored();
        // Apps re-register their tray icons, which a crash with the taskbar hidden can lose.
        SendNotifyMessage(HWND_BROADCAST, RegisterWindowMessage("TaskbarCreated"), 0, 0);
    }

    private static bool AnySecondaryVisible()
    {
        nint secondary = 0;
        while ((secondary = FindWindowEx(0, secondary, "Shell_SecondaryTrayWnd", null)) != 0)
            if (IsWindowVisible(secondary)) return true;
        return false;
    }

    private static void SetVisible(nint tray, bool visible)
    {
        uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | (visible ? SWP_SHOWWINDOW | SWP_NOZORDER : SWP_HIDEWINDOW);
        nint after = visible ? 0 : HWND_BOTTOM;
        if (tray != 0) SetWindowPos(tray, after, 0, 0, 0, 0, flags);
        nint secondary = 0;
        while ((secondary = FindWindowEx(0, secondary, "Shell_SecondaryTrayWnd", null)) != 0)
            SetWindowPos(secondary, after, 0, 0, 0, 0, flags);
    }

    private static int GetState(nint tray)
    {
        var data = AppBarData(tray);
        return (int)SHAppBarMessage(ABM_GETSTATE, ref data);
    }

    private static void SetState(nint tray, int state)
    {
        var data = AppBarData(tray);
        data.lParam = state;
        SHAppBarMessage(ABM_SETSTATE, ref data);
    }

    public void Dispose()
    {
        Restore();
        _timer.Dispose();
    }
}
