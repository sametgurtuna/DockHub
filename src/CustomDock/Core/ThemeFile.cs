using System.Reflection;
using System.Text.Json;

namespace CustomDock.Core;

/// <summary>
/// Theme files (.dockhub-theme, see <see cref="ThemePackage"/>): the look of the dock, its colors included, without
/// items, widgets or the screen edge, so a theme never moves the dock. Putting one on is one undoable step. Files from
/// DockHub 1.3 and earlier are read too.
/// </summary>
public static class ThemeFile
{
    public const string Extension = ThemePackage.Extension;

    private static PropertyInfo? Property(string name) =>
        typeof(AppConfig).GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);

    /// <summary>The look of <paramref name="config"/> as a theme; colors only when a theme set them.</summary>
    public static ThemePackage Capture(AppConfig config, string name, string author = "", string description = "")
    {
        name = name.Trim();
        if (name.Length == 0) name = "Theme";
        if (name.Length > 40) name = name[..40];
        var theme = new ThemePackage
        {
            Id = ThemePackage.MakeId(name),
            Name = name,
            Author = author.Trim(),
            Description = description.Trim(),
            Colors = new ThemeColors { Tint = config.ThemeTint, Accent = config.ThemeAccent },
        };
        foreach (var property in ThemePackage.Properties)
        {
            var info = Property(property)!;
            theme.Settings[ThemePackage.FileName(property)] = JsonSerializer.SerializeToNode(info.GetValue(config), info.PropertyType, JsonStore.Options);
        }
        return theme;
    }

    public static void Export(AppConfig config, string path) =>
        File.WriteAllText(path, Capture(config, Path.GetFileNameWithoutExtension(path)).ToJson());

    /// <summary>Puts a theme file on. Returns an error message, or null on success.</summary>
    public static string? Import(ConfigService service, string path)
    {
        string json;
        try { json = File.ReadAllText(path); }
        catch (Exception ex) { return L.T("The theme file could not be read: {0}", ex.Message); }
        var theme = ThemePackage.Parse(json, out var error);
        if (theme is null) return L.T(error ?? "This is not a DockHub theme file.");
        Apply(service, theme);
        return null;
    }

    /// <summary>Puts a theme on as one undo step: its settings, its colors (none goes back to the system's) and its name.</summary>
    public static void Apply(ConfigService service, ThemePackage theme)
    {
        var config = service.Config;
        // The theme is a step of its own, not part of an edit of the dock.
        Dock.DockEditMode.Exit();
        service.History.Push(config, L.T("Applied the {0} theme", theme.Name), includeAppearance: true);
        foreach (var (key, value) in theme.Settings)
        {
            var property = Property(key);
            if (property?.CanWrite != true || value is null) continue;
            try { property.SetValue(config, value.Deserialize(property.PropertyType, JsonStore.Options)); }
            catch (Exception ex) { Log.Warn($"Theme {theme.Id}: {key} skipped ({ex.Message})"); }
        }
        config.ThemeTint = theme.Colors.Tint;
        config.ThemeAccent = theme.Colors.Accent;
        config.ThemeName = theme.Colors.Tint is null && theme.Colors.Accent is null ? null : theme.Name;
        Log.Info($"Theme applied: {theme.Name}");
    }
}
