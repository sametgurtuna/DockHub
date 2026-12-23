using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Diagnostics;
using DockHub.Core.Focus;
using DockHub.Core.Settings;
using Microsoft.UI.Dispatching;

namespace DockHub.Focus;

/// <summary>
/// Every focus (focus mode and focus timer sessions), kept on this PC in 1.x's data\focus-stats.json, for the streak and
/// the weekly goal. Reaching the goal, or a streak of 7, 14, 21... days, is said in the notch once.
/// </summary>
internal sealed class FocusStats
{
    private readonly AppHost _host;
    private readonly FocusMode _focus;
    private readonly DispatcherQueueTimer _minute;
    private List<FocusSession>? _sessions;
    private string? _goalWeek;
    private int _streakCelebrated;
    private DateTime? _since;

    public FocusStats(AppHost host, FocusMode focus)
    {
        _host = host;
        _focus = focus;
        _minute = host.Ui.CreateTimer();
        _minute.Interval = TimeSpan.FromMinutes(1);
        _minute.Tick += (_, _) => Check();
        focus.Changed += Update;
    }

    private string File => Path.Combine(_host.Store.Paths.Data, "focus-stats.json");

    public static DayOfWeek FirstDay => CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;

    /// <summary>The sessions kept, with the one running counted up to now.</summary>
    public List<FocusSession> Sessions
    {
        get
        {
            var all = Load().ToList();
            if (_since is { } since && (DateTime.Now - since).TotalMinutes >= FocusStatsMath.ShortestSession)
                all.Add(new FocusSession(since, (DateTime.Now - since).TotalMinutes));
            return all;
        }
    }

    public static string Duration(double minutes)
    {
        var (h, m) = FocusStatsMath.Split(minutes);
        return h == 0 ? Strings.L("{0} min", m) : m == 0 ? Strings.L("{0} h", h) : Strings.L("{0} h {1} min", h, m);
    }

    private void Update()
    {
        bool focusing = _focus.Active || _focus.TimerRuns;
        if (focusing && _since is null)
        {
            _since = DateTime.Now;
            _minute.Start();
        }
        else if (!focusing && _since is not null) Finish();
    }

    /// <summary>DockHub exits: the running focus is kept up to now.</summary>
    public void Save()
    {
        if (_since is not null) Finish();
    }

    private void Finish()
    {
        _minute.Stop();
        Check();
        var since = _since!.Value;
        _since = null;
        double minutes = (DateTime.Now - since).TotalMinutes;
        if (minutes < FocusStatsMath.ShortestSession) return;
        var all = Load();
        all.Add(new FocusSession(since, Math.Round(minutes, 1)));
        _sessions = FocusStatsMath.Prune(all, DateTime.Now);
        Write();
    }

    /// <summary>Once a minute while focusing, and when it ends: is there something to celebrate?</summary>
    private void Check()
    {
        var sessions = Sessions;
        var now = DateTime.Now;
        double week = FocusStatsMath.WeekMinutes(sessions, now, FirstDay);
        string weekKey = FocusStatsMath.WeekStart(now, FirstDay).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        bool changed = false;
        if (week >= _host.Shared.FocusWeeklyGoal && _goalWeek != weekKey)
        {
            _goalWeek = weekKey;
            changed = true;
            Say(Strings.L("Weekly goal reached"), Strings.L("{0} of focus this week. Well done!", Duration(week)));
        }
        int streak = FocusStatsMath.Streak(sessions, now);
        if (FocusStatsMath.StreakMilestone(_streakCelebrated, streak))
        {
            _streakCelebrated = streak;
            changed = true;
            Say(Strings.L("{0} days in a row", streak), Strings.L("You focused every day. Keep it going!"));
        }
        else if (streak < _streakCelebrated)
        {
            _streakCelebrated = streak - streak % 7;
            changed = true;
        }
        if (changed) Write();
    }

    private void Say(string title, string detail) => _host.Notch?.ShowMessage("\uE734", title, detail);

    private List<FocusSession> Load()
    {
        if (_sessions is not null) return _sessions;
        _sessions = [];
        try
        {
            if (System.IO.File.Exists(File) && JsonFiles.ReadObject(File) is { } root)
            {
                _goalWeek = root.GetString("goalWeek");
                _streakCelebrated = root.GetInt("streakCelebrated", 0);
                if (root["sessions"] is JsonArray array)
                    foreach (var s in array.OfType<JsonObject>())
                        _sessions.Add(new FocusSession(DateTimeOffset.FromUnixTimeSeconds((long)s.GetDouble("t", 0)).LocalDateTime, s.GetDouble("m", 0)));
            }
        }
        catch (Exception e)
        {
            Log.Warn("focus statistics: " + e.Message);
        }
        return _sessions;
    }

    private void Write()
    {
        try
        {
            var array = new JsonArray();
            foreach (var s in Load()) array.Add(new JsonObject { ["t"] = new DateTimeOffset(s.Start).ToUnixTimeSeconds(), ["m"] = s.Minutes });
            JsonFiles.WriteAtomic(File, new JsonObject { ["sessions"] = array, ["goalWeek"] = _goalWeek, ["streakCelebrated"] = _streakCelebrated });
        }
        catch (Exception e)
        {
            Log.Warn("focus statistics not saved: " + e.Message);
        }
    }
}
