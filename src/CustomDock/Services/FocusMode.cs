using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using CustomDock.Core;
using CustomDock.Native;
using static CustomDock.Native.NativeMethods;

namespace CustomDock.Services;

/// <summary>
/// Focus mode: started by hand (for a while or until turned off), by an automation, or with every focus timer
/// session. While it is on DockHub pauses the apps and sites you chose, holds its notifications and, if you like,
/// hides the dock. Everything runs on the UI thread.
/// </summary>
public static class FocusMode
{
    private const string TimerId = "focus-mode";
    private const string Glyph = "";
    private static readonly TimeSpan Allowance = TimeSpan.FromMinutes(5);

    private static bool s_started, s_manual, s_active;
    private static DateTime? s_until;
    private static DateTime s_since;
    private static DispatcherTimer? s_tick;
    private static IntPtr s_hook;
    private static WinEventProc? s_proc;
    private static readonly Dictionary<string, DateTime> s_allowed = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, DateTime> s_lastPaused = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<string> s_held = new();

    private static AppConfig Config => AppServices.Config;

    public static bool Active => s_active;

    /// <summary>Started by hand or by an automation (not only by a focus timer).</summary>
    public static bool Manual => s_manual;

    /// <summary>When a focus started by hand ends; null for "until turned off" or when not started by hand.</summary>
    public static DateTime? Until => s_manual ? s_until : null;

    /// <summary>Raised when <see cref="Active"/> changes.</summary>
    public static event Action? Changed;

    /// <summary>DockHub's own notifications wait until focus ends.</summary>
    public static bool HoldsNotifications => s_active && !Config.FocusKeepNotifications;

    /// <summary>The docks hide at their edge while focusing.</summary>
    public static bool HidesDocks => s_active && Config.FocusHideDock;

    /// <summary>Called once the shell runs.</summary>
    public static void Start()
    {
        if (s_started) return;
        s_started = true;
        FocusSessions.Changed += Update;
        Config.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(AppConfig.FocusModeWithTimer):
                    Update();
                    break;
                case nameof(AppConfig.FocusHideDock) when s_active:
                    Changed?.Invoke();
                    break;
                case nameof(AppConfig.FocusBlockedApps) or nameof(AppConfig.FocusBlockedSites) when s_active:
                    CheckForeground();
                    break;
            }
        };
        Update();
    }

    /// <summary>Starts focus for <paramref name="length"/>, or until it is turned off (null).</summary>
    public static void Begin(TimeSpan? length)
    {
        s_manual = true;
        s_since = DateTime.Now;
        s_until = length is { } l && l > TimeSpan.Zero ? s_since + l : null;
        Update();
    }

    /// <summary>Ends a focus started by hand (a focus timer session keeps it on until the session ends).</summary>
    public static void End()
    {
        if (!s_manual) return;
        s_manual = false;
        s_until = null;
        Update();
    }

    public static void Toggle()
    {
        if (s_manual) End();
        else Begin(null);
    }

    /// <summary>A notification that waited for focus to end (its title is listed then).</summary>
    public static void Hold(string title)
    {
        if (s_held.Count < 50) s_held.Add(title);
    }

    private static void Update()
    {
        bool active = s_manual || (Config.FocusModeWithTimer && FocusSessions.Active);
        ShowTimer();
        if (active == s_active) return;
        s_active = active;
        Log.Info(active ? "Focus mode on" : "Focus mode off");

        if (active)
        {
            s_proc ??= SafeCallbacks.Guard((_, _, _, _, _, _, _) => CheckForeground(), "Focus mode");
            if (s_hook == IntPtr.Zero)
                s_hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND_EVENT, EVENT_SYSTEM_FOREGROUND_EVENT, IntPtr.Zero, s_proc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            s_tick ??= new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => Tick(), Dispatcher.CurrentDispatcher);
            s_tick.Start();
            CheckForeground();
        }
        else
        {
            if (s_hook != IntPtr.Zero)
            {
                UnhookWinEvent(s_hook);
                s_hook = IntPtr.Zero;
            }
            s_tick?.Stop();
            s_allowed.Clear();
            s_lastPaused.Clear();
            ShowHeld();
        }
        Changed?.Invoke();
    }

    private static void Tick()
    {
        if (s_manual && s_until is { } until && DateTime.Now >= until)
        {
            End();
            LiveActivities.Raise(new LiveAlert(Glyph, L.T("Focus ended"), L.T("Nice work."), TimeSpan.FromSeconds(6), Array.Empty<LiveAction>()));
            return;
        }
        // A new tab in the same browser window changes no foreground window: look at the title again.
        if (Config.FocusBlockedSites is { Count: > 0 }) CheckForeground();
    }

    private static void ShowTimer()
    {
        if (!s_manual)
        {
            LiveActivities.ClearTimer(TimerId);
            return;
        }
        var end = new LiveAction("", L.T("End focus"), End);
        var sound = new LiveAction(FocusSounds.ButtonGlyph, L.T("Focus sound"), () => Dock.FocusSoundPicker.Show());
        LiveActivities.SetTimer(new LiveTimer(TimerId, Glyph, L.T("Focus"), s_until, s_until is null ? s_since : null,
            s_until is { } u ? u - s_since : TimeSpan.Zero, Actions: new[] { sound, end }));
    }

    private static void ShowHeld()
    {
        if (s_held.Count == 0) return;
        var titles = s_held.Distinct().Take(3).ToList();
        string detail = s_held.Count == 1 ? titles[0] : L.T("{0} notifications waited: {1}", s_held.Count, string.Join(", ", titles));
        s_held.Clear();
        LiveActivities.Raise(new LiveAlert(Glyph, L.T("While you focused"), detail, TimeSpan.FromSeconds(10), Array.Empty<LiveAction>()));
    }

    /// <summary>Minimizes the window in front if it is a paused app or shows a paused site.</summary>
    private static void CheckForeground()
    {
        if (!s_active) return;
        var apps = Config.FocusBlockedApps;
        var sites = Config.FocusBlockedSites;
        if (apps is not { Count: > 0 } && sites is not { Count: > 0 }) return;

        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == Environment.ProcessId) return;
        string exe;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            exe = process.ProcessName;
        }
        catch
        {
            return;
        }

        string? what = FocusRules.IsBlockedApp(exe, apps) ? exe : FocusRules.BlockedSite(exe, Title(hwnd), sites);
        if (what is null) return;
        var now = DateTime.Now;
        if (s_allowed.TryGetValue(what, out var allowedUntil) && allowedUntil > now) return;

        ShowWindow(hwnd, SW_MINIMIZE);
        Log.Info($"Focus mode paused {what}");
        if (s_lastPaused.TryGetValue(what, out var last) && now - last < TimeSpan.FromSeconds(20)) return;
        s_lastPaused[what] = now;
        var allow = new LiveAction("", L.T("Allow 5 minutes"), () => s_allowed[what] = DateTime.Now + Allowance);
        LiveActivities.Raise(new LiveAlert(Glyph, L.T("Paused for focus"), what, TimeSpan.FromSeconds(6), new[] { allow }));
    }

    private const int SW_MINIMIZE = 6;

    private static string Title(IntPtr hwnd)
    {
        int length = GetWindowTextLength(hwnd);
        if (length <= 0) return "";
        var text = new StringBuilder(length + 1);
        return GetWindowText(hwnd, text, text.Capacity) > 0 ? text.ToString() : "";
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);
}
