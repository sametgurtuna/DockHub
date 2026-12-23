using Xunit;
using System.IO;
using System.Text.Json.Nodes;
using DockHub.Core.Appearance;

namespace DockHub.Core.Tests;

public class ThemePackageTests
{
    private static string RepoRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "themes", "index.json"))) return folder.FullName;
        throw new DirectoryNotFoundException("themes");
    }

    private const string Valid = """
        {
          "format": 1, "id": "night-sky", "name": " Night sky ", "author": "Someone",
          "settings": { "theme": "Dark", "backdrop": "Blur", "TintOpacity": 0.6, "pinnedApps": ["x"], "edge": "Top", "liquidGlass": { "a": 1 } },
          "colors": { "tint": "#101020", "accent": "#FF6CA8FF" }
        }
        """;

    [Fact]
    public void Parse_KeepsOnlyLookSettings()
    {
        var theme = ThemePackage.Parse(Valid, out var error);
        Assert.Null(error);
        Assert.NotNull(theme);
        Assert.Equal("Night sky", theme!.Name);
        Assert.Equal(new[] { "backdrop", "theme", "tintOpacity" }, theme.Settings.Keys.OrderBy(k => k));
        Assert.True(theme.IsDark);
    }

    [Theory]
    [InlineData("{ \"format\": 2, \"id\": \"ab\", \"name\": \"x\" }")]
    [InlineData("{ \"id\": \"Bad Id\", \"name\": \"x\" }")]
    [InlineData("{ \"id\": \"ok\", \"name\": \"\" }")]
    [InlineData("{ \"id\": \"ok\", \"name\": \"x\", \"colors\": { \"tint\": \"blue\" } }")]
    [InlineData("{ \"id\": \"ok\", \"name\": \"x\", \"colors\": { \"accent\": \"#12345\" } }")]
    [InlineData("not json")]
    public void Parse_RejectsBadThemes(string json)
    {
        Assert.Null(ThemePackage.Parse(json, out var error));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("#0A84FF", 255, 10, 132, 255)]
    [InlineData("#800A84FF", 128, 10, 132, 255)]
    public void Colors_Parse(string text, int a, int r, int g, int b)
    {
        Assert.Equal(((byte)a, (byte)r, (byte)g, (byte)b), ThemeColors.Parse(text));
    }

    [Theory]
    [InlineData("Gece Mavisi", "gece-mavisi")]
    [InlineData("Çılgın Şeftali!", "cilgin-seftali")]
    [InlineData("?", "my-theme")]
    public void MakeId_FromName(string name, string id) => Assert.Equal(id, ThemePackage.MakeId(name));

    [Fact]
    public void RoundTrip()
    {
        var theme = ThemePackage.Parse(Valid, out _)!;
        var again = ThemePackage.Parse(theme.ToJson(), out var error);
        Assert.Null(error);
        Assert.Equal(theme.Settings.Count, again!.Settings.Count);
        Assert.Equal(theme.Colors.Accent, again.Colors.Accent);
    }

    [Fact]
    public void Index_SkipsFilesOutsideTheFolder()
    {
        var list = ThemeIndexEntry.Parse("""
            { "themes": [
              { "id": "a", "name": "A", "file": "a.dockhub-theme" },
              { "id": "b", "name": "B", "file": "../secret.dockhub-theme" },
              { "id": "c", "name": "C", "file": "c.json" },
              { "id": "a", "name": "A2", "file": "a2.dockhub-theme" }
            ] }
            """);
        Assert.Equal(new[] { "a" }, list.Select(e => e.Id));
    }

    [Fact]
    public void StoreThemes_AreListedAndValid()
    {
        string folder = Path.Combine(RepoRoot(), "themes");
        var index = ThemeIndexEntry.Parse(File.ReadAllText(Path.Combine(folder, "index.json")));
        Assert.NotEmpty(index);
        foreach (var entry in index)
        {
            string json = File.ReadAllText(Path.Combine(folder, entry.File));
            var theme = ThemePackage.Parse(json, out var error);
            Assert.True(theme is not null, $"{entry.File}: {error}");
            Assert.Equal(entry.Id, theme!.Id);
            // Every setting in a store theme is one DockHub reads.
            var raw = JsonNode.Parse(json)!["settings"]!.AsObject();
            Assert.Equal(raw.Count, theme.Settings.Count);
        }
        foreach (var file in Directory.GetFiles(folder, "*" + ThemePackage.Extension))
            Assert.Contains(index, e => e.File == Path.GetFileName(file));
    }

    [Fact]
    public void Parse_ReadsThemeFilesFrom13()
    {
        var theme = ThemePackage.Parse("""
            { "format": "dockhub-theme", "version": 1, "name": "Gece Mavisi",
              "appearance": { "Theme": "Light", "Backdrop": "Acrylic", "AlignWidgetWidths": false, "Edge": "Top" } }
            """, out var error);
        Assert.Null(error);
        Assert.Equal("gece-mavisi", theme!.Id);
        Assert.Equal("Gece Mavisi", theme.Name);
        Assert.False(theme.IsDark);
        Assert.Equal(new[] { "alignWidgetWidths", "backdrop", "theme" }, theme.Settings.Keys.OrderBy(k => k));
        Assert.Null(theme.Colors.Tint);
    }
}

