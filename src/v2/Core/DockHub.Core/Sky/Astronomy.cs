namespace DockHub.Core.Sky;

/// <summary>Where something is in the sky: degrees above the horizon and degrees from north, clockwise.</summary>
public readonly record struct SkyPosition(double Altitude, double Azimuth);

/// <summary>The sun's day at a place: each time is local, null when the sun doesn't cross that height (polar day or night).</summary>
public sealed record SunDayTimes(DateTime Date, DateTime? Dawn, DateTime? Sunrise, DateTime? GoldenMorningEnd, DateTime? Noon,
    DateTime? GoldenEveningStart, DateTime? Sunset, DateTime? Dusk, TimeSpan DayLength, double NoonAltitude);

public enum MoonPhaseName { New, WaxingCrescent, FirstQuarter, WaxingGibbous, Full, WaningGibbous, LastQuarter, WaningCrescent }

/// <summary>The moon now: its age through the cycle (0 new, 0.5 full) and how much of it is lit.</summary>
public readonly record struct MoonPhase(double Age, double Illumination)
{
    public bool Waxing => Age < 0.5;

    public MoonPhaseName Name => Age switch
    {
        < 0.0339 or >= 0.9661 => MoonPhaseName.New,
        < 0.2161 => MoonPhaseName.WaxingCrescent,
        < 0.2839 => MoonPhaseName.FirstQuarter,
        < 0.4661 => MoonPhaseName.WaxingGibbous,
        < 0.5339 => MoonPhaseName.Full,
        < 0.7161 => MoonPhaseName.WaningGibbous,
        < 0.7839 => MoonPhaseName.LastQuarter,
        _ => MoonPhaseName.WaningCrescent,
    };
}

public enum Planet { Mercury, Venus, Mars, Jupiter, Saturn }

/// <summary>A planet that can be seen tonight: when it stands highest in the dark and where.</summary>
public sealed record PlanetSighting(Planet Planet, DateTime Best, SkyPosition Position, double Elongation);

public sealed record SkyEvent(DateTime Date, string Name, string Kind);

/// <summary>
/// The sun, the moon and the bright planets, worked out on this PC (no internet): low-precision formulas good to about
/// a minute of time for the sun and an hour for the moon's phases, plenty for a widget.
/// </summary>
public static class Astronomy
{
    private const double Rad = Math.PI / 180;
    public const double SynodicMonth = 29.530588853;

    private static double Sin(double degrees) => Math.Sin(degrees * Rad);
    private static double Cos(double degrees) => Math.Cos(degrees * Rad);
    private static double Normalize(double degrees) => (degrees % 360 + 360) % 360;

