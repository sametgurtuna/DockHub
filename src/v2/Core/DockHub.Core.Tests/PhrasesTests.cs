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
}
