using System.Globalization;
using System.Text.Json;

namespace CustomDock.Core;

/// <summary>Bands of the air quality indexes and pollen counts.</summary>
public static class AirMath
{
    /// <summary>0 good to 5 extremely poor, on the European scale (Copernicus CAMS).</summary>
    public static int EuropeanBand(double aqi) => aqi switch { < 20 => 0, < 40 => 1, < 60 => 2, < 80 => 3, < 100 => 4, _ => 5 };

    /// <summary>0 good to 5 hazardous, on the US EPA scale.</summary>
    public static int UsBand(double aqi) => aqi switch { <= 50 => 0, <= 100 => 1, <= 150 => 2, <= 200 => 3, <= 300 => 4, _ => 5 };

    public static string EuropeanName(int band) => band switch
    {
        0 => "Good", 1 => "Fair", 2 => "Moderate", 3 => "Poor", 4 => "Very poor", _ => "Extremely poor",
    };

    public static string UsName(int band) => band switch
    {
        0 => "Good", 1 => "Moderate", 2 => "Unhealthy for sensitive groups", 3 => "Unhealthy", 4 => "Very unhealthy", _ => "Hazardous",
    };

    public static string BrushFor(int band) => band switch
    {
        0 => "AccentGreenBrush", 1 => "AccentCyanBrush", 2 => "AccentYellowBrush", 3 => "AccentOrangeBrush", _ => "AccentRedBrush",
    };

    /// <summary>0 none, 1 low, 2 moderate, 3 high, from grains per cubic metre.</summary>
    public static int PollenBand(double grains) => grains switch { < 1 => 0, < 20 => 1, < 100 => 2, _ => 3 };

    public static string PollenName(int band) => band switch { 0 => "None", 1 => "Low", 2 => "Moderate", _ => "High" };
}

/// <summary>When a price alarm rings.</summary>
public static class PriceAlarm
{
    /// <summary>
    /// Whether the price went from one side of <paramref name="threshold"/> to the other between two readings: up
    /// through it for an "above" alarm, down through it for a "below" one. The first reading (no previous) never rings.
    /// </summary>
    public static bool Crossed(double? previous, double current, double threshold, bool above) =>
        previous is { } before && (above ? before < threshold && current >= threshold : before > threshold && current <= threshold);
}

/// <summary>Days to an event, and the next date of a yearly one.</summary>
public static class DayMath
{
    public static int DaysUntil(DateOnly today, DateOnly day) => day.DayNumber - today.DayNumber;

    /// <summary>The next time a yearly day comes, today included; 29 February falls on the 28th in other years.</summary>
    public static DateOnly NextYearly(DateOnly today, int month, int day)
    {
        DateOnly In(int year) => new(year, month, Math.Min(day, DateTime.DaysInMonth(year, month)));
        var thisYear = In(today.Year);
        return thisYear >= today ? thisYear : In(today.Year + 1);
    }

    /// <summary>The age a birthday makes (or the anniversary's number), when the first year is known.</summary>
    public static int? Turns(int? firstYear, DateOnly next) => firstYear is { } year && year < next.Year ? next.Year - year : null;
}

/// <summary>Dice, coins and the decision wheel.</summary>
public static class Chance
{
    public static int[] Dice(Random random, int count, int sides = 6) =>
        Enumerable.Range(0, Math.Clamp(count, 1, 6)).Select(_ => random.Next(1, Math.Max(2, sides) + 1)).ToArray();

