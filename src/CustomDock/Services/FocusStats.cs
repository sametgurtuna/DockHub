using System.Globalization;
using System.Windows.Threading;
using CustomDock.Core;

namespace CustomDock.Services;

/// <summary>
/// Keeps every focus (focus mode and focus timer sessions) on this PC, in data\focus-stats.json, for the focus
/// statistics: the streak, the weekly goal and the charts. Reaching the weekly goal, or a streak of 7, 14, 21... days,
/// gets a small celebration in the notch, once.
/// </summary>
public static class FocusStats
{
    private const string StoreName = "focus-stats";
    private const string Glyph = "";

    private static Store? s_store;
    private static DateTime? s_since;
    private static DispatcherTimer? s_tick;
    private static bool s_started;

    public static event Action? Changed;

    private static bool Focusing => FocusMode.Active || FocusSessions.Active;

    public static DayOfWeek FirstDay => CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;

    /// <summary>The sessions kept, with the one running now counted up to this minute.</summary>
    public static List<FocusSession> Sessions
    {
        get
        {
            var sessions = Load().Sessions.Select(s => new FocusSession(DateTimeOffset.FromUnixTimeSeconds(s.T).LocalDateTime, s.M)).ToList();
            if (s_since is { } since && (DateTime.Now - since).TotalMinutes >= FocusStatsMath.ShortestSession)
                sessions.Add(new FocusSession(since, (DateTime.Now - since).TotalMinutes));
            return sessions;
        }
    }

    public static void Start()
    {
        if (s_started) return;
        s_started = true;
        FocusMode.Changed += Update;
        FocusSessions.Changed += Update;
        Update();
    }

    /// <summary>DockHub exits: the running focus is kept up to now.</summary>
    public static void Save()
    {
        if (s_since is not null) Finish();
    }

    private static void Update()
    {
        if (Focusing && s_since is null)
        {
            s_since = DateTime.Now;
            s_tick ??= new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background, (_, _) => Check(), Dispatcher.CurrentDispatcher);
            s_tick.Start();
        }
        else if (!Focusing && s_since is not null)
        {
            Finish();
        }
    }

    private static void Finish()
    {
        s_tick?.Stop();
        Check();
        var since = s_since!.Value;
        s_since = null;
        double minutes = (DateTime.Now - since).TotalMinutes;
        var store = Load();
        if (minutes >= FocusStatsMath.ShortestSession)
        {
            store.Sessions.Add(new StoredSession { T = new DateTimeOffset(since).ToUnixTimeSeconds(), M = Math.Round(minutes, 1) });
            var kept = FocusStatsMath.Prune(store.Sessions.Select(s => new FocusSession(DateTimeOffset.FromUnixTimeSeconds(s.T).LocalDateTime, s.M)), DateTime.Now);
            store.Sessions = kept.Select(s => new StoredSession { T = new DateTimeOffset(s.Start).ToUnixTimeSeconds(), M = s.Minutes }).ToList();
        }
        Persist();
        Changed?.Invoke();
    }

    /// <summary>Once a minute while focusing, and when focus ends: is a celebration due?</summary>
    private static void Check()
    {
        var store = Load();
        var now = DateTime.Now;
        var sessions = Sessions;
        double week = FocusStatsMath.WeekMinutes(sessions, now, FirstDay);
        double goal = AppServices.Config.FocusGoalMinutes;
        string weekKey = FocusStatsMath.WeekStart(now, FirstDay).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        bool changed = false;
        if (week >= goal && store.GoalWeek != weekKey)
        {
            store.GoalWeek = weekKey;
            changed = true;
            var (h, m) = FocusStatsMath.Split(week);
            Celebrate(L.T("Weekly goal reached"), L.T("{0} of focus this week. Well done!", Duration(h, m)));
        }
        int streak = FocusStatsMath.Streak(sessions, now);
        if (FocusStatsMath.StreakMilestone(store.StreakCelebrated, streak))
        {
            store.StreakCelebrated = streak;
            changed = true;
            Celebrate(L.T("{0} days in a row", streak), L.T("You focused every day. Keep it going!"));
        }
        else if (streak < store.StreakCelebrated)
        {
            store.StreakCelebrated = streak - streak % 7;
            changed = true;
        }
        if (changed) Persist();
        Changed?.Invoke();
    }

    private static void Celebrate(string title, string detail)
    {
        var open = new LiveAction("", L.T("Statistics"), Dock.FocusStatsWindow.Open);
        LiveActivities.Raise(new LiveAlert(Glyph, title, detail, TimeSpan.FromSeconds(8), new[] { open }, Celebrate: true));
    }

    public static string Duration(int hours, int minutes) => hours == 0 ? L.T("{0} min", minutes)
        : minutes == 0 ? L.T("{0} h", hours) : L.T("{0} h {1} min", hours, minutes);

    private static Store Load() => s_store ??= JsonStore.LoadData<Store>(StoreName);

    private static void Persist()
    {
        try
        {
            JsonStore.SaveData(StoreName, Load());
        }
        catch (Exception ex)
        {
            Log.Warn($"Focus stats: {ex.Message}");
        }
    }

    private sealed class Store
    {
        public List<StoredSession> Sessions { get; set; } = new();
        /// <summary>The week (its first day) whose goal was celebrated.</summary>
        public string? GoalWeek { get; set; }
        public int StreakCelebrated { get; set; }
    }

    // Short names: a session every day for months.
    private sealed class StoredSession
    {
        public long T { get; set; }
        public double M { get; set; }
    }
}
