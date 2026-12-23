using System.Globalization;
using DockHub.Core.Automations;
using System.Text.Json.Serialization;

namespace DockHub.Core.Focus;

/// <summary>What focus mode pauses: apps by executable name and sites by words in a browser's tab title.</summary>
public static class FocusRules
{
    /// <summary>Browsers whose window title is the open tab's title.</summary>
    public static readonly IReadOnlySet<string> Browsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "zen", "librewolf", "waterfox", "chromium", "iexplore",
    };

    /// <summary>"steam, discord" or one per line, normalized; empty entries dropped.</summary>
    public static List<string> ParseList(string? text)
        => (text ?? "").Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static string JoinList(IEnumerable<string>? items) => string.Join(", ", items ?? Array.Empty<string>());

    /// <summary>Is <paramref name="exe"/> one of the apps to pause? Names, "Steam.exe" and paths all match "steam".</summary>
    public static bool IsBlockedApp(string? exe, IEnumerable<string>? apps)
    {
        if (string.IsNullOrWhiteSpace(exe) || apps is null) return false;
        var name = AppRules.NormalizeApp(exe);
        return apps.Any(a => !string.IsNullOrWhiteSpace(a) && AppRules.NormalizeApp(a) == name);
    }

    /// <summary>
    /// The site word found in a browser's title ("YouTube" in "Music - YouTube - Google Chrome"), or null. "youtube.com"
    /// also matches "YouTube": the part before the first dot is enough, as titles rarely show the address.
    /// </summary>
    public static string? BlockedSite(string? exe, string? title, IEnumerable<string>? sites)
    {
        if (string.IsNullOrWhiteSpace(exe) || string.IsNullOrWhiteSpace(title) || sites is null) return null;
        if (!Browsers.Contains(AppRules.NormalizeApp(exe))) return null;
        foreach (var site in sites)
        {
            var word = SiteWord(site);
            if (word.Length >= 2 && title.Contains(word, StringComparison.OrdinalIgnoreCase)) return site.Trim();
        }
        return null;
    }

    /// <summary>"https://www.youtube.com/feed" → "youtube"; "Reddit" stays "Reddit".</summary>
    public static string SiteWord(string site)
    {
        var s = site.Trim();
        int scheme = s.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0) s = s[(scheme + 3)..];
        s = s.Split('/', '?', '#')[0];
        if (s.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) s = s[4..];
        // A host: the name part. "x.com" stays "x.com" (one letter would match everything).
        if (s.Contains('.') && !s.Contains(' '))
        {
            var first = s.Split('.')[0];
            return first.Length >= 3 ? first : s;
        }
        return s;
    }
}

/// <summary>
/// Local screen time: seconds per app per day, and focus seconds per day. Kept on this PC only
/// (screen-time.json), for 60 days.
/// </summary>
public sealed class ScreenTimeLog
{
    public const int KeepDays = 60;
    public const string FocusKey = "@focus";

    /// <summary>"yyyy-MM-dd" → app → seconds. The app "@focus" counts time in focus mode.</summary>
    [JsonPropertyName("days")]
    public Dictionary<string, Dictionary<string, int>> Days { get; set; } = new();

    /// <summary>Executable name → the app's own name ("code" → "Visual Studio Code").</summary>
    [JsonPropertyName("names")]
    public Dictionary<string, string> Names { get; set; } = new();

    public static string DayKey(DateTime day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public void Add(DateTime when, string app, int seconds)
    {
        if (seconds <= 0 || string.IsNullOrWhiteSpace(app)) return;
        var key = DayKey(when);
        if (!Days.TryGetValue(key, out var apps)) Days[key] = apps = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        apps[app] = apps.TryGetValue(app, out var before) ? before + seconds : seconds;
    }

    /// <summary>Forgets days older than <see cref="KeepDays"/> and names no day uses. True if anything went.</summary>
    public bool Prune(DateTime today)
    {
        var oldest = DayKey(today.Date.AddDays(-(KeepDays - 1)));
        var old = Days.Keys.Where(k => string.CompareOrdinal(k, oldest) < 0).ToList();
        foreach (var k in old) Days.Remove(k);
        var used = Days.Values.SelectMany(d => d.Keys).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unused = Names.Keys.Where(n => !used.Contains(n)).ToList();
        foreach (var n in unused) Names.Remove(n);
        return old.Count > 0 || unused.Count > 0;
    }

    /// <summary>Seconds per app over the days from <paramref name="from"/> to <paramref name="to"/> (both included), most used first. Focus time is left out.</summary>
    public List<(string App, int Seconds)> Apps(DateTime from, DateTime to)
    {
        var total = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var day = from.Date; day <= to.Date; day = day.AddDays(1))
        {
            if (!Days.TryGetValue(DayKey(day), out var apps)) continue;
            foreach (var (app, seconds) in apps)
                if (app != FocusKey) total[app] = total.TryGetValue(app, out var b) ? b + seconds : seconds;
        }
        return total.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => (p.Key, p.Value)).ToList();
    }

    /// <summary>Screen time of one day (every app, without focus).</summary>
    public int Total(DateTime day)
        => Days.TryGetValue(DayKey(day), out var apps) ? apps.Where(p => p.Key != FocusKey).Sum(p => p.Value) : 0;

    public int Focus(DateTime day)
        => Days.TryGetValue(DayKey(day), out var apps) && apps.TryGetValue(FocusKey, out var s) ? s : 0;

    /// <summary>The seven days ending today, oldest first.</summary>
    public List<(DateTime Day, int Seconds, int Focus)> Week(DateTime today)
        => Enumerable.Range(0, 7).Select(i => today.Date.AddDays(i - 6)).Select(d => (d, Total(d), Focus(d))).ToList();

    public string NameOf(string app) => Names.TryGetValue(app, out var name) && name.Length > 0 ? name : app;
}
