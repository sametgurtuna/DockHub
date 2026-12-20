namespace DockHub.Core.Sky;

/// <summary>How the times are worked out. Auto picks the method common in the user's country.</summary>
public enum PrayerMethod { Auto, Turkey, MuslimWorldLeague, Egyptian, Karachi, UmmAlQura, Dubai, Qatar, Kuwait, NorthAmerica, Singapore, Tehran }

/// <summary>The afternoon prayer: Standard (Shafi'i, Maliki, Hanbali) when a shadow equals its object, Hanafi at twice.</summary>
public enum AsrSchool { Auto, Standard, Hanafi }

public enum Prayer { Fajr, Sunrise, Dhuhr, Asr, Maghrib, Isha }

/// <summary>One day's times, in the zone they were asked for.</summary>
public sealed record PrayerDay(DateOnly Date, DateTime Fajr, DateTime Sunrise, DateTime Dhuhr, DateTime Asr, DateTime Maghrib, DateTime Isha)
{
    public DateTime this[Prayer prayer] => prayer switch
    {
        Prayer.Fajr => Fajr,
        Prayer.Sunrise => Sunrise,
        Prayer.Dhuhr => Dhuhr,
        Prayer.Asr => Asr,
        Prayer.Maghrib => Maghrib,
        _ => Isha,
    };

    public IEnumerable<(Prayer Prayer, DateTime Time)> All =>
        Enum.GetValues<Prayer>().Select(p => (p, this[p]));
}

/// <summary>A method's angles and the minutes its authority adds to each time.</summary>
public sealed record PrayerMethodSpec(double FajrAngle, double IshaAngle, int IshaMinutes = 0, double MaghribAngle = 0,
    int SunriseAdjust = 0, int DhuhrAdjust = 0, int AsrAdjust = 0, int MaghribAdjust = 0);

/// <summary>
/// Prayer times worked out on this PC from the sun's position (no network): the usual formulas (as in PrayTimes and
/// Adhan), with each authority's angles and safety minutes. Above about 48° the night can be too short for the angles;
/// then Fajr and Isha are kept within the angle's share of the night. Mirrors macos/Sources/DockHubCore/PrayerTimes.swift.
/// </summary>
public static class PrayerTimes
{
    public static PrayerMethodSpec Spec(PrayerMethod method) => method switch
    {
        // Diyanet: 18° and 17°, with its "temkin" minutes.
        PrayerMethod.Turkey => new(18, 17, SunriseAdjust: -7, DhuhrAdjust: 5, AsrAdjust: 4, MaghribAdjust: 7),
        PrayerMethod.Egyptian => new(19.5, 17.5, DhuhrAdjust: 1),
        PrayerMethod.Karachi => new(18, 18, DhuhrAdjust: 1),
        PrayerMethod.UmmAlQura => new(18.5, 0, IshaMinutes: 90),
        PrayerMethod.Dubai => new(18.2, 18.2, SunriseAdjust: -3, DhuhrAdjust: 3, AsrAdjust: 3, MaghribAdjust: 3),
        PrayerMethod.Qatar => new(18, 0, IshaMinutes: 90),
        PrayerMethod.Kuwait => new(18, 17.5),
        PrayerMethod.NorthAmerica => new(15, 15, DhuhrAdjust: 1),
        PrayerMethod.Singapore => new(20, 18, DhuhrAdjust: 1),
        PrayerMethod.Tehran => new(17.7, 14, MaghribAngle: 4.5),
        _ => new(18, 17, DhuhrAdjust: 1), // Muslim World League
    };

    /// <summary>The method used where the user lives (two-letter country code).</summary>
    public static PrayerMethod ForCountry(string? country) => (country ?? "").ToUpperInvariant() switch
    {
        "TR" or "CY" or "AZ" => PrayerMethod.Turkey,
        "SA" or "YE" => PrayerMethod.UmmAlQura,
        "AE" or "OM" or "BH" => PrayerMethod.Dubai,
        "QA" => PrayerMethod.Qatar,
        "KW" => PrayerMethod.Kuwait,
        "EG" or "SD" or "LY" or "SY" or "LB" or "JO" or "IQ" or "PS" => PrayerMethod.Egyptian,
        "PK" or "IN" or "BD" or "AF" => PrayerMethod.Karachi,
        "US" or "CA" => PrayerMethod.NorthAmerica,
        "SG" or "MY" or "ID" or "BN" => PrayerMethod.Singapore,
        "IR" => PrayerMethod.Tehran,
        _ => PrayerMethod.MuslimWorldLeague,
    };

