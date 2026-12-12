namespace CustomDock.Core;

/// <summary>
/// Which tiles the control center shows and in what order. Saved as a list of tile ids, a hidden tile with a "!" in
/// front, so it keeps its place for when it is shown again. Unknown ids (from a newer or older version) are dropped and
/// tiles missing from the list (new in this version) are added at the end, shown.
/// </summary>
public static class ControlCenterLayout
{
    public const string Connectivity = "connectivity";
    public const string Networks = "networks";
    public const string Display = "display";
    public const string Sound = "sound";
    public const string Power = "power";
    public const string Media = "media";
    public const string Shortcuts = "shortcuts";

    public static readonly IReadOnlyList<string> Default = new[] { Connectivity, Networks, Display, Sound, Power, Media, Shortcuts };

    public readonly record struct Entry(string Id, bool Visible);

    public static IReadOnlyList<Entry> Resolve(IEnumerable<string>? saved)
    {
        var result = new List<Entry>();
        foreach (var raw in saved ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            bool hidden = raw.StartsWith('!');
            string id = hidden ? raw[1..] : raw;
            if (!Default.Contains(id) || result.Any(e => e.Id == id)) continue;
            result.Add(new Entry(id, !hidden));
        }
        foreach (var id in Default)
            if (result.All(e => e.Id != id)) result.Add(new Entry(id, true));
        return result;
    }

    public static List<string> Save(IEnumerable<Entry> entries) => entries.Select(e => e.Visible ? e.Id : "!" + e.Id).ToList();

    /// <summary>The entries with the one at <paramref name="index"/> moved by <paramref name="by"/> places (clamped).</summary>
    public static List<Entry> Move(IReadOnlyList<Entry> entries, int index, int by)
    {
        var list = entries.ToList();
        if (index < 0 || index >= list.Count) return list;
        int target = Math.Clamp(index + by, 0, list.Count - 1);
        var entry = list[index];
        list.RemoveAt(index);
        list.Insert(target, entry);
        return list;
    }

    public static List<Entry> Toggle(IReadOnlyList<Entry> entries, string id)
        => entries.Select(e => e.Id == id ? e with { Visible = !e.Visible } : e).ToList();

    /// <summary>True when the saved list is the same as the default (nothing worth writing).</summary>
    public static bool IsDefault(IReadOnlyList<Entry> entries)
        => entries.Count == Default.Count && entries.Select(e => e.Id).SequenceEqual(Default) && entries.All(e => e.Visible);
}
