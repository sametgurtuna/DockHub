using System.Text.RegularExpressions;
using CustomDock.Core;

namespace CustomDock.Tests;

public class ReleaseNotesTests
{
    private const string Sample = """
        ### What's New in v1.3.4

        Updates install by themselves.

        ---

        #### Updates
        - **A card when DockHub starts:** *Update*, *Later* or *Skip this version*.
          - Runs `DockHub.exe --exit` first, see [the guide](../plugin-sdk.md).
        - snake_case_names stay as they are.
        """;

    [Fact]
    public void Headings_bullets_rules_and_paragraphs_are_read()
    {
        var blocks = ReleaseNotes.Parse(Sample);
        Assert.Equal(
            new[] { NoteBlockKind.Heading, NoteBlockKind.Paragraph, NoteBlockKind.Rule, NoteBlockKind.Heading, NoteBlockKind.Bullet, NoteBlockKind.Bullet, NoteBlockKind.Bullet },
            blocks.Select(b => b.Kind));
        Assert.Equal(3, blocks[0].Level);
        Assert.Equal(4, blocks[3].Level);
        Assert.Equal(0, blocks[4].Level);
        Assert.Equal(1, blocks[5].Level);
    }

    [Fact]
    public void Bold_code_and_links_are_split_out_and_italic_marks_dropped()
    {
        var blocks = ReleaseNotes.Parse(Sample);
        var first = blocks[4].Runs;
        Assert.True(first[0].Bold);
        Assert.Equal("A card when DockHub starts:", first[0].Text);
        Assert.Equal(" Update, Later or Skip this version.", string.Concat(first.Skip(1).Select(r => r.Text)));

        var nested = blocks[5].Runs;
        Assert.Contains(nested, r => r.Code && r.Text == "DockHub.exe --exit");
        Assert.Equal("Runs DockHub.exe --exit first, see the guide.", blocks[5].PlainText);
        Assert.Equal("snake_case_names stay as they are.", blocks[6].PlainText);
    }

    [Fact]
    public void The_summary_skips_titles_and_nested_bullets()
    {
        Assert.Equal("Updates install by themselves.\n• A card when DockHub starts: Update, Later or Skip this version.\n• snake_case_names stay as they are.",
            ReleaseNotes.Summary(Sample, 6));
        Assert.Equal("Updates install by themselves.", ReleaseNotes.Summary(Sample, 1));
        Assert.Equal("", ReleaseNotes.Summary("", 6));
    }

    [Fact]
    public void Every_release_has_notes_and_they_parse()
    {
        string csproj = File.ReadAllText(Path.Combine(TestEnvironment.RepositoryRoot, "src", "CustomDock", "CustomDock.csproj"));
        string version = Regex.Match(csproj, "<Version>([^<]+)</Version>").Groups[1].Value;
        string path = Path.Combine(TestEnvironment.RepositoryRoot, "docs", "release-notes", $"v{version}.md");
        Assert.True(File.Exists(path), $"Missing {path}: the What's new window shows it after the update.");
        Assert.NotEmpty(ReleaseNotes.Summary(File.ReadAllText(path), 6));

        foreach (string file in Directory.GetFiles(Path.Combine(TestEnvironment.RepositoryRoot, "docs", "release-notes"), "v*.md"))
            Assert.NotEmpty(ReleaseNotes.Parse(File.ReadAllText(file)));
    }
}
