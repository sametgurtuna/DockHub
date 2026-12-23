using DockHub.Core.Appearance;
using Xunit;

namespace DockHub.Core.Tests;

/// <summary>Mirrors macos/Tests/DockHubCoreTests/IconPackTests.swift.</summary>
public class IconPackTests
{
    private static readonly string[] Files = { "chrome.png", "Visual Studio Code.ico", "browser.png", "com.apple.Safari.png", "notes.icns", "icons.json" };

    [Theory]
    [InlineData("Google Chrome.lnk", "googlechrome")]
    [InlineData("chrome.exe", "chrome")]
    [InlineData("com.google.Chrome", "com.google.chrome")]
    [InlineData("  Visual_Studio-Code.app ", "visualstudiocode")]
    [InlineData(null, "")]
    public void Keys_are_normalized(string? key, string expected) => Assert.Equal(expected, IconPack.NormalizeKey(key));

    [Fact]
    public void Files_match_by_name_and_extension_order()
    {
        var windows = new[] { ".png", ".ico" };
        Assert.Equal("chrome.png", IconPack.Resolve(Files, null, new[] { "chrome.exe" }, windows));
        Assert.Equal("Visual Studio Code.ico", IconPack.Resolve(Files, null, new[] { "Code.exe", "Visual Studio Code" }, windows));
        Assert.Null(IconPack.Resolve(Files, null, new[] { "notes" }, windows));
        Assert.Equal("notes.icns", IconPack.Resolve(Files, null, new[] { "Notes" }, new[] { ".png", ".icns" }));
        Assert.Equal("com.apple.Safari.png", IconPack.Resolve(Files, null, new[] { "com.apple.safari" }, new[] { ".png", ".icns" }));
        Assert.Null(IconPack.Resolve(Files, null, new string?[] { null, "" }, windows));
    }

    [Fact]
    public void The_manifest_maps_other_names()
    {
        var manifest = IconPack.ParseManifest("""{"name":"Pastel","icons":{"msedge.exe":"browser.png","Firefox":"missing.png"}}""");
        Assert.Equal("Pastel", manifest.Name);
        Assert.Equal("browser.png", IconPack.Resolve(Files, manifest, new[] { "msedge" }, new[] { ".png" }));
        // A mapping to a file the pack lacks falls through to the name match (none here).
        Assert.Null(IconPack.Resolve(Files, manifest, new[] { "firefox" }, new[] { ".png" }));
        Assert.Empty(IconPack.ParseManifest("not json").Icons);
        Assert.Equal("", IconPack.ParseManifest("[]").Name);
    }

    [Theory]
    [InlineData("chrome.png", "chrome.png")]
    [InlineData("pack\\apps\\code.png", "pack/apps/code.png")]
    [InlineData("../evil.png", null)]
    [InlineData("a/../../evil.png", null)]
    [InlineData("/etc/passwd", null)]
    [InlineData("C:/Windows/x.png", null)]
    [InlineData("folder/", null)]
    [InlineData("a//b.png", null)]
    public void Entries_stay_inside_the_pack(string entry, string? expected) => Assert.Equal(expected, IconPack.SafeEntryPath(entry));

    [Theory]
    [InlineData("Pastel", "Pastel")]
    [InlineData("My/Pack:2", "My-Pack-2")]
    [InlineData("  ...  ", "Icon pack")]
    public void Folder_names_are_safe(string name, string expected) => Assert.Equal(expected, IconPack.FolderName(name));
}
