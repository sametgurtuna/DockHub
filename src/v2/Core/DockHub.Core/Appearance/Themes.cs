using System.Text.Json.Nodes;
using DockHub.Core.Settings;

namespace DockHub.Core.Appearance;

/// <summary>
/// Puts .dockhub-theme files on and makes them, on config.json's own names, so 1.x's themes work here and the other way
/// round. A theme is the look only: never items, widgets or the screen edge.
/// </summary>
public static class Themes
{
    private static readonly string[] Colors = { "themeTint", "themeAccent", "themeName" };

    /// <summary>What a theme can change, as it is now: laid back with <see cref="SharedConfig.Lay"/> to undo one.</summary>
    public static Dictionary<string, JsonNode?> Snapshot(SharedConfig config) =>
        ThemePackage.Properties.Select(ThemePackage.FileName).Concat(Colors).ToDictionary(n => n, n => config.Root[n]?.DeepClone());

    /// <summary>Puts a theme on: its settings, its colors (none goes back to the design's own) and its name.</summary>
    /// <returns>The glass 2.0 uses for it, or null when the theme doesn't say.</returns>
    public static GlassKind? Apply(SharedConfig config, ThemePackage theme)
    {
        var settings = theme.Settings.Where(s => s.Value is not null).ToDictionary(s => s.Key, s => s.Value);
        bool colored = theme.Colors.Tint is not null || theme.Colors.Accent is not null;
        settings["themeTint"] = theme.Colors.Tint is { } tint ? JsonValue.Create(tint) : null;
        settings["themeAccent"] = theme.Colors.Accent is { } accent ? JsonValue.Create(accent) : null;
        settings["themeName"] = colored ? JsonValue.Create(theme.Name) : null;
        config.Lay(settings);
        if (theme.Settings.TryGetValue("liquidGlass", out var liquid) && liquid is JsonValue l && l.TryGetValue(out bool on) && on) return GlassKind.Shaped;
        return theme.Settings.ContainsKey("backdrop") ? Migration1x.GlassFor(config.Backdrop) : null;
    }

    /// <summary>The look as a theme to share, with the colors the dock has now.</summary>
    public static ThemePackage Capture(SharedConfig config, GlassKind glass, string name, string author, string tint, string accent)
    {
        name = name.Trim();
        if (name.Length == 0) name = "Theme";
        if (name.Length > 40) name = name[..40];
        var theme = new ThemePackage { Id = ThemePackage.MakeId(name), Name = name, Author = author.Trim(), Colors = new ThemeColors { Tint = tint, Accent = accent } };
        foreach (string setting in ThemePackage.Properties.Select(ThemePackage.FileName))
            if (config.Root[setting] is JsonValue value) theme.Settings[setting] = value.DeepClone();
        // 2.0 keeps its glass in a setting of its own: said here in 1.x's words.
        theme.Settings["liquidGlass"] = JsonValue.Create(glass == GlassKind.Shaped);
        theme.Settings["backdrop"] = JsonValue.Create((glass switch
        {
            GlassKind.Acrylic => BackdropKind.Acrylic,
            GlassKind.Color => BackdropKind.Solid,
            _ => BackdropKind.Blur,
        }).ToString());
        return theme;
    }
}
