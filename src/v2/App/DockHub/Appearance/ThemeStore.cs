using System.Net.Http;
using System.Text.Json.Nodes;
using DockHub.Core.Appearance;
using DockHub.Core.Designer;
using DockHub.Core.Diagnostics;

namespace DockHub.Appearance;

/// <summary>
/// 1.x's theme store: themes/index.json in DockHub's repository and the .dockhub-theme files beside it. Asked for only
/// when the settings page shows it.
/// </summary>
internal static class ThemeStore
{
    private const string Base = "https://raw.githubusercontent.com/sametgurtuna/DockHub/master/themes/";
    public const string FolderUrl = "https://github.com/sametgurtuna/DockHub/tree/master/themes";
    private const int MaxBytes = 64 * 1024;

    private static IReadOnlyList<(ThemeIndexEntry Entry, ThemePackage Theme)>? _themes;
    private static (Dictionary<string, JsonNode?> Look, DockHub.Core.Settings.GlassKind Glass)? _undo;

    public static bool CanUndo => _undo is not null;

    /// <summary>The store's themes, kept while DockHub runs. Throws when the store can't be reached.</summary>
    public static async Task<IReadOnlyList<(ThemeIndexEntry Entry, ThemePackage Theme)>> LoadAsync()
    {
        if (_themes is not null) return _themes;
        var index = await DesignFetch.JsonAsync(Base + "index.json") ?? throw new HttpRequestException("no answer");
        var themes = await Task.WhenAll(ThemeIndexEntry.Parse(index.ToJsonString()).Take(60).Select(async entry =>
        {
            try
            {
                string text = (await DesignFetch.JsonAsync(Base + entry.File))?.ToJsonString() ?? "";
                var theme = ThemePackage.Parse(text, out _);
                return theme?.Id == entry.Id ? (entry, theme) : default((ThemeIndexEntry, ThemePackage)?);
            }
            catch (Exception e)
            {
                Log.Warn($"theme {entry.Id}: {e.Message}");
                return null;
            }
        }));
        var read = themes.Where(t => t is not null).Select(t => t!.Value).ToList();
        if (read.Count == 0) throw new HttpRequestException("no themes");
        return _themes = read;
    }

    /// <summary>A .dockhub-theme file; null with an English reason when it can't be used.</summary>
    public static ThemePackage? ReadFile(string path, out string? error)
    {
        try
        {
            if (new FileInfo(path).Length > MaxBytes)
            {
                error = "The theme file is too large.";
                return null;
            }
            return ThemePackage.Parse(File.ReadAllText(path), out error);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            error = "This is not a DockHub theme file.";
            Log.Warn("theme file: " + e.Message);
            return null;
        }
    }

    public static void Apply(AppHost host, ThemePackage theme)
    {
        _undo = (Themes.Snapshot(host.Shared), host.Glass);
        if (Themes.Apply(host.Shared, theme) is { } glass) host.SetGlass(glass);
        Log.Info("theme: " + theme.Id);
    }

    public static void Undo(AppHost host)
    {
        if (_undo is not { } undo) return;
        _undo = null;
        host.Shared.Lay(undo.Look);
        host.SetGlass(undo.Glass);
    }

    /// <summary>The design's own glass color and Windows' accent.</summary>
    public static void ResetColors(AppHost host) => host.Shared.Lay(new Dictionary<string, JsonNode?> { ["themeTint"] = null, ["themeAccent"] = null, ["themeName"] = null });
}
