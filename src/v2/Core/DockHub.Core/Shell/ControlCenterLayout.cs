namespace DockHub.Core.Shell;

/// <summary>
/// Which tiles the control center shows and in what order: 1.x's "controlCenterTiles", a list of tile ids with a "!"
/// in front of a hidden one, so it keeps its place for when it is shown again. Unknown ids (from a newer or older
/// version) are dropped and tiles missing from the list are added at the end, shown. The same rules as 1.x, so the
/// order set there holds here.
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

    public static readonly IReadOnlyList<string> Default = [Connectivity, Networks, Display, Sound, Power, Media, Shortcuts];

    public readonly record struct Entry(string Id, bool Visible);

    public static IReadOnlyList<Entry> Resolve(IEnumerable<string>? saved)
    {
        var result = new List<Entry>();
        foreach (var raw in saved ?? [])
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

    /// <summary>The ids to draw, in order: the visible ones this version can draw.</summary>
    public static IReadOnlyList<string> Shown(IReadOnlyList<Entry> entries, IReadOnlyCollection<string> drawable) =>
        entries.Where(e => e.Visible && drawable.Contains(e.Id)).Select(e => e.Id).ToArray();
}
