using System.Text.RegularExpressions;
using DockHub.Core.Language;
using Xunit;

namespace DockHub.Core.Tests;

public class PhrasesTests
{
    [Fact]
    public void English_and_unknown_languages_keep_the_text()
    {
        Assert.Equal("Scenes", Phrases.Get("en", "Scenes"));
        Assert.Equal("Scenes", Phrases.Get("fr", "Scenes"));
        Assert.Equal("No such text here", Phrases.Get("tr", "No such text here"));
    }

    [Theory]
    [InlineData("tr")]
    [InlineData("de")]
    [InlineData("es")]
    public void Both_tables_are_read(string code)
    {
        Assert.NotEqual("Scenes", Phrases.Get(code, "Scenes"));
        Assert.NotEqual("Switch to a workspace", Phrases.Get(code, "Switch to a workspace"));
    }

    [Theory]
    [InlineData("tr")]
    [InlineData("de")]
    [InlineData("es")]
    public void Every_translation_keeps_its_placeholders(string code)
    {
        static string Holes(string s) => string.Join(',', Regex.Matches(s, @"\{\d+").Select(m => m.Value).Distinct().Order());
        foreach (var (english, translated) in Phrases.Table(code)!)
            Assert.True(Holes(english) == Holes(translated), $"{code}: {english}");
    }

    [Fact]
    public void The_new_texts_have_every_language()
    {
        var turkish = Phrases.Table("tr")!.Keys.ToHashSet();
        foreach (string code in new[] { "de", "es" })
            Assert.Empty(turkish.Except(Phrases.Table(code)!.Keys));
    }

    [Fact]
    public void A_text_with_values_is_looked_up_by_its_words()
    {
        static string Said(string code, int n) => Phrases.Pick(code, $"{n} days ago", $"{n} gün önce");
        Assert.Equal("3 days ago", Said("en", 3));
        Assert.Equal("3 gün önce", Said("tr", 3));
        Assert.Equal("vor 3 Tagen", Said("de", 3));
        Assert.Equal("hace 3 días", Said("es", 3));
        // Braces of the text itself stay, and a text without a translation stays English.
        Assert.Equal("{x} 7 zz", Phrases.Pick("de", $"{{x}} {7} zz", $"{{x}} {7} zz"));
    }

    /// <summary>Every text 2.0 writes beside its Turkish words has German and Spanish ones.</summary>
    [Fact]
    public void German_and_Spanish_are_complete()
    {
        string? root = AppContext.BaseDirectory;
        while (root is not null && !Directory.Exists(Path.Combine(root, "Widgets", "DockHub.Widgets"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        var pair = new Regex("""(?<![\w.])T\(\s*"((?:[^"\\]|\\.)*)"\s*,\s*"|\bPick\([^,()"]+,\s*"((?:[^"\\]|\\.)*)"\s*,\s*"|\bL\(\s*"((?:[^"\\]|\\.)*)"\s*[,)]""");
        var missing = new SortedSet<string>();
        int seen = 0;
        foreach (string part in new[] { "App", "Core", "Widgets", "Windows" })
            foreach (string file in Directory.EnumerateFiles(Path.Combine(root, part), "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains("Tests") || file.Contains("Measurement") || file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)) continue;
                foreach (Match m in pair.Matches(File.ReadAllText(file)))
                {
                    string text = Regex.Unescape(m.Groups.Cast<Group>().Skip(1).First(g => g.Success).Value);
                    // Units and symbols ("°C", "%") are the same everywhere.
                    if (text.Count(char.IsLetter) < 3) continue;
                    seen++;
                    foreach (string code in new[] { "de", "es" })
                        if (Phrases.Find(code, text) is null) missing.Add($"{code}: {text}");
                }
            }
        Assert.True(seen > 800, $"only {seen} texts found");
        Assert.True(missing.Count == 0, string.Join('\n', missing));
    }
}
