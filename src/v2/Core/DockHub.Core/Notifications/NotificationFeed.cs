using System.Text;
using System.Xml;

namespace DockHub.Core.Notifications;

/// <summary>A notification in the center: Windows' (from its notification list) or one DockHub showed itself.</summary>
public sealed record NotificationItem(string Key, string AppId, string App, string Title, string Body, DateTime At, bool FromDockHub = false);

/// <summary>Notifications of one app, newest first.</summary>
public sealed record NotificationGroup(string AppId, string App, IReadOnlyList<NotificationItem> Items)
{
    public DateTime Newest => Items.Count > 0 ? Items[0].At : DateTime.MinValue;
}

/// <summary>
/// Reads what Windows keeps of a toast (its XML payload and the app's id) into a line for the center, and groups them.
/// Windows' own list is only read, never changed: clearing happens in Windows' notification center.
/// </summary>
public static class NotificationFeed
{
    public const string DockHubId = "DockHub";

    /// <summary>The title and the other lines of a toast's XML; null when it isn't a toast with text.</summary>
    public static (string Title, string Body)? ParseToast(byte[]? payload)
    {
        if (payload is null || payload.Length == 0 || payload.Length > 256 * 1024) return null;
        string xml = Encoding.UTF8.GetString(payload).TrimStart('\uFEFF', '\0').TrimEnd('\0');
        return ParseToast(xml);
    }

    public static (string Title, string Body)? ParseToast(string xml)
    {
        var doc = new XmlDocument { XmlResolver = null };
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            doc.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }
        // The first binding (ToastGeneric, or an old template): its text elements in order, the first being the title.
        var binding = doc.SelectSingleNode("/toast/visual/binding");
        if (binding is null) return null;
        var lines = binding.SelectNodes("text")!.Cast<XmlNode>()
            .Where(t => t.Attributes?["placement"]?.Value is null or "")
            .Select(t => Clean(t.InnerText)).Where(t => t.Length > 0).ToList();
        if (lines.Count == 0) return null;
        return (Short(lines[0], 120), Short(string.Join(" ", lines.Skip(1)), 400));
    }

    /// <summary>
    /// An app's name from its id: a packaged app's family name ("Microsoft.WindowsStore_8wekyb3d8bbwe!App" is
    /// "WindowsStore"), a program's file name ("...\WindowsPowerShell\v1.0\powershell.exe" is "powershell"), or the id.
    /// The dock replaces it with the name from the Start menu when it knows the app.
    /// </summary>
    public static string AppName(string appId)
    {
        if (appId.Length == 0) return "Windows";
        string id = appId;
        int bang = id.IndexOf('!');
        if (bang > 0 && !id.Contains('\\'))
        {
            string family = id[..bang];
            int underscore = family.LastIndexOf('_');
            if (underscore > 0) family = family[..underscore];
            string last = family.Split('.').LastOrDefault(p => p.Length > 0) ?? family;
            return Words(last);
        }
        if (id.Contains('\\') || id.Contains('/'))
        {
            string file = id.Split('\\', '/').Last(p => p.Length > 0);
            return Path.GetFileNameWithoutExtension(file) is { Length: > 0 } n ? n : file;
        }
        return id;
    }

    /// <summary>Grouped by app, the newest group first; at most <paramref name="perGroup"/> in a group.</summary>
    public static List<NotificationGroup> Group(IEnumerable<NotificationItem> items, int perGroup = 20)
        => [.. items
            .GroupBy(i => i.AppId, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var list = g.OrderByDescending(i => i.At).Take(perGroup).ToList();
                return new NotificationGroup(g.Key, list[0].App, list);
            })
            .OrderByDescending(g => g.Newest)];

    /// <summary>A short "now", "5 min", "14:20" or "Mon" for when it came.</summary>
    public static string When(DateTime at, DateTime now, string code)
    {
        var ago = now - at;
        if (ago < TimeSpan.FromMinutes(1)) return Language.Phrases.Pick(code, "now", "şimdi");
        if (ago < TimeSpan.FromHours(1)) return Language.Phrases.Pick(code, $"{(int)ago.TotalMinutes} min", $"{(int)ago.TotalMinutes} dk");
        if (at.Date == now.Date) return at.ToString("t");
        if (ago < TimeSpan.FromDays(6)) return at.ToString("ddd");
        return at.ToString("d");
    }

    /// <summary>Which of the new list weren't in the old one (by key), for the notch's live line.</summary>
    public static List<NotificationItem> Arrived(IReadOnlyCollection<NotificationItem> before, IEnumerable<NotificationItem> now)
    {
        var known = before.Select(i => i.Key).ToHashSet();
        return [.. now.Where(i => !known.Contains(i.Key)).OrderBy(i => i.At)];
    }

    private static string Clean(string text) => string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Short(string text, int max) => text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";

    /// <summary>"WindowsStore" is "Windows Store".</summary>
    private static string Words(string name)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && char.IsLower(name[i - 1])) sb.Append(' ');
            sb.Append(name[i]);
        }
        return sb.ToString();
    }
}
