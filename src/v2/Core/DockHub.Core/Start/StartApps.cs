using System.Globalization;
using System.Text;

namespace DockHub.Core.Start;

/// <summary>
/// An app the Start menu lists: its name, what opens it (a path, or "shell:AppsFolder\" and a Store app's id), and a
/// stable id (the launch path in lower case) under which it is pinned and counted.
/// </summary>
public sealed record StartApp(string Name, string Launch, StartCategory Category)
{
    public string Id { get; } = Launch.ToLowerInvariant();
}

/// <summary>The Start menu's automatic categories.</summary>
public enum StartCategory { Productivity, Development, Internet, Communication, Media, Creative, Games, System, Other }

/// <summary>How the Start menu sorts apps into categories: from words in the app's name and launch path.</summary>
public static class StartCategories
{
    private static readonly (StartCategory Category, string[] Words)[] Rules =
    [
        (StartCategory.System, ["settings", "control panel", "task manager", "terminal", "powershell", "command prompt", "cmd.exe", "regedit",
            "registry", "device manager", "disk", "defragment", "event viewer", "services", "system", "windows tools", "administrative",
            "recovery", "backup", "uninstall", "driver", "bios", "file explorer", "explorer.exe", "notepad", "calculator", "clock", "snipping",
            "remote desktop", "magnifier", "narrator", "on-screen keyboard", "character map", "ayarlar", "görev yöneticisi", "hesap makinesi"]),
        (StartCategory.Development, ["visual studio", "vs code", "code.exe", "jetbrains", "intellij", "pycharm", "rider", "webstorm", "android studio",
            "git", "github", "docker", "postman", "sql", "node", "python", "wsl", "ubuntu", "debian", "unity", "unreal", "sublime", "notepad++",
            "cursor", "windsurf", "dev home", "developer"]),
        (StartCategory.Games, ["steam", "epic games", "gog", "battle.net", "ubisoft", "ea app", "origin", "xbox", "riot", "minecraft", "roblox",
            "solitaire", "game", "oyun"]),
        (StartCategory.Communication, ["discord", "slack", "teams", "zoom", "skype", "telegram", "whatsapp", "signal", "outlook", "mail",
            "thunderbird", "messenger", "webex"]),
        (StartCategory.Internet, ["edge", "chrome", "firefox", "opera", "brave", "vivaldi", "browser", "tor ", "filezilla", "qbittorrent",
            "utorrent", "vpn", "onedrive", "dropbox", "google drive"]),
        (StartCategory.Media, ["spotify", "vlc", "media player", "music", "itunes", "netflix", "prime video", "disney", "youtube", "audacity",
            "obs", "foobar", "winamp", "photos", "movies", "podcast", "plex", "kodi", "müzik", "fotoğraflar"]),
        (StartCategory.Creative, ["photoshop", "illustrator", "premiere", "after effects", "lightroom", "gimp", "inkscape", "krita", "blender",
            "figma", "paint", "davinci", "resolve", "affinity", "canva", "clipchamp", "capcut", "autocad", "sketchup", "fusion 360"]),
        (StartCategory.Productivity, ["word", "excel", "powerpoint", "onenote", "office", "microsoft access", "publisher", "notion", "obsidian", "evernote",
            "libreoffice", "acrobat", "pdf", "todo", "to do", "calendar", "takvim", "trello", "1password", "bitwarden", "keepass", "sticky notes"]),
    ];

    public static StartCategory Of(string name, string launch)
    {
        string text = (name + " " + launch).ToLower(CultureInfo.InvariantCulture);
        foreach (var (category, words) in Rules)
            foreach (string word in words)
                if (text.Contains(word, StringComparison.Ordinal)) return category;
        return StartCategory.Other;
    }
}