    /// <summary>Hanafi in South Asia and the method's choice elsewhere; Diyanet uses the standard time.</summary>
    public static AsrSchool SchoolForCountry(string? country) => (country ?? "").ToUpperInvariant() switch
    {
        "PK" or "IN" or "BD" or "AF" => AsrSchool.Hanafi,
        _ => AsrSchool.Standard,
    };

    public static PrayerMethod Resolve(PrayerMethod method, string? country) => method == PrayerMethod.Auto ? ForCountry(country) : method;

    public static AsrSchool Resolve(AsrSchool school, string? country) => school == AsrSchool.Auto ? SchoolForCountry(country) : school;

    // ---------------------------------------------------------------- The sun

    private static double Rad(double d) => d * Math.PI / 180;
    private static double Deg(double r) => r * 180 / Math.PI;
    private static double FixAngle(double a) => a - 360 * Math.Floor(a / 360);
    private static double FixHour(double h) => h - 24 * Math.Floor(h / 24);

    private static double Julian(DateOnly date)
    {
        int y = date.Year, m = date.Month, d = date.Day;
        if (m <= 2)
        {
            y -= 1;
            m += 12;
        }
        double a = Math.Floor(y / 100.0);
        double b = 2 - a + Math.Floor(a / 4);
        return Math.Floor(365.25 * (y + 4716)) + Math.Floor(30.6001 * (m + 1)) + d + b - 1524.5;
    }

    /// <summary>The sun's declination (degrees) and the equation of time (hours) at a Julian day.</summary>
    private static (double Declination, double Equation) Sun(double jd)
    {
        double d = jd - 2451545.0;
        double g = FixAngle(357.529 + 0.98560028 * d);
        double q = FixAngle(280.459 + 0.98564736 * d);
        double l = FixAngle(q + 1.915 * Math.Sin(Rad(g)) + 0.020 * Math.Sin(Rad(2 * g)));
        double e = 23.439 - 0.00000036 * d;
        double ra = Deg(Math.Atan2(Math.Cos(Rad(e)) * Math.Sin(Rad(l)), Math.Cos(Rad(l)))) / 15;
        double eqt = q / 15 - FixHour(ra);
        double decl = Deg(Math.Asin(Math.Sin(Rad(e)) * Math.Sin(Rad(l))));
        return (decl, eqt);
    }

    // ---------------------------------------------------------------- One day

