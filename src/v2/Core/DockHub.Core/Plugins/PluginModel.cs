using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DockHub.Core.Language;

namespace DockHub.Core.Plugins;

/// <summary>A launcher plugin's manifest.json: what it is, its commands, settings and permissions.</summary>
public sealed class PluginManifest
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "1.0.0";
    [JsonPropertyName("author")] public string? Author { get; set; }
    [JsonPropertyName("description")] public string Description { get; set; } = "";
    /// <summary>A Segoe Fluent Icons code ("E8A7") or one emoji, for the plugin and commands without their own.</summary>
    [JsonPropertyName("icon")] public string? Icon { get; set; }
    [JsonPropertyName("entry")] public string Entry { get; set; } = "index.js";
    [JsonPropertyName("minDockHubVersion")] public string? MinDockHubVersion { get; set; }
    [JsonPropertyName("commands")] public List<PluginCommand> Commands { get; set; } = new();
    [JsonPropertyName("settings")] public List<PluginSetting> Settings { get; set; } = new();
    [JsonPropertyName("permissions")] public PluginPermissions Permissions { get; set; } = new();
    /// <summary>Files to download when installed from the store (besides manifest.json).</summary>
    [JsonPropertyName("files")] public List<string> Files { get; set; } = new();

    [JsonIgnore] public string Folder { get; set; } = "";

    /// <summary>Shipped with DockHub (in the app folder) rather than installed by the user.</summary>
    [JsonIgnore] public bool BuiltIn { get; set; }

    [JsonIgnore] public string HostName => Id.Replace('.', '-') + ".plugin.dockhub";
}

public sealed class PluginCommand
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("subtitle")] public string? Subtitle { get; set; }
    [JsonPropertyName("keywords")] public string? Keywords { get; set; }
    [JsonPropertyName("icon")] public string? Icon { get; set; }
    /// <summary>"view" shows a list or a form in the launcher; "action" just runs.</summary>
    [JsonPropertyName("mode")] public string Mode { get; set; } = "view";
    /// <summary>Typing the alias and a space ("gh dockhub") opens the command with the rest as its query.</summary>
    [JsonPropertyName("alias")] public string? Alias { get; set; }
    [JsonPropertyName("placeholder")] public string? Placeholder { get; set; }

    [JsonIgnore] public bool HasView => Mode != "action";
}

public sealed class PluginSetting
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    /// <summary>text, secret (kept encrypted on this PC), number, toggle or choice.</summary>
    [JsonPropertyName("type")] public string Type { get; set; } = "text";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("description")] public string? Description { get; set; }
    [JsonPropertyName("default")] public JsonElement? Default { get; set; }
    [JsonPropertyName("options")] public List<string>? Options { get; set; }
}

public sealed class PluginPermissions
{
    /// <summary>Hosts dockhub.http.request may reach (https), "*.example.com" also matches example.com.</summary>
    [JsonPropertyName("network")] public List<string> Network { get; set; } = new();
    /// <summary>dockhub.clipboard.copy outside an action the user picked.</summary>
    [JsonPropertyName("clipboard")] public bool Clipboard { get; set; }
    [JsonPropertyName("notifications")] public bool Notifications { get; set; }
    /// <summary>dockhub.screen.pickColor: reads the color of one pixel the user clicks.</summary>
    [JsonPropertyName("screen")] public bool Screen { get; set; }
}

/// <summary>Reads and checks manifests, and what plugins answer.</summary>
public static class PluginRules
{
    public const int MaxCommands = 20;
    public const int MaxItems = 200;
    public const int MaxFields = 12;
    public const int MaxActions = 6;

    private static readonly Regex IdRx = new(@"^[a-z0-9][a-z0-9.\-]{1,62}[a-z0-9]$", RegexOptions.Compiled);
    private static readonly Regex CommandIdRx = new(@"^[A-Za-z0-9._\-]{1,40}$", RegexOptions.Compiled);
    private static readonly Regex AliasRx = new(@"^[a-z0-9]{1,12}$", RegexOptions.Compiled);
    private static readonly string[] SettingTypes = { "text", "secret", "number", "toggle", "choice" };

