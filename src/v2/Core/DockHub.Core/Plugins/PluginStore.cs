using System.Net.Http;
using DockHub.Core.Diagnostics;
using DockHub.Core.Language;
using DockHub.Core.WebWidgets;

namespace DockHub.Core.Plugins;

/// <summary>
/// The plugin store: plugins/index.json in the DockHub repository lists them, and each one is downloaded from its
/// folder there (manifest.json, then the files it names). Nothing runs until the user installs it.
/// </summary>
public static class PluginStore
{
    public const string RawBase = "https://raw.githubusercontent.com/sametgurtuna/DockHub/master/";
    private const long MaxFileBytes = 2 * 1024 * 1024;

    private static PluginIndex? _index;
    private static DateTime _loaded;

    private static HttpClient Http => WebWidgetDownloader.Client;

    /// <summary>The store's list, cached for ten minutes.</summary>
    public static async Task<PluginIndex> IndexAsync(bool force = false)
    {
        if (!force && _index is not null && DateTime.Now - _loaded < TimeSpan.FromMinutes(10)) return _index;
        var json = await Http.GetStringAsync(RawBase + "plugins/index.json");
        _index = PluginIndex.Parse(json);
        _loaded = DateTime.Now;
        return _index;
    }

    /// <summary>Downloads a plugin into a temporary folder and checks it; null with a reason when it can't be used.</summary>
    public static async Task<(PluginManifest? Manifest, string? Error)> DownloadAsync(PluginIndexEntry entry)
    {
        var temp = Path.Combine(Path.GetTempPath(), "dockhub-plugin-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(temp);
            string folder = RawBase + entry.Folder.Trim('/') + "/";
            await SaveAsync(folder + "manifest.json", Path.Combine(temp, "manifest.json"));
            var manifest = PluginRules.Parse(await File.ReadAllTextAsync(Path.Combine(temp, "manifest.json")), out var problem);
            if (manifest is null) return (null, problem);
            if (manifest.Id != entry.Id) return (null, Phrases.L("The store entry doesn't match the plugin."));
            var files = manifest.Files.Append(manifest.Entry).Distinct(StringComparer.OrdinalIgnoreCase).Take(100);
            foreach (var file in files)
            {
                var target = Path.Combine(temp, file.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await SaveAsync(folder + file.Replace('\\', '/'), target);
            }
            var checkedManifest = PluginCatalog.Read(temp, out var error);
            return (checkedManifest, error);
        }
        catch (Exception ex)
        {
            Log.Warn($"Plugin download failed for {entry.Id}: {ex.Message}");
            return (null, Phrases.L("The download failed: {0}", ex.Message));
        }
    }

    private static async Task SaveAsync(string url, string path)
        => await File.WriteAllBytesAsync(path, await WebWidgetDownloader.ReadAsync(Http, new Uri(url), MaxFileBytes, default).ConfigureAwait(false)).ConfigureAwait(false);

    /// <summary>The store entry newer than an installed plugin, if there is one.</summary>
    public static PluginIndexEntry? UpdateFor(PluginIndex index, PluginManifest installed)
        => index.Plugins.FirstOrDefault(p => p.Id == installed.Id && PluginRules.IsNewer(p.Version, installed.Version));
}
