namespace DockHub.Core.Focus;

/// <summary>One stretch of focus: when it started and how many minutes it lasted.</summary>
public sealed record FocusSession(DateTime Start, double Minutes);

/// <summary>
/// The arithmetic of focus statistics: minutes per day and per week, the streak of days in a row with focus, the
/// hours of the day you focus at, and when a goal or a streak deserves a celebration. A session counts for the day it
/// started on.
/// </summary>
public static class FocusStatsMath
{
    /// <summary>A day needs this much focus to keep the streak going.</summary>
    public const double StreakMinutes = 10;

    /// <summary>Sessions shorter than this are not kept.</summary>
    public const double ShortestSession = 1;

    /// <summary>How long sessions are kept.</summary>
    public const int KeepDays = 120;

    public static Dictionary<DateTime, double> ByDay(IEnumerable<FocusSession> sessions)
        => sessions.GroupBy(s => s.Start.Date).ToDictionary(g => g.Key, g => g.Sum(s => s.Minutes));

    /// <summary>The first day of the week <paramref name="day"/> is in.</summary>
    public static DateTime WeekStart(DateTime day, DayOfWeek firstDay)
    {
        int back = ((int)day.DayOfWeek - (int)firstDay + 7) % 7;
        return day.Date.AddDays(-back);
    }

    public static double WeekMinutes(IEnumerable<FocusSession> sessions, DateTime now, DayOfWeek firstDay)
    {
        var start = WeekStart(now, firstDay);
        var end = start.AddDays(7);
        return sessions.Where(s => s.Start >= start && s.Start < end).Sum(s => s.Minutes);
    }

    /// <summary>
    /// Days in a row with at least <see cref="StreakMinutes"/> of focus, ending today, or yesterday while today has
    /// none yet (the streak is not lost before the day is over).
    /// </summary>
    public static int Streak(IEnumerable<FocusSession> sessions, DateTime now)
    {
        var days = ByDay(sessions);
        bool Counts(DateTime day) => days.TryGetValue(day, out double minutes) && minutes >= StreakMinutes;
        var day = now.Date;
        if (!Counts(day)) day = day.AddDays(-1);
        int streak = 0;
        while (Counts(day))
        {
            streak++;
            day = day.AddDays(-1);
        }
        return streak;
    }

    public static int LongestStreak(IEnumerable<FocusSession> sessions)
    {
        var days = ByDay(sessions).Where(d => d.Value >= StreakMinutes).Select(d => d.Key).OrderBy(d => d).ToList();
        int longest = 0, current = 0;
        DateTime? previous = null;
        foreach (var day in days)
        {
            current = previous is { } p && (day - p).TotalDays == 1 ? current + 1 : 1;
            longest = Math.Max(longest, current);
            previous = day;
        }
        return longest;
    }

    /// <summary>The last <paramref name="count"/> weeks, oldest first, with their minutes (this week last).</summary>
    public static List<(DateTime Start, double Minutes)> Weeks(IEnumerable<FocusSession> sessions, DateTime now, DayOfWeek firstDay, int count = 8)
    {
        var list = sessions.ToList();
        var thisWeek = WeekStart(now, firstDay);
        return Enumerable.Range(0, count)
            .Select(i => thisWeek.AddDays(-7 * (count - 1 - i)))
            .Select(start => (start, list.Where(s => s.Start >= start && s.Start < start.AddDays(7)).Sum(s => s.Minutes)))
            .ToList();
    }

    /// <summary>Minutes of focus by hour of the day (0-23), each session spread over the hours it ran in.</summary>
    public static double[] Hours(IEnumerable<FocusSession> sessions)
    {
        var hours = new double[24];
        foreach (var session in sessions)
        {
            var at = session.Start;
            double left = session.Minutes;
            while (left > 0.0001)
            {
                double untilNextHour = 60 - at.Minute - at.Second / 60.0;
                double take = Math.Min(left, untilNextHour);
                hours[at.Hour] += take;
                left -= take;
                at = at.AddMinutes(take);
            }
        }
        return hours;
    }

    /// <summary>The weekly goal was reached just now.</summary>
    public static bool GoalReached(double before, double after, double goal) => goal > 0 && before < goal && after >= goal;

    /// <summary>A streak worth celebrating: every 7 days (7, 14, 21...), once, when it grows to it.</summary>
    public static bool StreakMilestone(int before, int after) => after > before && after >= 7 && after % 7 == 0;

    /// <summary>Drops sessions older than <see cref="KeepDays"/> and ones too short to count.</summary>
    public static List<FocusSession> Prune(IEnumerable<FocusSession> sessions, DateTime now)
        => sessions.Where(s => s.Minutes >= ShortestSession && s.Start >= now.AddDays(-KeepDays) && s.Start <= now.AddMinutes(5))
            .OrderBy(s => s.Start).ToList();

    /// <summary>"2 h 15 min", "45 min".</summary>
    public static (int Hours, int Minutes) Split(double minutes)
    {
        int total = (int)Math.Round(Math.Max(0, minutes));
        return (total / 60, total % 60);
    }
}
