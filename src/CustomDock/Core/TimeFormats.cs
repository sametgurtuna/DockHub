using System.Globalization;

namespace CustomDock.Core;

/// <summary>How times are written: as the system does, or always 24 or 12 hour.</summary>
public enum TimeFormat { System, TwentyFourHour, TwelveHour }

/// <summary>
/// Applies the clock format to the whole app: the current culture's short and long time patterns are replaced, so every
/// time written with "t" or "T" follows it (the dock's clock, widgets, notes).
/// </summary>
public static class TimeFormats
{
    private static CultureInfo? s_system;

    /// <summary>The short (or with seconds, long) time pattern for <paramref name="format"/> on top of <paramref name="culture"/>.</summary>
    public static string Pattern(TimeFormat format, CultureInfo culture, bool seconds) => format switch
    {
        TimeFormat.TwentyFourHour => seconds ? "HH:mm:ss" : "HH:mm",
        TimeFormat.TwelveHour => seconds ? "h:mm:ss tt" : "h:mm tt",
        _ => seconds ? culture.DateTimeFormat.LongTimePattern : culture.DateTimeFormat.ShortTimePattern,
    };

    /// <summary>A copy of <paramref name="culture"/> that writes times in <paramref name="format"/>.</summary>
    public static CultureInfo With(CultureInfo culture, TimeFormat format)
    {
        var copy = (CultureInfo)culture.Clone();
        if (format == TimeFormat.System) return copy;
        copy.DateTimeFormat.ShortTimePattern = Pattern(format, culture, seconds: false);
        copy.DateTimeFormat.LongTimePattern = Pattern(format, culture, seconds: true);
        // A culture without AM/PM (Turkish, German) still needs them in 12 hour time.
        if (format == TimeFormat.TwelveHour && string.IsNullOrEmpty(copy.DateTimeFormat.AMDesignator))
        {
            copy.DateTimeFormat.AMDesignator = "AM";
            copy.DateTimeFormat.PMDesignator = "PM";
        }
        return copy;
    }

    public static void Apply(TimeFormat format)
    {
        s_system ??= CultureInfo.CurrentCulture;
        var culture = With(s_system, format);
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.CurrentCulture = culture;
    }
}
