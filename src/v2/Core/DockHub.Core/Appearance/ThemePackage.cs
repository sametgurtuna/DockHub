using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DockHub.Core.Appearance;

/// <summary>
/// A shareable look (a .dockhub-theme file): appearance settings from a fixed list and two colors, the dock's tint
/// and the accent. Nothing else of the settings file is ever read from or written to a theme.
/// </summary>
public sealed class ThemePackage
{
    public const int CurrentFormat = 1;
    public const string Extension = ".dockhub-theme";

    /// <summary>The settings a theme may carry (their names in config.json, with a capital).</summary>
    public static readonly string[] Properties =
    {
        "Theme", "LiquidGlass", "LiquidRefraction", "Backdrop", "TintOpacity", "Layout", "WidthMode", "Alignment",
        "Size", "EdgeMargin", "HoverEffect", "RunningIndicator", "AlignWidgetWidths", "WidgetStyle", "MediaNotchStyle",
    };

    [JsonPropertyName("format")] public int Format { get; set; } = CurrentFormat;
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("author")] public string Author { get; set; } = "";
    [JsonPropertyName("description")] public string Description { get; set; } = "";

    /// <summary>Settings by their names in the settings file (camelCase), e.g. "backdrop": "Blur".</summary>
    [JsonPropertyName("settings")] public Dictionary<string, JsonNode?> Settings { get; set; } = new();

    [JsonPropertyName("colors")] public ThemeColors Colors { get; set; } = new();

    private static readonly Regex IdPattern = new(@"^[a-z0-9][a-z0-9.-]{1,47}$", RegexOptions.Compiled);

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>The camelCase name a setting has in the files.</summary>
    public static string FileName(string property) => char.ToLowerInvariant(property[0]) + property[1..];

    /// <summary>Reads and checks a theme; null with a reason when it can't be used. Settings not on the list are dropped.</summary>
    public static ThemePackage? Parse(string json, out string? error)
    {
        error = null;
        ThemePackage? theme;
        try
        {
            theme = FromOldFile(json) ?? JsonSerializer.Deserialize<ThemePackage>(json, Json);
        }
        catch (JsonException)
        {
            error = "The theme file is not valid JSON.";
            return null;
        }
        if (theme is null) { error = "The theme file is empty."; return null; }
        if (theme.Format is < 1 or > CurrentFormat) { error = "This theme needs a newer DockHub."; return null; }
        if (!IdPattern.IsMatch(theme.Id)) { error = "The theme's id must be lower case letters, digits, dots and dashes."; return null; }
        theme.Name = theme.Name.Trim();
        if (theme.Name.Length is 0 or > 40) { error = "The theme needs a name of up to 40 characters."; return null; }
        theme.Author = theme.Author.Trim();
        theme.Description = theme.Description.Trim();
        if (theme.Description.Length > 200) theme.Description = theme.Description[..200];

        var allowed = Properties.Select(FileName).ToDictionary(n => n, n => n, StringComparer.OrdinalIgnoreCase);
        var kept = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var (key, value) in theme.Settings ?? new())
        {
            if (value is JsonValue && allowed.TryGetValue(key, out var name)) kept[name] = value;
        }
        theme.Settings = kept;
        theme.Colors ??= new ThemeColors();
        if (theme.Colors.Tint is not null && ThemeColors.Parse(theme.Colors.Tint) is null) { error = "The tint color must look like #1B1B20."; return null; }
        if (theme.Colors.Accent is not null && ThemeColors.Parse(theme.Colors.Accent) is null) { error = "The accent color must look like #0A84FF."; return null; }
        return theme;
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>
    /// A theme file from DockHub 1.3 and earlier ("format": "dockhub-theme", the settings under "appearance"), read
    /// as a theme of today; null for any other text.
    /// </summary>
    private static ThemePackage? FromOldFile(string json)
    {
        if (JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
                is not JsonObject root || root["format"] is not JsonValue format || !format.TryGetValue<string>(out var text) || text != "dockhub-theme")
            return null;
        string name = root["name"] is JsonValue n && n.TryGetValue<string>(out var value) && value.Trim().Length > 0 ? value.Trim() : "Theme";
        if (name.Length > 40) name = name[..40];
        var theme = new ThemePackage { Id = MakeId(name), Name = name };
        if (root["appearance"] is JsonObject appearance)
            foreach (var (key, setting) in appearance)
                theme.Settings[key] = setting?.DeepClone();
        return theme;
    }

    /// <summary>The dark or light side of the theme ("Theme" setting), dark when it doesn't say.</summary>
    [JsonIgnore]
    public bool IsDark => !(Settings.TryGetValue("theme", out var value) && value?.ToString() == "Light");

    /// <summary>A file name made from the theme's name: lower case letters, digits and dashes.</summary>
    public static string MakeId(string name)
    {
        var folded = new string(name.Trim().ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray())
            .Replace('ı', 'i');
        string id = Regex.Replace(folded, @"[^a-z0-9]+", "-").Trim('-');
        if (id.Length > 40) id = id[..40].Trim('-');
        return id.Length >= 2 ? id : "my-theme";
    }
}

/// <summary>The theme's colors as #RRGGBB (or #AARRGGBB); null keeps the system's.</summary>
public sealed class ThemeColors
{
    /// <summary>The dock's glass color ; the dock's tint strength still applies.</summary>
    [JsonPropertyName("tint")] public string? Tint { get; set; }

    /// <summary>The accent (buttons, the active app's line, toggles) instead of the Windows accent color.</summary>
    [JsonPropertyName("accent")] public string? Accent { get; set; }

    /// <summary>The color as A, R, G, B; null when the text isn't a color.</summary>
    public static (byte A, byte R, byte G, byte B)? Parse(string? text)
    {
        if (text is null) return null;
        var m = Regex.Match(text.Trim(), @"^#([0-9a-fA-F]{6}|[0-9a-fA-F]{8})$");
        if (!m.Success) return null;
        string hex = m.Groups[1].Value;
        if (hex.Length == 6) hex = "FF" + hex;
        uint value = uint.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return ((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }

    public static string Format(byte r, byte g, byte b) => $"#{r:X2}{g:X2}{b:X2}";
}

/// <summary>themes/index.json: the store's list of themes.</summary>
public sealed class ThemeIndexEntry
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("author")] public string Author { get; set; } = "";
    [JsonPropertyName("description")] public string Description { get; set; } = "";

    /// <summary>The theme file, relative to the themes folder.</summary>
    [JsonPropertyName("file")] public string File { get; set; } = "";

    public static IReadOnlyList<ThemeIndexEntry> Parse(string json)
    {
        var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var list = root?["themes"]?.Deserialize<List<ThemeIndexEntry>>() ?? new List<ThemeIndexEntry>();
        // A file outside the themes folder is never fetched.
        return list.Where(e => e.Id.Length > 0 && e.File.EndsWith(ThemePackage.Extension, StringComparison.OrdinalIgnoreCase) &&
                               !e.File.Contains("..", StringComparison.Ordinal) && !e.File.Contains(':') && !e.File.StartsWith('/'))
            .GroupBy(e => e.Id).Select(g => g.First()).ToList();
    }
}
