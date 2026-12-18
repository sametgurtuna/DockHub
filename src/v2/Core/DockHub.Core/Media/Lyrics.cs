using System.Globalization;
using System.Text.RegularExpressions;

namespace DockHub.Core.Media;

/// <summary>One line of lyrics and when it is sung (zero for plain lyrics).</summary>
public readonly record struct LyricLine(TimeSpan At, string Text);

/// <summary>The lyrics of a song: timed lines (from LRC) or plain lines.</summary>
public sealed class Lyrics
{
    public static readonly Lyrics None = new(Array.Empty<LyricLine>(), synced: false);

    public Lyrics(IReadOnlyList<LyricLine> lines, bool synced)
    {
        Lines = lines;
        Synced = synced;
    }

    public IReadOnlyList<LyricLine> Lines { get; }

    /// <summary>The lines carry times, so the line being sung can be followed.</summary>
    public bool Synced { get; }

    public bool IsEmpty => Lines.Count == 0;

    /// <summary>
    /// The line being sung at <paramref name="position"/>: the last one that has started, or -1 before the first.
    /// Always -1 for plain lyrics.
    /// </summary>
    public int IndexAt(TimeSpan position)
    {
        if (!Synced || Lines.Count == 0 || position < Lines[0].At) return -1;
        int low = 0, high = Lines.Count - 1;
        while (low < high)
        {
            int mid = (low + high + 1) / 2;
            if (Lines[mid].At <= position) low = mid;
            else high = mid - 1;
        }
        return low;
    }

    private static readonly Regex TimeTag = new(@"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]", RegexOptions.Compiled);
    private static readonly Regex OffsetTag = new(@"^\[offset:\s*([+-]?\d+)\s*\]", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Reads LRC: lines like "[01:02.34]words" (several time tags on one line repeat it), an [offset:+/-ms] tag, and
    /// tags such as [ar:...] that are skipped. Lines are sorted by time; empty timed lines stay as pauses.
    /// </summary>
    public static Lyrics ParseLrc(string? lrc)
    {
        if (string.IsNullOrWhiteSpace(lrc)) return None;
        var lines = new List<LyricLine>();
        var offset = TimeSpan.Zero;
        foreach (var raw in lrc.Replace("\r", "").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (OffsetTag.Match(line) is { Success: true } o)
            {
                // A positive offset makes the lyrics come earlier.
                offset = TimeSpan.FromMilliseconds(-int.Parse(o.Groups[1].Value, CultureInfo.InvariantCulture));
                continue;
            }
            var tags = new List<TimeSpan>();
            int end = 0;
            for (var m = TimeTag.Match(line); m.Success && m.Index == end; m = m.NextMatch())
            {
                int minutes = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                int seconds = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                string fraction = m.Groups[3].Value;
                int ms = fraction.Length == 0 ? 0 : int.Parse(fraction.PadRight(3, '0')[..3], CultureInfo.InvariantCulture);
                tags.Add(new TimeSpan(0, 0, minutes, seconds, ms));
                end = m.Index + m.Length;
            }
            if (tags.Count == 0) continue; // [ar:...] and other tags, or text without a time
            string text = line[end..].Trim();
            foreach (var at in tags) lines.Add(new LyricLine(at + offset < TimeSpan.Zero ? TimeSpan.Zero : at + offset, text));
        }
        if (lines.Count == 0) return None;
        lines.Sort((a, b) => a.At.CompareTo(b.At));
        // Pauses at the very start or end say nothing.
        while (lines.Count > 0 && lines[^1].Text.Length == 0) lines.RemoveAt(lines.Count - 1);
        while (lines.Count > 0 && lines[0].Text.Length == 0) lines.RemoveAt(0);
        return lines.Count == 0 ? None : new Lyrics(lines, synced: true);
    }

    /// <summary>Plain lyrics, one line each, blank lines between verses kept once.</summary>
    public static Lyrics ParsePlain(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return None;
        var lines = new List<LyricLine>();
        foreach (var raw in text.Replace("\r", "").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 && (lines.Count == 0 || lines[^1].Text.Length == 0)) continue;
            lines.Add(new LyricLine(TimeSpan.Zero, line));
        }
        while (lines.Count > 0 && lines[^1].Text.Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines.Count == 0 ? None : new Lyrics(lines, synced: false);
    }

    /// <summary>The cache key of a song: artist, title and its length to the second, in lower case.</summary>
    public static string Key(string artist, string title, TimeSpan duration) =>
        $"{artist.Trim().ToLowerInvariant()}|{title.Trim().ToLowerInvariant()}|{(int)Math.Round(duration.TotalSeconds)}";

    /// <summary>
    /// A title without what players add to it: "(Remastered 2011)", "- Live", "[Official Video]" and the like, for a
    /// second search when the exact title finds nothing.
    /// </summary>
    public static string CleanTitle(string title)
    {
        string clean = Regex.Replace(title, @"\s*[\(\[][^\)\]]*(remaster|live|version|edit|mix|official|video|audio|lyrics|mono|stereo|deluxe|feat\.?|ft\.)[^\)\]]*[\)\]]", "", RegexOptions.IgnoreCase);
        clean = Regex.Replace(clean, @"\s+-\s+(\d{4}\s+)?(remaster(ed)?|live|radio edit|single version|mono|stereo)\b.*$", "", RegexOptions.IgnoreCase);
        return clean.Trim();
    }
}