/// <summary>
/// How well an app's name matches what was typed, as 1.x's launcher scored it (0 = not at all). Case and accents don't
/// count, the same on every machine: "ciz" finds "Çizim", "ıs" finds "Isparta".
/// </summary>
public static class StartMatch
{
    public static int Score(string title, string? keywords, string query)
    {
        string q = Fold(query.Trim());
        if (q.Length == 0) return 1;
        string t = Fold(title);
        if (t.StartsWith(q, StringComparison.Ordinal)) return 100;
        int index = t.IndexOf(q, StringComparison.Ordinal);
        if (index > 0)
        {
            char before = t[index - 1];
            // The start of a word: "code" in "Visual Studio Code".
            return char.IsWhiteSpace(before) || before is '-' or '_' or '(' or '.' ? 80 : 60;
        }
        string compact = q.Replace(" ", "");
        if (compact.Length >= 2 && Initials(t).StartsWith(compact, StringComparison.Ordinal)) return 70;
        if (!string.IsNullOrEmpty(keywords) && Fold(keywords).Contains(q, StringComparison.Ordinal)) return 45;
        return IsSubsequence(t, q) ? 30 : 0;
    }

    /// <summary>Lower case without accents (Turkish dotless ı as i), for comparing.</summary>
    public static string Fold(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (char c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(c == 'ı' ? 'i' : char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    /// <summary>"vsc" for "visual studio code".</summary>
    private static string Initials(string title) =>
        new(title.Split([' ', '-', '_', '.'], StringSplitOptions.RemoveEmptyEntries).Select(w => w[0]).ToArray());

    /// <summary>"ntp" matches "notepad": every typed letter appears in order.</summary>
    private static bool IsSubsequence(string title, string query)
    {
        if (query.Length < 2) return false;
        int t = 0;
        foreach (char q in query)
        {
            if (char.IsWhiteSpace(q)) continue;
            t = title.IndexOf(q, t) + 1;
            if (t == 0) return false;
        }
        return true;
    }
}

/// <summary>
/// How often apps were opened from the Start menu lately: each opening adds one, and older ones count for less (half
/// after two weeks), so "frequent" follows what is used now.
/// </summary>
public static class StartUsage
{
    public static readonly TimeSpan HalfLife = TimeSpan.FromDays(14);

    /// <summary>Counts one opening of <paramref name="id"/>; every other count fades by the time since the last.</summary>
    public static void Opened(IDictionary<string, double> usage, string id, DateTimeOffset now, ref DateTimeOffset last)
    {
        if (last != default && now > last)
        {
            double factor = Math.Pow(0.5, (now - last).TotalDays / HalfLife.TotalDays);
            foreach (string key in usage.Keys.ToList())
            {
                double value = usage[key] * factor;
                if (value < 0.05) usage.Remove(key);
                else usage[key] = value;
            }
        }
        last = now;
        usage[id] = usage.TryGetValue(id, out double count) ? count + 1 : 1;
    }

    /// <summary>The most used apps that are still installed, most used first.</summary>
    public static IReadOnlyList<StartApp> Frequent(IReadOnlyDictionary<string, double> usage, IEnumerable<StartApp> apps, int count) =>
        apps.Where(a => usage.ContainsKey(a.Id))
            .OrderByDescending(a => usage[a.Id]).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(count)
            .ToList();
}

/// <summary>The Start menu's search over apps: the best matches first, the ones used more breaking ties.</summary>
public static class StartSearch
{
    public static IReadOnlyList<StartApp> Apps(string query, IEnumerable<StartApp> apps, IReadOnlyDictionary<string, double> usage, int count = 12) =>
        apps.Select(a => (App: a, Score: StartMatch.Score(a.Name, a.Category.ToString(), query)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score + Math.Min(15, usage.TryGetValue(x.App.Id, out double u) ? u * 3 : 0))
            .ThenBy(x => x.App.Name.Length)
            .ThenBy(x => x.App.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => x.App)
            .Take(count)
            .ToList();

    /// <summary>Apps by category, each category's apps by name; the categories in their fixed order, empty ones left out.</summary>
    public static IReadOnlyList<(StartCategory Category, IReadOnlyList<StartApp> Apps)> ByCategory(IEnumerable<StartApp> apps) =>
        apps.GroupBy(a => a.Category)
            .OrderBy(g => g.Key)
            .Select(g => (g.Key, (IReadOnlyList<StartApp>)g.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList()))
            .ToList();
}
