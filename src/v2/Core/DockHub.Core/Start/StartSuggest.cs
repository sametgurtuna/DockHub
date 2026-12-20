namespace DockHub.Core.Start;

/// <summary>One opening of an app from the Start menu, kept to suggest it at the same time of day.</summary>
public sealed record StartOpen(string Id, DateTimeOffset At);

/// <summary>
/// Suggestions for now: the apps opened around this time of day lately (an hour either side), the recent openings and
/// the same kind of day (a workday or the weekend) counting more. Nothing is suggested from too little history.
/// </summary>
public static class StartSuggest
{
    /// <summary>How many openings are kept: about a month of an ordinary day's use.</summary>
    public const int Keep = 300;

    /// <summary>The score an app needs: two or three openings at this time lately.</summary>
    public const double Enough = 2;

    public static void Record(List<StartOpen> opens, string id, DateTimeOffset at)
    {
        opens.Add(new StartOpen(id, at));
        if (opens.Count > Keep) opens.RemoveRange(0, opens.Count - Keep);
    }

    public static IReadOnlyList<StartApp> ForNow(IEnumerable<StartOpen> opens, IEnumerable<StartApp> apps, DateTimeOffset now,
        int count, IReadOnlyCollection<string> skip)
    {
        var scores = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var open in opens)
        {
            var at = open.At.ToOffset(now.Offset);
            if (at > now) continue;
            double hours = Math.Abs((at.TimeOfDay - now.TimeOfDay).TotalHours);
            hours = Math.Min(hours, 24 - hours);
            if (hours >= 2) continue;
            double near = hours <= 1 ? 1 - hours / 2 : (2 - hours) / 2;
            double recent = Math.Pow(0.5, (now - at).TotalDays / StartUsage.HalfLife.TotalDays);
            double day = IsWeekend(at) == IsWeekend(now) ? 1 : 0.5;
            scores[open.Id] = scores.GetValueOrDefault(open.Id) + near * recent * day;
        }
        return apps.Where(a => !skip.Contains(a.Id) && scores.GetValueOrDefault(a.Id) >= Enough)
            .OrderByDescending(a => scores[a.Id]).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(count)
            .ToList();
    }

    private static bool IsWeekend(DateTimeOffset at) => at.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
}

/// <summary>A file or folder Windows lists as used lately (a shortcut in its Recent folder).</summary>
public sealed record RecentItem(string Name, string Shortcut, DateTime Used);

/// <summary>Windows' recent files as the Start menu shows them: newest first, by the name the shortcut stands for.</summary>
public static class RecentItems
{
    public static IReadOnlyList<RecentItem> From(IEnumerable<(string Path, DateTime Modified)> shortcuts, int count) =>
        shortcuts.Where(s => s.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            .Select(s => new RecentItem(NameOf(s.Path), s.Path, s.Modified))
            .Where(r => r.Name.Length > 0)
            .GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(r => r.Used).First())
            .OrderByDescending(r => r.Used)
            .Take(count)
            .ToList();

    /// <summary>"C:\…\report.docx.lnk" is "report.docx" (Windows paths read the same on any system).</summary>
    private static string NameOf(string path)
    {
        string file = path[(path.LastIndexOfAny(['\\', '/']) + 1)..];
        return file[..^".lnk".Length];
    }
}
