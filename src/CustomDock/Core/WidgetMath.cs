namespace CustomDock.Core;

/// <summary>Sizes and fill levels of drives for the Disk space widget.</summary>
public static class DiskMath
{
    /// <summary>Used share of a drive, 0 to 100.</summary>
    public static double UsedPercent(long total, long free) =>
        total <= 0 ? 0 : Math.Clamp((total - Math.Clamp(free, 0, total)) * 100.0 / total, 0, 100);

    /// <summary>The brush for a fill level: green, orange from 75%, red from 90%.</summary>
    public static string BrushFor(double usedPercent) =>
        usedPercent >= 90 ? "AccentRedBrush" : usedPercent >= 75 ? "AccentOrangeBrush" : "AccentGreenBrush";

    /// <summary>A size the way Explorer shows it (1024 based): "512 GB", "1.8 TB", "740 MB".</summary>
    public static (double Value, string Unit) Size(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB", "PB" };
        double value = Math.Max(0, bytes);
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        // One decimal below 10 (1.8 TB), none above (512 GB).
        return (value < 10 && unit > 0 ? Math.Round(value, 1) : Math.Round(value), units[unit]);
    }

    /// <summary>The drive to show on the dock: the one picked, else the fullest.</summary>
    public static T? Pick<T>(IReadOnlyList<T> drives, Func<T, string> name, Func<T, double> used, string? chosen) where T : class =>
        (chosen is { Length: > 0 } ? drives.FirstOrDefault(d => string.Equals(name(d), chosen, StringComparison.OrdinalIgnoreCase)) : null)
        ?? drives.OrderByDescending(used).FirstOrDefault();
}

/// <summary>Temperatures for the Temperatures widget.</summary>
public static class TemperatureMath
{
    public static double KelvinToCelsius(double kelvin) => kelvin - 273.15;

    /// <summary>Thermal zones report odd values when they have nothing to say (0 K, or far above anything real).</summary>
    public static bool Plausible(double celsius) => celsius is > 5 and < 125;

    /// <summary>Green below 60 °C, orange below 80 °C, red above.</summary>
    public static string BrushFor(double celsius) =>
        celsius >= 80 ? "AccentRedBrush" : celsius >= 60 ? "AccentOrangeBrush" : "AccentGreenBrush";

    public static double ToFahrenheit(double celsius) => celsius * 9 / 5 + 32;
}

/// <summary>How long the PC has been on, for the Uptime widget.</summary>
public static class UptimeMath
{
    public static (int Days, int Hours, int Minutes) Parts(TimeSpan uptime)
    {
        if (uptime < TimeSpan.Zero) uptime = TimeSpan.Zero;
        return (uptime.Days, uptime.Hours, uptime.Minutes);
    }

    /// <summary>A week without a restart is long enough to suggest one.</summary>
    public static bool Long(TimeSpan uptime) => uptime >= TimeSpan.FromDays(7);
}

/// <summary>Numbers of the internet speed test.</summary>
public static class SpeedTestMath
{
    /// <summary>Megabits per second for <paramref name="bytes"/> moved in <paramref name="seconds"/>.</summary>
    public static double Mbps(long bytes, double seconds) => seconds <= 0 ? 0 : bytes * 8 / seconds / 1_000_000;

    public static double Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(v => v).ToList();
        int middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    /// <summary>The average change between one ping and the next.</summary>
    public static double Jitter(IReadOnlyList<double> pings)
    {
        if (pings.Count < 2) return 0;
        double sum = 0;
        for (int i = 1; i < pings.Count; i++) sum += Math.Abs(pings[i] - pings[i - 1]);
        return sum / (pings.Count - 1);
    }

