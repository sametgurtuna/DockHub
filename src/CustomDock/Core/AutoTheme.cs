namespace CustomDock.Core;

/// <summary>Sunrise and sunset of one day, in UTC.</summary>
public sealed record SunDay(DateTime RiseUtc, DateTime SetUtc);

/// <summary>
/// When the automatic theme is dark: from sunset to sunrise where the weather widget is, or between two set times
/// when there is no weather location (or the user picked set times).
/// </summary>
public static class AutoTheme
{
    public const int DefaultLightAt = 7 * 60;
    public const int DefaultDarkAt = 19 * 60;

    /// <param name="nowUtc">The time now.</param>
    /// <param name="localOffset">The computer's offset from UTC now (for the set times, which are local).</param>
    /// <param name="sun">Sunrise and sunset for days around now; empty or null to use the set times.</param>
    /// <param name="lightAt">Minutes after midnight the light theme starts (set times).</param>
    /// <param name="darkAt">Minutes after midnight the dark theme starts (set times).</param>
    public static bool IsDark(DateTime nowUtc, TimeSpan localOffset, IReadOnlyList<SunDay>? sun, int lightAt, int darkAt)
    {
        if (sun is { Count: > 0 } && SunIsKnown(nowUtc, sun, out bool up)) return !up;

        int minute = (int)(nowUtc + localOffset).TimeOfDay.TotalMinutes;
        lightAt = Math.Clamp(lightAt, 0, 1439);
        darkAt = Math.Clamp(darkAt, 0, 1439);
        if (lightAt == darkAt) return false;
        return lightAt < darkAt
            ? minute < lightAt || minute >= darkAt
            : minute >= darkAt && minute < lightAt;
    }

    /// <summary>
    /// Whether the sun is up now. Known only when the days cover now: between two sunrises or sunsets on record (or
    /// in the night before the first sunrise), so a forecast from days ago does not decide.
    /// </summary>
    private static bool SunIsKnown(DateTime nowUtc, IReadOnlyList<SunDay> sun, out bool up)
    {
        up = true;
        var events = sun.SelectMany(d => new[] { (d.RiseUtc, Up: true), (d.SetUtc, Up: false) }).OrderBy(e => e.Item1).ToList();
        int last = events.FindLastIndex(e => e.Item1 <= nowUtc);
        if (last < 0)
        {
            // The early hours of the forecast's first day: night until its sunrise.
            if (!events[0].Up || events[0].Item1 - nowUtc > TimeSpan.FromHours(20)) return false;
            up = false;
            return true;
        }
        if (last == events.Count - 1) return false;
        if (nowUtc - events[last].Item1 > TimeSpan.FromHours(20)) return false;
        up = events[last].Up;
        return true;
    }
}
