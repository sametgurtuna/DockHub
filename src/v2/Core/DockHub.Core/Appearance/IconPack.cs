using System.Text.Json;

namespace DockHub.Core.Appearance;

/// <summary>
/// Icon packs: a folder (or a .dockicons file, a zip of one) of pictures named after the apps they replace, like
/// chrome.png or "Visual Studio Code.png", with an optional icons.json that maps other names to files:
/// <c>{"name": "Pastel", "icons": {"msedge": "browser.png"}}</c>. Mirrors macos/Sources/DockHubCore/IconPack.swift.
/// </summary>
public static class IconPack
{
    public const string Extension = ".dockicons";
    public const string ManifestName = "icons.json";

    /// <summary>"Google Chrome.lnk" → "googlechrome", "com.google.Chrome" → "com.google.chrome".</summary>
    public static string NormalizeKey(string? key)
    {
        string text = (key ?? "").Trim();
        foreach (var ext in new[] { ".exe", ".lnk", ".app", ".url", ".appref-ms" })
            if (text.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) { text = text[..^ext.Length]; break; }
        return new string(text.ToLowerInvariant().Where(c => c is not (' ' or '-' or '_')).ToArray());
    }

    public sealed record Manifest(string Name, IReadOnlyDictionary<string, string> Icons);

    public static Manifest ParseManifest(string json)
    {
        var icons = new Dictionary<string, string>();
        string name = "";
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String) name = n.GetString() ?? "";
                if (root.TryGetProperty("icons", out var map) && map.ValueKind == JsonValueKind.Object)
                    foreach (var p in map.EnumerateObject())
                        if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } file)
                            icons[NormalizeKey(p.Name)] = file;
            }
        }
        catch (JsonException)
        {
        }
        return new Manifest(name, icons);
    }

    /// <summary>
    /// The pack's file for an app, by the first of <paramref name="keys"/> that matches: the manifest's mapping first,
    /// then a file of that name. <paramref name="extensions"/> are the picture types the platform reads, best first.
    /// </summary>
    public static string? Resolve(IReadOnlyCollection<string> files, Manifest? manifest, IEnumerable<string?> keys, IReadOnlyList<string> extensions)
    {
        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files) byName.TryAdd(f, f);
        foreach (var raw in keys)
        {
            string key = NormalizeKey(raw);
            if (key.Length == 0) continue;
            if (manifest?.Icons.TryGetValue(key, out var mapped) == true && byName.TryGetValue(mapped, out var real)) return real;
            foreach (var ext in extensions)
            {
                var match = files.FirstOrDefault(f => f.EndsWith(ext, StringComparison.OrdinalIgnoreCase) && NormalizeKey(f[..^ext.Length]) == key);
                if (match is not null) return match;
            }
        }
        return null;
    }

    /// <summary>
    /// Where an entry of a .dockicons file goes inside its folder; null for anything that would land outside it
    /// (absolute paths, ".." parts) or isn't a file.
    /// </summary>
    public static string? SafeEntryPath(string entry)
    {
        string text = entry.Replace('\\', '/');
        if (text.Length == 0 || text.EndsWith('/') || text.StartsWith('/') || text.Contains(':')) return null;
        var parts = text.Split('/');
        if (parts.Any(p => p is "" or "." or "..")) return null;
        return string.Join("/", parts);
    }

    /// <summary>A folder name for an imported pack: its manifest name or file name, without characters folders can't hold.</summary>
    public static string FolderName(string name)
    {
        var clean = new string(name.Trim().Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' ? c : '-').ToArray()).Trim(' ', '.');
        return clean.Length == 0 ? "Icon pack" : clean.Length > 60 ? clean[..60] : clean;
    }
}
