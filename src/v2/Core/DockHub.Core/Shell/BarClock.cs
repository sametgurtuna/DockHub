using System.Globalization;

namespace DockHub.Core.Shell;

/// <summary>The top bar's clock: the time as 1.x's "timeFormat" says, the short date beside it, and when to look again.</summary>
public static class BarClock
{
    /// <summary>"System" follows Windows' own short time; the other two are fixed (1.x's values).</summary>
    public static string Time(DateTime now, string format, CultureInfo culture) => format switch
    {
        "TwentyFourHour" => now.ToString("HH:mm", culture),
        "TwelveHour" => now.ToString("h:mm tt", culture),
        _ => now.ToString(culture.DateTimeFormat.ShortTimePattern, culture),
    };

    /// <summary>Weekday, day and month, short: "Fri 18 Dec" (in the culture's words and order of day and month).</summary>
    public static string Date(DateTime now, CultureInfo culture)
    {
        // Month before day where the culture writes it so (en-US), else day first.
        string pattern = culture.DateTimeFormat.MonthDayPattern.TrimStart().StartsWith('M') ? "ddd MMM d" : "ddd d MMM";
        return now.ToString(pattern, culture);
    }

    /// <summary>The wait until just after the next minute starts, so the clock changes with Windows' own.</summary>
    public static TimeSpan UntilNextMinute(DateTime now) =>
        TimeSpan.FromSeconds(60 - now.Second) - TimeSpan.FromMilliseconds(now.Millisecond) + TimeSpan.FromMilliseconds(30);
}
