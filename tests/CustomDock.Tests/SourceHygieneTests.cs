using System.Text.RegularExpressions;

namespace CustomDock.Tests;

public class SourceHygieneTests
{
    /// <summary>
    /// An icon written as "\\uE711" in C# is the six characters , not the glyph: the button would show the code.
    /// </summary>
    [Fact]
    public void Glyph_escapes_are_not_doubled()
    {
        var root = Path.Combine(TestEnvironment.RepositoryRoot, "src");
        var doubled = new Regex(@"""[^""\r\n]*\\\\u[0-9A-Fa-f]{4}");
        var skip = new[] { Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar };
        var hits = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(file => !skip.Any(file.Contains))
            .SelectMany(file => File.ReadLines(file).Select((line, index) => (file, index, line)))
            .Where(x => doubled.IsMatch(x.line))
            .Select(x => $"{Path.GetRelativePath(root, x.file)}:{x.index + 1}")
            .ToList();
        Assert.Empty(hits);
    }
}