    /// <summary>The options of the wheel: one per line or separated by commas, blank ones dropped, at most 12.</summary>
    public static List<string> Options(string text) =>
        text.Split(new[] { '\n', '\r', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(o => o.Length > 0).Take(12).ToList();

    /// <summary>
    /// The wheel's end angle for the chosen slice: whole turns plus the angle that puts the middle of
    /// <paramref name="index"/> under the pointer at the top (slices clockwise from the top).
    /// </summary>
    public static double WheelAngle(int index, int count, int turns, double jitter = 0)
    {
        double slice = 360.0 / count;
        double middle = index * slice + slice / 2 + Math.Clamp(jitter, -0.4, 0.4) * slice;
        return turns * 360 + (360 - middle);
    }

    /// <summary>Which slice is under the pointer at <paramref name="angle"/>.</summary>
    public static int SliceAt(double angle, int count)
    {
        double slice = 360.0 / count;
        double under = ((360 - angle % 360) % 360 + 360) % 360;
        return (int)(under / slice) % count;
    }
}

public enum MatchState { Scheduled, Live, Finished }

/// <param name="HomeShort">The team's abbreviation ("FEN").</param>
/// <param name="HomeNick">The team's short name ("Man City", "Istanbul BB").</param>
public sealed record MatchInfo(string Id, string League, DateTime Start, MatchState State, string Detail,
    string Home, string Away, int? HomeScore, int? AwayScore, string? HomeShort, string? AwayShort,
    string? HomeNick = null, string? AwayNick = null)
{
    public bool Involves(IEnumerable<string> teams) => teams.Any(t => Is(t, Home, HomeShort, HomeNick) || Is(t, Away, AwayShort, AwayNick));

    private static bool Is(string wanted, string name, string? abbreviation, string? nick) =>
        SportsParser.Same(wanted, name)
        || abbreviation is not null && SportsParser.Same(wanted, abbreviation)
        || nick is not null && SportsParser.Same(wanted, nick);
}

public sealed record RaceInfo(string Name, string Circuit, string Country, DateTime Start, int Round);

public sealed record RaceResult(string Name, IReadOnlyList<string> Podium);

public sealed record DriverStanding(int Position, string Driver, string Team, double Points);

/// <summary>Reads ESPN's public scoreboards (football, basketball) and Jolpica's Formula 1 data (the Ergast format).</summary>
public static class SportsParser
{
    /// <summary>
    /// Nicknames people type for a team, and the name ESPN uses (both folded). ESPN writes Turkish names without their
    /// letters ("Fenerbahce", "Besiktas") and German ones in English ("Bayern Munich", "FC Cologne").
    /// </summary>
    private static readonly Dictionary<string, string> Nicknames = new()
    {
        ["gs"] = "galatasaray", ["cimbom"] = "galatasaray", ["fb"] = "fenerbahce", ["bjk"] = "besiktas", ["ts"] = "trabzonspor",
        ["basaksehir"] = "istanbul basaksehir", ["man united"] = "manchester united", ["man utd"] = "manchester united",
        ["man u"] = "manchester united", ["man city"] = "manchester city", ["spurs"] = "tottenham hotspur",
        ["wolves"] = "wolverhampton wanderers", ["barca"] = "barcelona", ["atleti"] = "atletico madrid",
        ["bayern munchen"] = "bayern munich", ["koln"] = "fc cologne", ["fc koln"] = "fc cologne", ["gladbach"] = "borussia monchengladbach",
        ["bvb"] = "borussia dortmund", ["psg"] = "paris saint germain", ["om"] = "marseille", ["inter"] = "internazionale",
        ["juve"] = "juventus", ["lakers"] = "los angeles lakers", ["warriors"] = "golden state warriors",
    };

    /// <summary>
    /// Team names match ignoring case, accents and punctuation, when one contains the other ("Galatasaray" and
    /// "Galatasaray SK") and for common nicknames ("GS", "Man Utd", "Köln").
    /// </summary>
    public static bool Same(string wanted, string name)
    {
        string a = Fold(wanted), b = Fold(name);
        if (a.Length == 0 || b.Length == 0) return false;
        if (Nicknames.TryGetValue(a, out var full) && (b == full || b.Contains(full, StringComparison.Ordinal))) return true;
        return a == b || a.Length >= 4 && b.Contains(a, StringComparison.Ordinal) || b.Length >= 4 && a.Contains(b, StringComparison.Ordinal);
    }

    private static string Fold(string text)
    {
        var decomposed = text.Replace('ı', 'i').Replace('İ', 'i').ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
        var builder = new System.Text.StringBuilder();
        foreach (char c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) builder.Append(c);
            else if (builder.Length > 0 && builder[^1] != ' ') builder.Append(' ');
        }
        return builder.ToString().Trim();
    }

    /// <summary>
    /// How long one day's scoreboard is kept. ESPN takes one day at a time (a range of days is refused), so the week is
    /// asked for day by day: today and any day with a match on or about to start as often as <paramref name="keep"/>,
    /// days that are over twice a day, and the coming days every three hours.
    /// </summary>
    public static TimeSpan DayKeep(DateTime day, DateTime today, IReadOnlyList<MatchInfo>? matches, DateTime nowUtc, TimeSpan keep)
    {
        if (day.Date == today.Date) return keep;
        if (matches is not null && matches.Any(m => m.State == MatchState.Live
                                                    || m.State == MatchState.Scheduled && m.Start - nowUtc < TimeSpan.FromHours(3)))
            return keep;
        return day.Date < today.Date ? TimeSpan.FromHours(12) : TimeSpan.FromHours(3);
    }

    public static List<MatchInfo> Scoreboard(string json, string league)
    {
        var matches = new List<MatchInfo>();
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array) return matches;
        foreach (var e in events.EnumerateArray())
        {
            try
            {
                string id = Str(e, "id") ?? "";
                if (!DateTimeOffset.TryParse(Str(e, "date"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var start)) continue;
                var status = e.TryGetProperty("status", out var s) && s.TryGetProperty("type", out var t) ? t : default;
                string state = status.ValueKind == JsonValueKind.Object ? Str(status, "state") ?? "pre" : "pre";
                string detail = status.ValueKind == JsonValueKind.Object ? Str(status, "shortDetail") ?? Str(status, "detail") ?? "" : "";
                if (!e.TryGetProperty("competitions", out var competitions) || competitions.GetArrayLength() == 0) continue;
                var competitors = competitions[0].GetProperty("competitors");
                JsonElement? home = null, away = null;
                foreach (var c in competitors.EnumerateArray())
                {
                    if (Str(c, "homeAway") == "home") home = c;
                    else away = c;
                }
                if (home is null || away is null) continue;
                string Name(JsonElement c) => c.TryGetProperty("team", out var team) ? Str(team, "displayName") ?? Str(team, "name") ?? "?" : "?";
                string? Short(JsonElement c) => c.TryGetProperty("team", out var team) ? Str(team, "abbreviation") : null;
                string? Nick(JsonElement c) => c.TryGetProperty("team", out var team) ? Str(team, "shortDisplayName") : null;
                int? Score(JsonElement c) => state == "pre" ? null : int.TryParse(Str(c, "score"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;
                var matchState = state switch { "in" => MatchState.Live, "post" => MatchState.Finished, _ => MatchState.Scheduled };
                matches.Add(new MatchInfo(id, league, start.UtcDateTime, matchState, detail, Name(home.Value), Name(away.Value),
                    Score(home.Value), Score(away.Value), Short(home.Value), Short(away.Value), Nick(home.Value), Nick(away.Value)));
            }
            catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
            {
                // One odd event doesn't hide the others.
            }
        }
        return matches.OrderBy(m => m.Start).ToList();
    }

    private static string? Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? value.ValueKind switch { JsonValueKind.String => value.GetString(), JsonValueKind.Number => value.GetRawText(), _ => null }
            : null;

    private static JsonElement? Races(string json, out JsonDocument document)
    {
        document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty("MRData", out var data) && data.TryGetProperty("RaceTable", out var table)
               && table.TryGetProperty("Races", out var races) && races.ValueKind == JsonValueKind.Array ? races : null;
    }

    private static RaceInfo? Race(JsonElement race)
    {
        string date = Str(race, "date") ?? "";
        string time = Str(race, "time") ?? "12:00:00Z";
        if (!DateTimeOffset.TryParse($"{date}T{time}", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var start)) return null;
        var circuit = race.TryGetProperty("Circuit", out var c) ? c : default;
        string country = circuit.ValueKind == JsonValueKind.Object && circuit.TryGetProperty("Location", out var location) ? Str(location, "country") ?? "" : "";
        return new RaceInfo(Str(race, "raceName") ?? "", Str(circuit, "circuitName") ?? "", country, start.UtcDateTime,
            int.TryParse(Str(race, "round"), out int round) ? round : 0);
    }

    /// <summary>The races of a season (…/f1/current.json), in order.</summary>
    public static List<RaceInfo> Schedule(string json)
    {
        var races = Races(json, out var document);
        using (document)
            return races is { } list ? list.EnumerateArray().Select(Race).OfType<RaceInfo>().OrderBy(r => r.Start).ToList() : new();
    }

    /// <summary>The last race's podium (…/f1/current/last/results.json).</summary>
    public static RaceResult? LastResult(string json)
    {
        var races = Races(json, out var document);
        using (document)
        {
            if (races is not { } list || list.GetArrayLength() == 0) return null;
            var race = list[list.GetArrayLength() - 1];
            if (!race.TryGetProperty("Results", out var results)) return null;
            var podium = results.EnumerateArray().Take(3).Select(Driver).ToList();
            return new RaceResult(Str(race, "raceName") ?? "", podium);
        }
    }

    private static string Driver(JsonElement entry)
    {
        if (!entry.TryGetProperty("Driver", out var driver)) return "?";
        return $"{Str(driver, "givenName")} {Str(driver, "familyName")}".Trim();
    }

    /// <summary>The drivers' championship (…/f1/current/driverStandings.json).</summary>
    public static List<DriverStanding> Standings(string json)
    {
        using var document = JsonDocument.Parse(json);
        var list = new List<DriverStanding>();
        if (!document.RootElement.TryGetProperty("MRData", out var data) || !data.TryGetProperty("StandingsTable", out var table)
            || !table.TryGetProperty("StandingsLists", out var lists) || lists.GetArrayLength() == 0) return list;
        foreach (var entry in lists[0].GetProperty("DriverStandings").EnumerateArray())
        {
            string team = entry.TryGetProperty("Constructors", out var constructors) && constructors.GetArrayLength() > 0
                ? Str(constructors[0], "name") ?? "" : "";
            list.Add(new DriverStanding(int.TryParse(Str(entry, "position"), out int p) ? p : list.Count + 1, Driver(entry), team,
                double.TryParse(Str(entry, "points"), NumberStyles.Float, CultureInfo.InvariantCulture, out double points) ? points : 0));
        }
        return list;
    }

    /// <summary>A goal (or basket) for a followed match: the score went up since the last look.</summary>
    public static bool Scored(MatchInfo? before, MatchInfo now) =>
        before is not null && now.State == MatchState.Live
        && ((now.HomeScore ?? 0) > (before.HomeScore ?? 0) || (now.AwayScore ?? 0) > (before.AwayScore ?? 0));
}
