using System.IO;
using System.Net.Http;
using CustomDock.Core;
using CustomDock.Widgets.Web;

namespace CustomDock.Plugins;

/// <summary>
/// The plugin store: plugins/index.json in the DockHub repository lists them, and each one is downloaded from its
/// folder there (manifest.json, then the files it names). Nothing runs until the user installs it.
/// </summary>
public static class PluginStore
{
    public const string RawBase = "https://raw.githubusercontent.com/sametgurtuna/DockHub/master/";
    private const long MaxFileBytes = 2 * 1024 * 1024;

    private static PluginIndex? s_index;
    private static DateTime s_loaded;

    private static HttpClient Http => WebWidgetDownloader.Client;

    /// <summary>The store's list, cached for ten minutes.</summary>
    public static async Task<PluginIndex> IndexAsync(bool force = false)
    {
        if (!force && s_index is not null && DateTime.Now - s_loaded < TimeSpan.FromMinutes(10)) return s_index;
        var json = await Http.GetStringAsync(RawBase + "plugins/index.json");
        s_index = PluginIndex.Parse(json);
        s_loaded = DateTime.Now;
        return s_index;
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
            if (manifest is null) return (null, L.T(problem ?? "manifest.json is invalid."));
            if (manifest.Id != entry.Id) return (null, L.T("The store entry doesn't match the plugin."));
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
            return (null, L.T("The download failed: {0}", ex.Message));
        }
    }

    private static async Task SaveAsync(string url, string path)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > MaxFileBytes) throw new InvalidOperationException("A file is too large.");
        await using var source = await response.Content.ReadAsStreamAsync();
        await using var target = File.Create(path);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer)) > 0)
        {
            total += read;
            if (total > MaxFileBytes) throw new InvalidOperationException("A file is too large.");
            await target.WriteAsync(buffer.AsMemory(0, read));
        }
    }

    /// <summary>The store entry newer than an installed plugin, if there is one.</summary>
    public static PluginIndexEntry? UpdateFor(PluginIndex index, PluginManifest installed)
        => index.Plugins.FirstOrDefault(p => p.Id == installed.Id && PluginRules.IsNewer(p.Version, installed.Version));
}