    /// <summary>Days since 1 January 2000, 12:00 UTC.</summary>
    public static double Days(DateTime utc) => (utc.ToUniversalTime() - new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc)).TotalDays;

    private static double Obliquity(double d) => 23.439 - 0.00000036 * d;

    /// <summary>The sun's ecliptic longitude in degrees.</summary>
    public static double SunLongitude(double d)
    {
        double g = Normalize(357.529 + 0.98560028 * d);
        double q = Normalize(280.459 + 0.98564736 * d);
        return Normalize(q + 1.915 * Sin(g) + 0.020 * Sin(2 * g));
    }

    private static (double Ra, double Dec) EclipticToEquatorial(double longitude, double latitude, double d)
    {
        double e = Obliquity(d);
        double ra = Math.Atan2(Sin(longitude) * Cos(e) - Math.Tan(latitude * Rad) * Sin(e), Cos(longitude)) / Rad;
        double dec = Math.Asin(Sin(latitude) * Cos(e) + Cos(latitude) * Sin(e) * Sin(longitude)) / Rad;
        return (Normalize(ra), dec);
    }

    private static SkyPosition Horizontal(double ra, double dec, double d, double latitude, double longitude)
    {
        double gmst = Normalize(280.46061837 + 360.98564736629 * d);
        double hourAngle = Normalize(gmst + longitude - ra);
        double altitude = Math.Asin(Sin(latitude) * Sin(dec) + Cos(latitude) * Cos(dec) * Cos(hourAngle)) / Rad;
        double azimuth = Math.Atan2(-Sin(hourAngle), Math.Tan(dec * Rad) * Cos(latitude) - Sin(latitude) * Cos(hourAngle)) / Rad;
        return new SkyPosition(altitude, Normalize(azimuth));
    }

    public static SkyPosition Sun(DateTime utc, double latitude, double longitude)
    {
        double d = Days(utc);
        var (ra, dec) = EclipticToEquatorial(SunLongitude(d), 0, d);
        return Horizontal(ra, dec, d, latitude, longitude);
    }

    /// <summary>The moon's ecliptic longitude in degrees (the main terms of Meeus' series).</summary>
    public static double MoonLongitude(double d)
    {
        double l = 218.316 + 13.176396 * d;
        double m = 134.963 + 13.064993 * d;     // the moon's mean anomaly
        double ms = 357.529 + 0.98560028 * d;   // the sun's
        double dd = 297.850 + 12.190749 * d;    // mean elongation
        double f = 93.272 + 13.229350 * d;      // argument of latitude
        return Normalize(l + 6.289 * Sin(m) - 1.274 * Sin(m - 2 * dd) + 0.658 * Sin(2 * dd) - 0.186 * Sin(ms)
                         - 0.059 * Sin(2 * m - 2 * dd) - 0.057 * Sin(m - 2 * dd + ms) + 0.053 * Sin(m + 2 * dd)
                         + 0.046 * Sin(2 * dd - ms) + 0.041 * Sin(m - ms) - 0.035 * Sin(dd) - 0.031 * Sin(m + ms)
                         - 0.015 * Sin(2 * f - 2 * dd) + 0.011 * Sin(m - 4 * dd));
    }

    /// <summary>How far the moon is from the sun along the ecliptic, 0 to 360 (0 new, 180 full).</summary>
    public static double MoonElongation(DateTime utc)
    {
        double d = Days(utc);
        return Normalize(MoonLongitude(d) - SunLongitude(d));
    }

    public static MoonPhase Moon(DateTime utc)
    {
        double elongation = MoonElongation(utc);
        return new MoonPhase(elongation / 360, (1 - Cos(elongation)) / 2);
    }

    /// <summary>The next time after <paramref name="fromUtc"/> the moon is <paramref name="elongation"/> degrees from the sun (0 new, 180 full).</summary>
    public static DateTime NextMoonPhase(DateTime fromUtc, double elongation)
    {
        double Offset(DateTime t) => Normalize(MoonElongation(t) - elongation);
        // The offset grows by about 12° a day and wraps from 360 to 0 at the moment we look for.
        var step = TimeSpan.FromHours(6);
        var a = fromUtc.ToUniversalTime();
        double previous = Offset(a);
        for (int i = 0; i < 4 * 31; i++)
        {
            var b = a + step;
            double current = Offset(b);
            if (current < previous)
            {
                for (int k = 0; k < 30; k++)
                {
                    var middle = a + (b - a) / 2;
                    if (Offset(middle) < Offset(a)) b = middle;
                    else a = middle;
                }
                return DateTime.SpecifyKind(b, DateTimeKind.Utc);
            }
            a = b;
            previous = current;
        }
        return DateTime.SpecifyKind(a, DateTimeKind.Utc);
    }

    /// <summary>
    /// The sun on a local day: dawn and dusk (6° below the horizon), sunrise and sunset (0.833° below, for the disc and
    /// the air), the golden hour (up to 6° above) and noon.
    /// </summary>
    public static SunDayTimes SunDay(DateOnly date, double latitude, double longitude, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var localStart = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var startUtc = TimeZoneInfo.ConvertTimeToUtc(localStart, zone);
        var endUtc = TimeZoneInfo.ConvertTimeToUtc(localStart.AddDays(1), zone);
        double Alt(DateTime t) => Sun(t, latitude, longitude).Altitude;

        // Highest point: scan, then narrow down.
        var step = TimeSpan.FromMinutes(10);
        DateTime noon = startUtc;
        double best = double.MinValue;
        for (var t = startUtc; t <= endUtc; t += step)
        {
            double alt = Alt(t);
            if (alt > best) { best = alt; noon = t; }
        }
        for (var window = step; window > TimeSpan.FromSeconds(10); window /= 2)
        {
            if (Alt(noon - window / 2) > Alt(noon)) noon -= window / 2;
            else if (Alt(noon + window / 2) > Alt(noon)) noon += window / 2;
        }

        DateTime? Cross(double height, bool rising)
        {
            var (from, to) = rising ? (startUtc, noon) : (noon, endUtc);
            DateTime? found = null;
            var previous = from;
            double previousAlt = Alt(from) - height;
            for (var t = from + step; t <= to + step; t += step)
            {
                var at = t > to ? to : t;
                double alt = Alt(at) - height;
                if (rising ? previousAlt < 0 && alt >= 0 : previousAlt >= 0 && alt < 0)
                {
                    var (a, b) = (previous, at);
                    for (int k = 0; k < 25; k++)
                    {
                        var middle = a + (b - a) / 2;
                        bool above = Alt(middle) - height >= 0;
                        if (above == rising) b = middle;
                        else a = middle;
                    }
                    found = b;
                    break;
                }
                previous = at;
                previousAlt = alt;
                if (at == to) break;
            }
            return found is { } utc ? TimeZoneInfo.ConvertTimeFromUtc(utc, zone) : null;
        }

        var sunrise = Cross(-0.833, true);
        var sunset = Cross(-0.833, false);
        TimeSpan length = sunrise is { } r && sunset is { } s ? s - r : best > 0 ? TimeSpan.FromDays(1) : TimeSpan.Zero;
        return new SunDayTimes(date.ToDateTime(TimeOnly.MinValue), Cross(-6, true), sunrise, Cross(6, true),
            TimeZoneInfo.ConvertTimeFromUtc(noon, zone), Cross(6, false), sunset, Cross(-6, false), length, best);
    }

    // ------------------------------------------------------------------ Planets

    /// <summary>
    /// JPL's approximate Keplerian elements (E. M. Standish, valid 1800 to 2050): a, e, I, L, long. of perihelion,
    /// long. of the node, each with its rate per century.
    /// </summary>
    private static readonly double[][] Elements =
    {
        new[] { 0.38709927, 0.00000037, 0.20563593, 0.00001906, 7.00497902, -0.00594749, 252.25032350, 149472.67411175, 77.45779628, 0.16047689, 48.33076593, -0.12534081 },
        new[] { 0.72333566, 0.00000390, 0.00677672, -0.00004107, 3.39467605, -0.00078890, 181.97909950, 58517.81538729, 131.60246718, 0.00268329, 76.67984255, -0.27769418 },
        new[] { 1.52371034, 0.00001847, 0.09339410, 0.00007882, 1.84969142, -0.00813131, -4.55343205, 19140.30268499, -23.94362959, 0.44441088, 49.55953891, -0.29257343 },
        new[] { 5.20288700, -0.00011607, 0.04838624, -0.00013253, 1.30439695, -0.00183714, 34.39644051, 3034.74612775, 14.72847983, 0.21252668, 100.47390909, 0.20469106 },
        new[] { 9.53667594, -0.00125060, 0.05386179, -0.00050991, 2.48599187, 0.00193609, 49.95424423, 1222.49362201, 92.59887831, -0.41897216, 113.66242448, -0.28867794 },
    };

    private static readonly double[] EarthElements =
        { 1.00000261, 0.00000562, 0.01671123, -0.00004392, -0.00001531, -0.01294668, 100.46457166, 35999.37244981, 102.93768193, 0.32327364, 0, 0 };

    /// <summary>Heliocentric ecliptic coordinates (AU, J2000) of a body with the given elements.</summary>
    private static (double X, double Y, double Z) Heliocentric(double[] el, double d)
    {
        double t = d / 36525;
        double a = el[0] + el[1] * t, e = el[2] + el[3] * t, i = el[4] + el[5] * t;
        double l = el[6] + el[7] * t, perihelion = el[8] + el[9] * t, node = el[10] + el[11] * t;
        double omega = perihelion - node;
        double m = Normalize(l - perihelion);
        if (m > 180) m -= 360;
        double ecc = e / Rad;
        double big = m + ecc * Sin(m);
        for (int k = 0; k < 10; k++)
        {
            double delta = (m - (big - ecc * Sin(big))) / (1 - e * Cos(big));
            big += delta;
            if (Math.Abs(delta) < 1e-7) break;
        }
        double xp = a * (Cos(big) - e), yp = a * Math.Sqrt(1 - e * e) * Sin(big);
        double x = (Cos(omega) * Cos(node) - Sin(omega) * Sin(node) * Cos(i)) * xp + (-Sin(omega) * Cos(node) - Cos(omega) * Sin(node) * Cos(i)) * yp;
        double y = (Cos(omega) * Sin(node) + Sin(omega) * Cos(node) * Cos(i)) * xp + (-Sin(omega) * Sin(node) + Cos(omega) * Cos(node) * Cos(i)) * yp;
        double z = Sin(omega) * Sin(i) * xp + Cos(omega) * Sin(i) * yp;
        return (x, y, z);
    }

    /// <summary>A planet's geocentric ecliptic longitude and latitude in degrees.</summary>
    public static (double Longitude, double Latitude) PlanetEcliptic(Planet planet, DateTime utc)
    {
        double d = Days(utc);
        var p = Heliocentric(Elements[(int)planet], d);
        var earth = Heliocentric(EarthElements, d);
        double x = p.X - earth.X, y = p.Y - earth.Y, z = p.Z - earth.Z;
        return (Normalize(Math.Atan2(y, x) / Rad), Math.Atan2(z, Math.Sqrt(x * x + y * y)) / Rad);
    }

    /// <summary>Degrees between the planet and the sun as seen from Earth.</summary>
    public static double Elongation(Planet planet, DateTime utc)
    {
        var (lon, lat) = PlanetEcliptic(planet, utc);
        double sun = SunLongitude(Days(utc));
        return Math.Acos(Math.Clamp(Cos(lat) * Cos(lon - sun), -1, 1)) / Rad;
    }

    public static SkyPosition PlanetPosition(Planet planet, DateTime utc, double latitude, double longitude)
    {
        double d = Days(utc);
        var (lon, lat) = PlanetEcliptic(planet, utc);
        var (ra, dec) = EclipticToEquatorial(lon, lat, d);
        return Horizontal(ra, dec, d, latitude, longitude);
    }

    /// <summary>
    /// The planets that stand at least 10° up while the sky is dark (the sun 12° below the horizon) during the night
    /// after <paramref name="evening"/>, each at the time it is highest then.
    /// </summary>
    public static List<PlanetSighting> VisiblePlanets(DateTime eveningLocal, double latitude, double longitude, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var start = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(eveningLocal.Date.AddHours(12), DateTimeKind.Unspecified), zone);
        var sightings = new List<PlanetSighting>();
        foreach (var planet in Enum.GetValues<Planet>())
        {
            PlanetSighting? best = null;
            for (var t = start; t < start.AddHours(24); t += TimeSpan.FromMinutes(20))
            {
                if (Sun(t, latitude, longitude).Altitude > -12) continue;
                var position = PlanetPosition(planet, t, latitude, longitude);
                if (position.Altitude < 10) continue;
                if (best is null || position.Altitude > best.Position.Altitude)
                    best = new PlanetSighting(planet, TimeZoneInfo.ConvertTimeFromUtc(t, zone), position, Elongation(planet, t));
            }
            if (best is not null) sightings.Add(best);
        }
        return sightings;
    }

    /// <summary>"N", "NE", ... for an azimuth.</summary>
    public static string Direction(double azimuth) =>
        new[] { "N", "NE", "E", "SE", "S", "SW", "W", "NW" }[(int)Math.Round(Normalize(azimuth) / 45) % 8];

    // ------------------------------------------------------------------ Showers and eclipses

    private static readonly (int Month, int Day, string Name, int Rate)[] Showers =
    {
        (1, 3, "Quadrantids", 110), (4, 22, "Lyrids", 18), (5, 6, "Eta Aquariids", 50), (7, 30, "Southern Delta Aquariids", 25),
        (8, 12, "Perseids", 100), (10, 8, "Draconids", 10), (10, 21, "Orionids", 20), (11, 17, "Leonids", 15),
        (12, 14, "Geminids", 150), (12, 22, "Ursids", 10),
    };

    /// <summary>Eclipses to 2030 (UTC date of the greatest eclipse).</summary>
    private static readonly (string Date, string Kind)[] Eclipses =
    {
        ("2026-02-17", "Annular solar eclipse"), ("2026-03-03", "Total lunar eclipse"), ("2026-08-12", "Total solar eclipse"),
        ("2026-08-28", "Partial lunar eclipse"), ("2027-02-06", "Annular solar eclipse"), ("2027-02-20", "Penumbral lunar eclipse"),
        ("2027-07-18", "Penumbral lunar eclipse"), ("2027-08-02", "Total solar eclipse"), ("2027-08-17", "Penumbral lunar eclipse"),
        ("2028-01-12", "Partial lunar eclipse"), ("2028-01-26", "Annular solar eclipse"), ("2028-07-06", "Partial lunar eclipse"),
        ("2028-07-22", "Total solar eclipse"), ("2028-12-31", "Total lunar eclipse"), ("2029-01-14", "Partial solar eclipse"),
        ("2029-06-12", "Partial solar eclipse"), ("2029-06-26", "Total lunar eclipse"), ("2029-07-11", "Partial solar eclipse"),
        ("2029-12-05", "Partial solar eclipse"), ("2029-12-20", "Total lunar eclipse"), ("2030-06-01", "Annular solar eclipse"),
        ("2030-06-15", "Partial lunar eclipse"), ("2030-11-25", "Total solar eclipse"), ("2030-12-09", "Penumbral lunar eclipse"),
    };

    /// <summary>The meteor shower peaks and eclipses from <paramref name="from"/> on, soonest first.</summary>
    public static List<SkyEvent> UpcomingEvents(DateOnly from, int count)
    {
        var events = new List<SkyEvent>();
        for (int year = from.Year; year <= from.Year + 1; year++)
            foreach (var (month, day, name, rate) in Showers)
                events.Add(new SkyEvent(new DateTime(year, month, day), name, $"shower:{rate}"));
        foreach (var (date, kind) in Eclipses)
            events.Add(new SkyEvent(DateTime.Parse(date, System.Globalization.CultureInfo.InvariantCulture), kind, "eclipse"));
        var start = from.ToDateTime(TimeOnly.MinValue);
        return events.Where(e => e.Date >= start).OrderBy(e => e.Date).Take(count).ToList();
    }
}
