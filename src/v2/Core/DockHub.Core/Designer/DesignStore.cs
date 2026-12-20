using System.Text.Json.Nodes;

namespace DockHub.Core.Designer;

/// <summary>One design in the community store: who made it, what it is, and the design itself.</summary>
public sealed record StoreEntry(string Id, string Name, string Author, string Description, WidgetDesign Design);

/// <summary>
/// The community widget store: a list of designs kept in DockHub's GitHub repository (store/widgets.json), added by pull
/// request and reviewed there. Installing one puts its design on the dock; a design is data, never code, and every
/// entry is checked as the designer checks it.
/// </summary>
public static class DesignStore
{
    public const string IndexUrl = "https://raw.githubusercontent.com/sametgurtuna/DockHub/master/store/widgets.json";
    public const int MaxEntries = 200;

    public static async Task<List<StoreEntry>> LoadAsync()
        => Parse(await DesignFetch.JsonAsync(IndexUrl).ConfigureAwait(false));

    public static List<StoreEntry> Parse(JsonNode? root)
    {
        var entries = new List<StoreEntry>();
        if (root?["widgets"] is not JsonArray list) return entries;
        var seen = new HashSet<string>();
        foreach (var item in list.OfType<JsonObject>())
        {
            if (entries.Count >= MaxEntries) break;
            string? id = Str(item, "id");
            if (id is null || id.Length is 0 or > 40 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') || !seen.Add(id)) continue;
            if (WidgetDesign.From(item["design"], out _) is not { } design) continue;
            entries.Add(new(id, Clip(Str(item, "name") ?? design.Name, WidgetDesign.MaxName), Clip(Str(item, "author") ?? "", 40),
                Clip(Str(item, "description") ?? "", 200), design));
        }
        return entries;
    }

    private static string? Str(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue(out string? s) ? s.Trim() : null;

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];
}