    /// <summary>
    /// The speed of a run of transfers: the transfers that took long enough to measure (the short ones are mostly the
    /// time to set up), or all of them when none did. 90th percentile, like Cloudflare's own page.
    /// </summary>
    public static double Speed(IReadOnlyList<(long Bytes, double Seconds)> transfers, double minSeconds = 0.25)
    {
        var measured = transfers.Where(t => t.Seconds >= minSeconds).ToList();
        if (measured.Count == 0) measured = transfers.ToList();
        if (measured.Count == 0) return 0;
        var speeds = measured.Select(t => Mbps(t.Bytes, t.Seconds)).OrderBy(v => v).ToList();
        int index = (int)Math.Ceiling(speeds.Count * 0.9) - 1;
        return speeds[Math.Clamp(index, 0, speeds.Count - 1)];
    }

    /// <summary>The next size to try: bigger while each transfer stays under the time it should take.</summary>
    public static long NextSize(long last, double seconds, long max, double target = 1.0)
    {
        if (seconds <= 0) return Math.Min(max, last * 4);
        // Aim for about one second per transfer.
        double factor = Math.Clamp(target / seconds, 1, 8);
        return Math.Min(max, (long)(last * factor));
    }
}

/// <summary>Streaks and the year grid of the Habits widget.</summary>
public static class HabitMath
{
    /// <summary>Days in a row up to today; a day not done yet today doesn't break it.</summary>
    public static int Streak(IReadOnlySet<DateOnly> done, DateOnly today)
    {
        var day = done.Contains(today) ? today : today.AddDays(-1);
        int streak = 0;
        while (done.Contains(day))
        {
            streak++;
            day = day.AddDays(-1);
        }
        return streak;
    }

    public static int Longest(IReadOnlySet<DateOnly> done)
    {
        int longest = 0;
        foreach (var day in done)
        {
            if (done.Contains(day.AddDays(-1))) continue;
            int length = 0;
            for (var d = day; done.Contains(d); d = d.AddDays(1)) length++;
            longest = Math.Max(longest, length);
        }
        return longest;
    }

    /// <summary>
    /// The first day of the year grid: <paramref name="weeks"/> columns of Monday to Sunday ending with the week of
    /// <paramref name="today"/>.
    /// </summary>
    public static DateOnly GridStart(DateOnly today, int weeks)
    {
        int sinceMonday = ((int)today.DayOfWeek + 6) % 7;
        return today.AddDays(-sinceMonday - 7 * (weeks - 1));
    }

    /// <summary>0 to 4: how much of the day's habits were done (0 none, 4 all).</summary>
    public static int Level(int done, int total) =>
        total <= 0 || done <= 0 ? 0 : done >= total ? 4 : Math.Clamp((int)Math.Ceiling(done * 3.0 / total), 1, 3);
}

/// <summary>Which meeting the Meetings widget shows and how far along it is.</summary>
public static class MeetingMath
{
    /// <summary>
    /// The meeting running now (the one that ends first if several), else the next one to start; all-day events don't
    /// count. Null when there is none.
    /// </summary>
    public static T? Current<T>(IEnumerable<T> events, DateTime now, Func<T, DateTime> start, Func<T, DateTime> end, Func<T, bool> allDay)
        where T : class
    {
        var timed = events.Where(e => !allDay(e) && end(e) > now).ToList();
        return timed.Where(e => start(e) <= now).OrderBy(end).FirstOrDefault()
               ?? timed.Where(e => start(e) > now).OrderBy(start).FirstOrDefault();
    }

    /// <summary>
    /// The ring: how much of a running meeting is over, or for one still to come, how close it is within the last
    /// hour before it (0 an hour or more before, 1 at its start).
    /// </summary>
    public static double Progress(DateTime start, DateTime end, DateTime now)
    {
        if (now >= start)
        {
            double length = (end - start).TotalSeconds;
            return length <= 0 ? 1 : Math.Clamp((now - start).TotalSeconds / length, 0, 1);
        }
        return Math.Clamp(1 - (start - now).TotalMinutes / 60, 0, 1);
    }
}