    public static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>The manifest, or null with a reason.</summary>
    public static PluginManifest? Parse(string json, out string? error)
    {
        error = null;
        PluginManifest? manifest;
        try { manifest = JsonSerializer.Deserialize<PluginManifest>(json, Options); }
        catch (Exception ex) { error = Phrases.L("manifest.json is invalid: {0}", ex.Message); return null; }
        if (manifest is null) { error = Phrases.L("manifest.json is empty."); return null; }
        if (!IdRx.IsMatch(manifest.Id)) { error = Phrases.L("The id must use lower-case letters, digits, dots and dashes."); return null; }
        if (string.IsNullOrWhiteSpace(manifest.Name)) { error = Phrases.L("The name is missing."); return null; }
        if (!Version.TryParse(manifest.Version, out _)) { error = Phrases.L("The version must look like 1.2.0."); return null; }
        if (!IsSafePath(manifest.Entry) || !manifest.Entry.EndsWith(".js", StringComparison.OrdinalIgnoreCase)) { error = Phrases.L("The entry must be a .js file in the plugin's folder."); return null; }
        if (manifest.Commands.Count is 0 or > MaxCommands) { error = Phrases.L("A plugin has 1 to {0} commands.", MaxCommands); return null; }
        var ids = new HashSet<string>();
        foreach (var command in manifest.Commands)
        {
            if (!CommandIdRx.IsMatch(command.Id) || !ids.Add(command.Id)) { error = Phrases.L("The command id \"{0}\" is invalid or repeated.", command.Id); return null; }
            if (string.IsNullOrWhiteSpace(command.Title) || command.Title.Length > 60) { error = Phrases.L("The command \"{0}\" needs a title of up to 60 characters.", command.Id); return null; }
            if (command.Mode is not ("view" or "action")) { error = Phrases.L("The command \"{0}\" has mode \"{1}\"; use view or action.", command.Id, command.Mode); return null; }
            if (command.Alias is { } alias && !AliasRx.IsMatch(alias)) { error = Phrases.L("The alias \"{0}\" must be 1 to 12 lower-case letters or digits.", alias); return null; }
        }
        foreach (var setting in manifest.Settings)
        {
            if (string.IsNullOrWhiteSpace(setting.Key) || !SettingTypes.Contains(setting.Type)) { error = Phrases.L("The setting \"{0}\" has an unknown type.", setting.Key); return null; }
            if (setting.Type == "secret" && setting.Default is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) }) { error = Phrases.L("The secret setting \"{0}\" can't have a default.", setting.Key); return null; }
        }
        foreach (var host in manifest.Permissions.Network)
            if (!IsHostPattern(host)) { error = Phrases.L("\"{0}\" is not a host name.", host); return null; }
        foreach (var file in manifest.Files)
            if (!IsSafePath(file)) { error = Phrases.L("The file \"{0}\" is outside the plugin's folder.", file); return null; }
        return manifest;
    }

    /// <summary>A relative path that stays inside the folder: no "..", no drive, no leading slash.</summary>
    public static bool IsSafePath(string path)
        => !string.IsNullOrWhiteSpace(path) && !Path.IsPathRooted(path) && !path.StartsWith('/') && !path.StartsWith('\\')
           && !path.Split('/', '\\').Any(p => p is ".." or "") && path.IndexOfAny(Path.GetInvalidPathChars()) < 0 && !path.Contains(':');

    private static bool IsHostPattern(string host)
    {
        var h = host.StartsWith("*.", StringComparison.Ordinal) ? host[2..] : host;
        return h.Length > 0 && Uri.CheckHostName(h) == UriHostNameType.Dns && h.Contains('.');
    }

    public static bool IsHostAllowed(PluginManifest manifest, string host)
    {
        if (host.Equals(manifest.HostName, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var allowed in manifest.Permissions.Network)
        {
            if (allowed.StartsWith("*.", StringComparison.Ordinal)
                ? host.EndsWith(allowed[1..], StringComparison.OrdinalIgnoreCase) || host.Equals(allowed[2..], StringComparison.OrdinalIgnoreCase)
                : host.Equals(allowed, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>Is <paramref name="available"/> newer than <paramref name="installed"/>? Unreadable versions are never newer.</summary>
    public static bool IsNewer(string available, string installed)
        => Version.TryParse(available, out var a) && Version.TryParse(installed, out var b) && a > b;

    /// <summary>Glyph (Segoe Fluent Icons, E000 to F8FF) or emoji text for an icon field; null when it is neither.</summary>
    public static (string? Glyph, string? Emoji) Icon(string? icon)
    {
        if (string.IsNullOrWhiteSpace(icon)) return (null, null);
        var text = icon.Trim();
        if (text.Length is 4 && int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code) && code is >= 0xE000 and <= 0xF8FF)
            return (char.ConvertFromUtf32(code), null);
        if (text.Length == 1 && text[0] is >= '' and <= '') return (text, null);
        return new StringInfo(text).LengthInTextElements is 1 or 2 ? (null, text) : (null, null);
    }

    // ------------------------------------------------------------------ Views

    /// <summary>What a command (or an action) answered: a view to show, nothing (close), or a problem.</summary>
    public static PluginView ParseView(JsonNode? node)
    {
        if (node is null) return PluginView.Close;
        if (node is not JsonObject json) return PluginView.Problem("A command must return a view object or nothing.");
        if (json["close"]?.GetValueKind() == JsonValueKind.True) return PluginView.Close;
        string type = Text(json["type"]) ?? "list";
        switch (type)
        {
            case "list":
            {
                var items = new List<PluginItem>();
                if (json["items"] is JsonArray array)
                    foreach (var entry in array.Take(MaxItems))
                        if (entry is JsonObject item && ParseItem(item) is { } parsed) items.Add(parsed);
                return new PluginView
                {
                    Kind = PluginViewKind.List,
                    Items = items,
                    Placeholder = Clip(Text(json["placeholder"]), 80),
                    Empty = Clip(Text(json["emptyText"]), 120),
                };
            }
            case "form":
            {
                var fields = new List<PluginField>();
                if (json["fields"] is JsonArray array)
                    foreach (var entry in array.Take(MaxFields))
                        if (entry is JsonObject field && ParseField(field) is { } parsed) fields.Add(parsed);
                string? submit = Text(json["submit"]);
                if (fields.Count == 0 || submit is null) return PluginView.Problem("A form needs fields and a submit action id.");
                return new PluginView
                {
                    Kind = PluginViewKind.Form,
                    Fields = fields,
                    Title = Clip(Text(json["title"]), 80),
                    Submit = submit,
                    SubmitTitle = Clip(Text(json["submitTitle"]), 30),
                };
            }
            default:
                return PluginView.Problem($"Unknown view type \"{type}\".");
        }
    }

    private static PluginItem? ParseItem(JsonObject json)
    {
        if (Clip(Text(json["title"]), 200) is not { Length: > 0 } title) return null;
        var actions = new List<PluginAction>();
        if (json["actions"] is JsonArray array)
            foreach (var entry in array.Take(MaxActions))
                if (entry is JsonObject action && ParseAction(action) is { } parsed) actions.Add(parsed);
        return new PluginItem(title, Clip(Text(json["subtitle"]), 200) ?? "", Clip(Text(json["icon"]), 16), Clip(Text(json["accessory"]), 40), actions);
    }

    public static PluginAction? ParseAction(JsonObject json)
    {
        string? type = Text(json["type"]);
        string? title = Clip(Text(json["title"]), 40);
        switch (type)
        {
            case "copy" or "paste" when Text(json["text"]) is { } text:
                return new PluginAction(type, title, Clip(text, 100_000)!, null);
            case "open" when Text(json["url"]) is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https":
                return new PluginAction("open", title, uri.AbsoluteUri, null);
            case "run" when Text(json["id"]) is { Length: > 0 and <= 80 } id:
                return new PluginAction("run", title, id, json["value"]?.DeepClone());
            default:
                return null;
        }
    }

    private static PluginField? ParseField(JsonObject json)
    {
        string? id = Text(json["id"]);
        string type = Text(json["type"]) ?? "text";
        if (id is not { Length: > 0 and <= 40 } || type is not ("text" or "textarea" or "choice" or "toggle")) return null;
        var options = json["options"] is JsonArray array ? array.Select(Text).OfType<string>().Take(50).ToList() : null;
        if (type == "choice" && options is not { Count: > 0 }) return null;
        return new PluginField(id, type, Clip(Text(json["label"]), 60) ?? id, json["value"]?.DeepClone(), options, Clip(Text(json["placeholder"]), 80));
    }

    private static string? Text(JsonNode? node)
        => node is JsonValue value && value.TryGetValue<string>(out var s) ? s : node is JsonValue n && n.GetValueKind() == JsonValueKind.Number ? n.ToJsonString() : null;

    private static string? Clip(string? text, int max) => text is null ? null : text.Length <= max ? text : text[..max];
}

public enum PluginViewKind { Close, List, Form, Problem }

public sealed class PluginView
{
    public PluginViewKind Kind { get; init; }
    public IReadOnlyList<PluginItem> Items { get; init; } = Array.Empty<PluginItem>();
    public IReadOnlyList<PluginField> Fields { get; init; } = Array.Empty<PluginField>();
    public string? Placeholder { get; init; }
    public string? Empty { get; init; }
    public string? Title { get; init; }
    public string? Submit { get; init; }
    public string? SubmitTitle { get; init; }
    public string? Error { get; init; }

    public static PluginView Close { get; } = new() { Kind = PluginViewKind.Close };

    public static PluginView Problem(string message) => new() { Kind = PluginViewKind.Problem, Error = message };
}

public sealed record PluginItem(string Title, string Subtitle, string? Icon, string? Accessory, IReadOnlyList<PluginAction> Actions);

/// <summary>copy/paste (Value = text), open (Value = link) or run (Value = the plugin's action id, with Data).</summary>
public sealed record PluginAction(string Type, string? Title, string Value, JsonNode? Data);

public sealed record PluginField(string Id, string Type, string Label, JsonNode? Value, IReadOnlyList<string>? Options, string? Placeholder);

/// <summary>The store's list of plugins (plugins/index.json in the DockHub repository).</summary>
public sealed class PluginIndex
{
    [JsonPropertyName("plugins")] public List<PluginIndexEntry> Plugins { get; set; } = new();

    public static PluginIndex Parse(string json)
    {
        var index = JsonSerializer.Deserialize<PluginIndex>(json, PluginRules.Options) ?? new PluginIndex();
        index.Plugins = index.Plugins.Where(p => p.Id.Length > 0 && p.Name.Length > 0 && PluginRules.IsSafePath(p.Folder)).ToList();
        return index;
    }
}

public sealed class PluginIndexEntry
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "1.0.0";
    [JsonPropertyName("author")] public string? Author { get; set; }
    [JsonPropertyName("description")] public string Description { get; set; } = "";
    [JsonPropertyName("icon")] public string? Icon { get; set; }
    /// <summary>The plugin's folder in the repository, such as plugins/github.</summary>
    [JsonPropertyName("folder")] public string Folder { get; set; } = "";
}
