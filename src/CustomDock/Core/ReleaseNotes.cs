using System.Text;
using System.Text.RegularExpressions;

namespace CustomDock.Core;

public enum NoteBlockKind { Heading, Bullet, Paragraph, Rule }

/// <summary>A piece of text in a note line; <see cref="Bold"/> for **text**, <see cref="Code"/> for `text`.</summary>
public sealed record NoteRun(string Text, bool Bold = false, bool Code = false);

/// <summary>
/// One line of release notes. <see cref="Level"/> is the heading level (1 to 6) for a heading and the indent (0, 1, 2)
/// for a bullet.
/// </summary>
public sealed record NoteBlock(NoteBlockKind Kind, int Level, IReadOnlyList<NoteRun> Runs)
{
    public string PlainText => string.Concat(Runs.Select(r => r.Text));
}

/// <summary>
/// The release notes in docs/release-notes, as GitHub shows them: the few Markdown forms they use (headings, bullets,
/// rules, bold, italic, code and links) read into blocks DockHub draws itself.
/// </summary>
public static partial class ReleaseNotes
{
    public static IReadOnlyList<NoteBlock> Parse(string markdown)
    {
        var blocks = new List<NoteBlock>();
        foreach (string raw in markdown.Replace("\r", "").Split('\n'))
        {
            string line = raw.TrimEnd();
            string trimmed = line.TrimStart();
            if (trimmed.Length == 0) continue;
            if (trimmed is "---" or "***" or "___")
            {
                blocks.Add(new NoteBlock(NoteBlockKind.Rule, 0, Array.Empty<NoteRun>()));
                continue;
            }
            int hashes = trimmed.TakeWhile(c => c == '#').Count();
            if (hashes is > 0 and <= 6 && trimmed.Length > hashes && trimmed[hashes] == ' ')
            {
                blocks.Add(new NoteBlock(NoteBlockKind.Heading, hashes, Inline(trimmed[(hashes + 1)..].Trim())));
                continue;
            }
            if (trimmed.Length > 2 && (trimmed[0] is '-' or '*' or '+') && trimmed[1] == ' ')
            {
                int indent = Math.Min((line.Length - trimmed.Length) / 2, 2);
                blocks.Add(new NoteBlock(NoteBlockKind.Bullet, indent, Inline(trimmed[2..].Trim())));
                continue;
            }
            blocks.Add(new NoteBlock(NoteBlockKind.Paragraph, 0, Inline(trimmed)));
        }
        return blocks;
    }

    /// <summary>
    /// The first lines a short card has room for, as plain text: the intro and the first bullets, without the title
    /// ("What's New in v1.3.4") or the section headings.
    /// </summary>
    public static string Summary(string markdown, int maxLines)
    {
        var lines = Parse(markdown)
            .Where(b => b.Kind is NoteBlockKind.Paragraph or NoteBlockKind.Bullet && b.Level == 0)
            .Select(b => (b.Kind == NoteBlockKind.Bullet ? "• " : "") + b.PlainText)
            .Where(t => t.Trim().Length > 0)
            .Take(Math.Max(maxLines, 0));
        return string.Join("\n", lines);
    }

    /// <summary>Splits **bold**, *italic* and `code` apart and keeps only the text of [links](url).</summary>
    public static IReadOnlyList<NoteRun> Inline(string text)
    {
        text = LinkPattern().Replace(text, "$1");
        var runs = new List<NoteRun>();
        var current = new StringBuilder();
        bool bold = false;
        void Flush()
        {
            if (current.Length > 0) runs.Add(new NoteRun(current.ToString(), bold));
            current.Clear();
        }
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '`' && text.IndexOf('`', i + 1) is int close and > 0)
            {
                Flush();
                runs.Add(new NoteRun(text[(i + 1)..close], bold, Code: true));
                i = close;
            }
            else if (c == '*' && i + 1 < text.Length && text[i + 1] == '*')
            {
                Flush();
                bold = !bold;
                i++;
            }
            else if (c is '*' or '_' && IsEmphasisMark(text, i))
            {
                // Italic is drawn as plain text.
            }
            else current.Append(c);
        }
        Flush();
        return runs;
    }

    // A single * or _ that opens or closes emphasis: next to a word on one side and not inside one (snake_case stays).
    private static bool IsEmphasisMark(string text, int i)
    {
        bool before = i > 0 && char.IsLetterOrDigit(text[i - 1]);
        bool after = i + 1 < text.Length && char.IsLetterOrDigit(text[i + 1]);
        return before != after;
    }

    /// <summary>The notes of <paramref name="version"/> that come with this build ("1.3.4", "1.4.0-beta.1").</summary>
    public static string? Embedded(string version)
    {
        using var stream = typeof(ReleaseNotes).Assembly.GetManifestResourceStream(ResourceName(version));
        if (stream is null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static string ResourceName(string version) => $"CustomDock.ReleaseNotes.v{version}.md";

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]*\)")]
    private static partial Regex LinkPattern();
}
