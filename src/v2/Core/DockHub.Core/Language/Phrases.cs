using System.Text.Json;

namespace DockHub.Core.Language;

/// <summary>
/// The translations, gettext style as in 1.x: the English text is the key. 1.x's own tables are used, plus 2.0's new
/// texts in files beside this one. A table is read the first time its language is used; a text without a translation
/// stays English.
/// </summary>
public static class Phrases
{
    public static IReadOnlyList<string> Codes { get; } = ["tr", "de", "es"];

    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, Dictionary<string, string>> Tables = [];

    /// <summary>The text in a language ("en", "tr", "de" or "es"); null when there is no translation.</summary>
    public static string? Find(string code, string english) => Table(code)?.GetValueOrDefault(english);

    /// <summary>The language the app shows, for texts made in this library (why a plugin can't be installed).</summary>
    public static string Current { get; set; } = "en";

    public static string L(string english) => Get(Current, english);

    public static string L(string english, params object?[] values) => string.Format(System.Globalization.CultureInfo.CurrentCulture, L(english), values);

    public static string Get(string code, string english) => Find(code, english) ?? english;

    /// <summary>For texts that carry their Turkish words beside the English ones: those, or the table's for the others.</summary>
    public static string Pick(string code, string english, string turkish) => code == "tr" ? turkish : Get(code, english);

    public static string Pick(string code, Phrase english, Phrase turkish) => code == "tr" ? turkish.ToString() : english.In(code);

    /// <summary>"tr", "de", "es" or "en" for the language setting; System follows Windows.</summary>
    public static string CodeOf(Settings.UiLanguage language) => language switch
    {
        Settings.UiLanguage.English => "en",
        Settings.UiLanguage.Turkish => "tr",
        Settings.UiLanguage.German => "de",
        Settings.UiLanguage.Spanish => "es",
        _ => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName is var windows && Codes.Contains(windows) ? windows : "en",
    };

    public static IReadOnlyDictionary<string, string>? Table(string code)
    {
        if (!Codes.Contains(code)) return null;
        lock (Gate)
        {
            if (Tables.TryGetValue(code, out var table)) return table;
            table = new Dictionary<string, string>(StringComparer.Ordinal);
            Read($"Phrases.{code}.json", table);
            Read($"Phrases2.{code}.json", table);
            Tables[code] = table;
            return table;
        }
    }

    private static void Read(string resource, Dictionary<string, string> into)
    {
        using var stream = typeof(Phrases).Assembly.GetManifestResourceStream(resource);
        if (stream is null) return;
        using var document = JsonDocument.Parse(stream, Settings.JsonFiles.Lenient);
        foreach (var entry in document.RootElement.EnumerateObject())
            if (entry.Value.ValueKind == JsonValueKind.String) into[entry.Name] = entry.Value.GetString()!;
    }
}
