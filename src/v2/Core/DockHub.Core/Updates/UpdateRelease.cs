using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DockHub.Core.Updates;

/// <summary>
/// A DockHub release on GitHub with the installer that fits this PC. An installer without a published checksum is no
/// installer here: DockHub only runs what it can check.
/// </summary>
public sealed record UpdateRelease(Version Version, string Tag, string PageUrl, string InstallerUrl, string InstallerName, long Size, string Sha256)
{
    public const string LatestUrl = "https://api.github.com/repos/sametgurtuna/DockHub/releases/latest";

    private const string DownloadPrefix = "https://github.com/sametgurtuna/DockHub/releases/download/";

    /// <summary>Reads GitHub's answer; null for a draft, a prerelease, or a release this PC can't install.</summary>
    public static UpdateRelease? Parse(string json, Architecture architecture)
    {
        JsonObject? root;
        try { root = JsonNode.Parse(json) as JsonObject; }
        catch (JsonException) { return null; }
        if (root is null || Flag(root, "draft") || Flag(root, "prerelease")) return null;
        string tag = Text(root, "tag_name");
        if (ParseVersion(tag) is not { } version) return null;
        string? wanted = architecture switch
        {
            Architecture.X64 => $"DockHub-Setup-{version}-x64.exe",
            Architecture.Arm64 => $"DockHub-Setup-{version}-arm64.exe",
            _ => null,
        };
        if (wanted is null) return null;
        var asset = (root["assets"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(a => Text(a, "name").Equals(wanted, StringComparison.OrdinalIgnoreCase));
        if (asset is null) return null;
        string url = Text(asset, "browser_download_url"), digest = Text(asset, "digest");
        if (!url.StartsWith(DownloadPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) || digest.Length != 71 || !digest[7..].All(char.IsAsciiHexDigit)) return null;
        long size = asset["size"] is JsonValue v && v.TryGetValue(out long s) ? s : 0;
        return new UpdateRelease(version, tag, Text(root, "html_url"), url, wanted, size, digest[7..].ToLowerInvariant());
    }

    /// <summary>"v2.0.1" is 2.0.1; anything with a label ("v2.1.0-beta.1") is null.</summary>
    public static Version? ParseVersion(string? tag)
    {
        var parts = (tag ?? "").TrimStart('v', 'V').Split('.');
        if (parts.Length != 3) return null;
        var numbers = new int[3];
        for (int i = 0; i < 3; i++)
            if (parts[i].Length is 0 or > 6 || !parts[i].All(char.IsAsciiDigit) || !int.TryParse(parts[i], out numbers[i])) return null;
        return new Version(numbers[0], numbers[1], numbers[2]);
    }

    public bool NewerThan(Version current) => Version > new Version(current.Major, current.Minor, Math.Max(current.Build, 0));

    private static string Text(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue(out string? s) ? s : "";

    private static bool Flag(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue(out bool b) && b;
}
