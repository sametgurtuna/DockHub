using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using CustomDock.Core;
using CustomDock.Plugins;
using CustomDock.Widgets.Web;

namespace CustomDock.Services;

/// <summary>
/// The theme store: themes/index.json in the DockHub repository lists the themes, each a .dockhub-theme file in that
/// folder. A theme only changes the look (the settings in <see cref="ThemePackage.Properties"/> and two colors).
/// </summary>
public static class ThemeStore
{
    public const string FolderUrl = "https://github.com/sametgurtuna/DockHub/tree/master/themes";
    private const int MaxBytes = 64 * 1024;

    private static IReadOnlyList<ThemeIndexEntry>? s_index;
    private static DateTime s_loaded;
    private static readonly Dictionary<string, ThemePackage> s_themes = new(StringComparer.Ordinal);
    private static JsonObject? s_undo;

    private static HttpClient Http => WebWidgetDownloader.Client;

    /// <summary>The look before the last theme was put on, if it can still be put back.</summary>
    public static bool CanUndo => s_undo is not null;

    public static event Action? Changed;

    /// <summary>The store's list, cached for ten minutes.</summary>
    public static async Task<IReadOnlyList<ThemeIndexEntry>> IndexAsync(bool force = false)
    {
        if (!force && s_index is not null && DateTime.Now - s_loaded < TimeSpan.FromMinutes(10)) return s_index;
        var json = await Http.GetStringAsync(PluginStore.RawBase + "themes/index.json");
        s_index = ThemeIndexEntry.Parse(json);
        s_loaded = DateTime.Now;
        return s_index;
    }

    /// <summary>Downloads a store theme (kept for this run); null with a reason when it can't be used.</summary>
    public static async Task<(ThemePackage? Theme, string? Error)> DownloadAsync(ThemeIndexEntry entry)
    {
        if (s_themes.TryGetValue(entry.Id, out var cached)) return (cached, null);
        try
        {
            var bytes = await Http.GetByteArrayAsync(PluginStore.RawBase + "themes/" + entry.File.TrimStart('/'));
            if (bytes.Length > MaxBytes) return (null, L.T("The theme file is too large."));
            var theme = ThemePackage.Parse(System.Text.Encoding.UTF8.GetString(bytes), out var error);
            if (theme is null) return (null, L.T(error ?? "The theme file is invalid."));
            if (theme.Id != entry.Id) return (null, L.T("The store entry doesn't match the theme."));
            s_themes[entry.Id] = theme;
            return (theme, null);
        }
        catch (Exception ex)
        {
            Log.Warn($"Theme download failed for {entry.Id}: {ex.Message}");
            return (null, L.T("The download failed: {0}", ex.Message));
        }
    }

    /// <summary>Reads a .dockhub-theme file; null with a reason when it can't be used.</summary>
    public static ThemePackage? ReadFile(string path, out string? error)
    {
        try
        {
            if (new FileInfo(path).Length > MaxBytes) { error = L.T("The theme file is too large."); return null; }
            var theme = ThemePackage.Parse(File.ReadAllText(path), out var problem);
            error = problem is null ? null : L.T(problem);
            return theme;
        }
        catch (Exception ex)
        {
            error = L.T("The file could not be read: {0}", ex.Message);
            return null;
        }
    }

    private static readonly string[] ColorProperties = { nameof(AppConfig.ThemeTint), nameof(AppConfig.ThemeAccent), nameof(AppConfig.ThemeName) };

    private static PropertyInfo? Property(string name) =>
        typeof(AppConfig).GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);

    /// <summary>The look as it is now, the theme's settings and colors.</summary>
    private static JsonObject Snapshot(AppConfig config)
    {
        var node = new JsonObject();
        foreach (var name in ThemePackage.Properties.Concat(ColorProperties))
        {
            var property = Property(name)!;
            node[name] = JsonSerializer.SerializeToNode(property.GetValue(config), property.PropertyType, JsonStore.Options);
        }
        return node;
    }

    private static void Restore(AppConfig config, JsonObject snapshot)
    {
        foreach (var (name, value) in snapshot)
        {
            var property = Property(name);
            if (property?.CanWrite != true) continue;
            try { property.SetValue(config, value?.Deserialize(property.PropertyType, JsonStore.Options)); }
            catch (Exception ex) { Log.Error(ex, $"Failed to restore {name}"); }
        }
    }

    /// <summary>Puts a theme on; the look before it can be put back with <see cref="Undo"/> (and Ctrl+Z in Settings).</summary>
    public static void Apply(ThemePackage theme)
    {
        var config = AppServices.Config;
        s_undo = Snapshot(config);
        using (AppServices.ConfigService.History.Batch(config, L.T("Theme {0}", theme.Name)))
        {
            foreach (var (key, value) in theme.Settings)
            {
                var property = Property(key);
                if (property?.CanWrite != true || value is null) continue;
                try { property.SetValue(config, value.Deserialize(property.PropertyType, JsonStore.Options)); }
                catch (Exception ex) { Log.Warn($"Theme {theme.Id}: {key} skipped ({ex.Message})"); }
            }
            config.ThemeTint = theme.Colors.Tint;
            config.ThemeAccent = theme.Colors.Accent;
            config.ThemeName = theme.Name;
        }
        Changed?.Invoke();
    }

    public static void Undo()
    {
        if (s_undo is not { } snapshot) return;
        s_undo = null;
        var config = AppServices.Config;
        using (AppServices.ConfigService.History.Batch(config, L.T("Undo theme")))
            Restore(config, snapshot);
        Changed?.Invoke();
    }

    /// <summary>Back to the theme's own tint and the Windows accent color.</summary>
    public static void ResetColors()
    {
        var config = AppServices.Config;
        using (AppServices.ConfigService.History.Batch(config, L.T("Reset theme colors")))
        {
            config.ThemeTint = null;
            config.ThemeAccent = null;
            config.ThemeName = null;
        }
        Changed?.Invoke();
    }

    /// <summary>The current look as a theme to share.</summary>
    public static ThemePackage FromCurrent(string name, string author, string description)
    {
        var config = AppServices.Config;
        var theme = new ThemePackage
        {
            Id = ThemePackage.MakeId(name),
            Name = name.Trim(),
            Author = author.Trim(),
            Description = description.Trim(),
            Colors = new ThemeColors
            {
                Tint = config.ThemeTint ?? CurrentColor("DockTintBrush"),
                Accent = config.ThemeAccent ?? CurrentColor("AccentBrush"),
            },
        };
        foreach (var name2 in ThemePackage.Properties)
        {
            var property = Property(name2)!;
            theme.Settings[ThemePackage.FileName(name2)] =
                JsonSerializer.SerializeToNode(property.GetValue(config), property.PropertyType, JsonStore.Options);
        }
        return theme;
    }

    private static string? CurrentColor(string key) =>
        System.Windows.Application.Current?.TryFindResource(key) is System.Windows.Media.SolidColorBrush { Color: var c }
            ? ThemeColors.Format(c.R, c.G, c.B)
            : null;

    /// <summary>The index.json entry for a shared theme, to paste into themes/index.json.</summary>
    public static string IndexEntry(ThemePackage theme) => JsonSerializer.Serialize(new ThemeIndexEntry
    {
        Id = theme.Id,
        Name = theme.Name,
        Author = theme.Author,
        Description = theme.Description,
        File = theme.Id + ThemePackage.Extension,
    }, new JsonSerializerOptions { WriteIndented = true });
}