    /// <summary>The times of one day; <paramref name="zone"/> is where they are shown (this PC's zone when null).</summary>
    public static PrayerDay Day(DateOnly date, double latitude, double longitude, PrayerMethod method, AsrSchool school, TimeZoneInfo? zone = null)
    {
        var spec = Spec(method == PrayerMethod.Auto ? PrayerMethod.MuslimWorldLeague : method);
        int asrFactor = school == AsrSchool.Hanafi ? 2 : 1;
        double jd = Julian(date) - longitude / (15 * 24.0);

        double MidDay(double t) => FixHour(12 - Sun(jd + t).Equation);

        double AngleTime(double angle, double t, bool before)
        {
            var (decl, _) = Sun(jd + t);
            double noon = MidDay(t);
            double cos = (-Math.Sin(Rad(angle)) - Math.Sin(Rad(decl)) * Math.Sin(Rad(latitude))) / (Math.Cos(Rad(decl)) * Math.Cos(Rad(latitude)));
            if (cos is < -1 or > 1) return double.NaN;
            double span = Deg(Math.Acos(cos)) / 15;
            return noon + (before ? -span : span);
        }

        double AsrTime(double t)
        {
            var (decl, _) = Sun(jd + t);
            double angle = -Deg(Math.Atan(1 / (asrFactor + Math.Tan(Rad(Math.Abs(latitude - decl))))));
            return AngleTime(angle, t, before: false);
        }

        double fajr = AngleTime(spec.FajrAngle, 5 / 24.0, before: true);
        double sunrise = AngleTime(0.833, 6 / 24.0, before: true);
        double dhuhr = MidDay(12 / 24.0);
        double asr = AsrTime(13 / 24.0);
        double sunset = AngleTime(0.833, 18 / 24.0, before: false);
        double maghrib = spec.MaghribAngle > 0 ? AngleTime(spec.MaghribAngle, 18 / 24.0, before: false) : sunset;
        double isha = spec.IshaMinutes > 0 ? maghrib + spec.IshaMinutes / 60.0 : AngleTime(spec.IshaAngle, 18 / 24.0, before: false);

        // Short nights far north: no later than the angle's share of the night ("angle-based" rule).
        if (!double.IsNaN(sunrise) && !double.IsNaN(sunset))
        {
            double night = FixHour(sunrise - sunset);
            double fajrMax = spec.FajrAngle / 60 * night;
            if (double.IsNaN(fajr) || sunrise - fajr > fajrMax) fajr = sunrise - fajrMax;
            if (spec.IshaMinutes == 0)
            {
                double ishaMax = spec.IshaAngle / 60 * night;
                if (double.IsNaN(isha) || isha - sunset > ishaMax) isha = sunset + ishaMax;
            }
            if (spec.MaghribAngle > 0 && (double.IsNaN(maghrib) || maghrib - sunset > spec.MaghribAngle / 60 * night))
                maghrib = sunset + spec.MaghribAngle / 60 * night;
        }
        // Polar day or night: the sun neither rises nor sets; fall back to fixed hours around noon so the list still reads.
        if (double.IsNaN(sunrise)) sunrise = dhuhr - 6;
        if (double.IsNaN(sunset)) sunset = dhuhr + 6;
        if (double.IsNaN(maghrib)) maghrib = sunset;
        if (double.IsNaN(fajr)) fajr = sunrise - 1.5;
        if (double.IsNaN(isha)) isha = maghrib + 1.5;
        if (double.IsNaN(asr)) asr = dhuhr + 3;

        var tz = zone ?? TimeZoneInfo.Local;
        var midnight = new DateTime(date.Year, date.Month, date.Day, 0, 0, 0, DateTimeKind.Utc);
        DateTime At(double hours, int minutes)
        {
            // hours are local mean solar; minus longitude/15 gives UTC. Rounded to the minute, as timetables are.
            double utcHours = hours - longitude / 15 + minutes / 60.0;
            var utc = midnight.AddMinutes(Math.Round(utcHours * 60));
            return TimeZoneInfo.ConvertTimeFromUtc(utc, tz);
        }

        return new PrayerDay(date,
            At(fajr, 0), At(sunrise, spec.SunriseAdjust), At(dhuhr, spec.DhuhrAdjust), At(asr, spec.AsrAdjust),
            At(maghrib, spec.MaghribAdjust), At(isha, 0));
    }

    /// <summary>The next time after <paramref name="now"/> (tomorrow's Fajr after Isha). Sunrise counts: it ends Fajr.</summary>
    public static (Prayer Prayer, DateTime Time) Next(DateTime now, double latitude, double longitude, PrayerMethod method, AsrSchool school, TimeZoneInfo? zone = null)
    {
        var today = DateOnly.FromDateTime(now);
        foreach (var (prayer, time) in Day(today, latitude, longitude, method, school, zone).All)
            if (time > now) return (prayer, time);
        var tomorrow = Day(today.AddDays(1), latitude, longitude, method, school, zone);
        return (Prayer.Fajr, tomorrow.Fajr);
    }

    /// <summary>The time now belongs to; before today's Fajr it is still last night's Isha.</summary>
    public static Prayer Current(DateTime now, PrayerDay day)
    {
        var current = Prayer.Isha;
        foreach (var (prayer, time) in day.All)
            if (time <= now) current = prayer;
        return current;
    }

    /// <summary>"1:05" or "0:42" until the next time (hours and minutes, rounded up to the minute).</summary>
    public static string Countdown(TimeSpan left)
    {
        int minutes = Math.Max(0, (int)Math.Ceiling(left.TotalMinutes));
        return $"{minutes / 60}:{minutes % 60:00}";
    }
}
