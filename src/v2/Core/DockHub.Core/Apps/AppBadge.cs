using System.Text.RegularExpressions;

namespace DockHub.Core.Apps;

/// <summary>
/// A badge read from an app's window titles, as 1.x reads it: a count such as "(3) Inbox" or "Chat [12+]", or a dot
/// for titles marked with "•" or "*" (unsaved or unread).
/// </summary>
public readonly partial record struct AppBadge(string? Count, bool Dot)
{
    public static readonly AppBadge None = new(null, false);

    public bool Shown => Count is not null || Dot;

    /// <summary>The first count found in any title, else a dot if some title carries a marker.</summary>
    public static AppBadge FromTitles(IEnumerable<string?> titles)
    {
        bool dot = false;
        foreach (var title in titles)
        {
            if (string.IsNullOrWhiteSpace(title)) continue;
            var match = CountPattern().Match(title);
            if (match.Success)
                return new(match.Groups[1].Value.Length > 0 ? match.Groups[1].Value : match.Groups[2].Value, dot);
            if (title.StartsWith('•') || title.StartsWith('*') || title.Contains(" • ") || title.Contains(" * "))
                dot = true;
        }
        return new(null, dot);
    }

    [GeneratedRegex(@"(?:^|[\(\[])\s*(\d{1,4}\+?)\s*(?:[\)\]]|$)|[\(\[]\s*(\d{1,4}\+?)\s*[\)\]]")]
    private static partial Regex CountPattern();
}
