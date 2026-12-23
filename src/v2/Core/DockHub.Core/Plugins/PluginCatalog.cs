using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using DockHub.Core.Diagnostics;
using DockHub.Core.Language;
using DockHub.Core.Settings;
using DockHub.Core.WebWidgets;

namespace DockHub.Core.Plugins;

/// <summary>
/// The launcher plugins: the ones shipped with DockHub (the app's Plugins folder) and the ones installed from the
/// store or a .dockplugin file (%AppData%\DockHub\plugins). An installed copy with the same id replaces the shipped one.
/// </summary>
public sealed class PluginCatalog(string root, string builtInDir, PluginCatalog.ISecrets secrets)
{
    /// <summary>Where secret settings go: Windows Credential Manager in the app. Never a file.</summary>
    public interface ISecrets
    {
        string? Get(string name);

        /// <summary>Saves it, or with null forgets it; false when it couldn't be saved.</summary>
        bool Set(string name, string? value);

        /// <summary>A secret 1.x kept encrypted in the plugin's settings file; null when it can't be read here.</summary>
        string? Unseal(string value);
    }

    public string UserDir { get; } = Path.Combine(root, "plugins");

    public string BuiltInDir { get; } = builtInDir;

    /// <summary>Settings, storage and the on/off state of every plugin: on this PC only, never synced.</summary>
    public string DataDir { get; } = Path.Combine(root, "plugins-data");

    private List<PluginManifest>? _plugins;
    private HashSet<string>? _disabled;

    public event Action? Changed;

    /// <summary>The plugin must stop running: it was turned off, replaced or removed.</summary>
    public event Action<string>? Stopped;

    /// <summary>A setting of the plugin changed.</summary>
    public event Action<string>? SettingsChanged;

    public IReadOnlyList<PluginManifest> All => _plugins ??= Load();

    public IEnumerable<PluginManifest> Enabled => All.Where(p => !IsDisabled(p.Id));

    public PluginManifest? Find(string id) => All.FirstOrDefault(p => p.Id == id);

    public void Reload()
    {
        _plugins = Load();
        Changed?.Invoke();
    }

    private List<PluginManifest> Load()
    {
        var found = new Dictionary<string, PluginManifest>();
        foreach (var (dir, builtIn) in new[] { (BuiltInDir, true), (UserDir, false) })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var folder in Directory.EnumerateDirectories(dir))
            {
                if (Read(folder, out var error) is not { } manifest)
                {
                    Log.Warn($"Plugin in {folder} skipped: {error}");
                    continue;
                }
                manifest.BuiltIn = builtIn;
                // An installed copy (an update from the store) replaces the shipped one.
                found[manifest.Id] = manifest;
            }
        }
        return found.Values.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Reads a plugin folder; null with a reason when it isn't one.</summary>
    public static PluginManifest? Read(string folder, out string? error)
    {
        error = null;
        string path = Path.Combine(folder, "manifest.json");
        if (!File.Exists(path)) { error = Phrases.L("manifest.json is missing."); return null; }
        var manifest = PluginRules.Parse(File.ReadAllText(path), out var problem);
        if (manifest is null) { error = problem; return null; }
        if (!File.Exists(Path.Combine(folder, manifest.Entry))) { error = Phrases.L("The entry file {0} doesn't exist.", manifest.Entry); return null; }
        if (manifest.MinDockHubVersion is { } min && Version.TryParse(min, out var required) &&
            WebWidgetCatalog.AppVersion < required)
        {
            error = Phrases.L("Needs DockHub {0} or newer.", min);
            return null;
        }
        manifest.Folder = folder;
        return manifest;
    }

    // ------------------------------------------------------------------ On and off

    private string StatePath => Path.Combine(DataDir, "state.json");

    private HashSet<string> Disabled
    {
        get
        {
            if (_disabled is not null) return _disabled;
            _disabled = new HashSet<string>();
            try
            {
                if (File.Exists(StatePath) && JsonNode.Parse(File.ReadAllText(StatePath))?["disabled"] is JsonArray list)
                    foreach (var id in list) if (id?.GetValue<string>() is { } s) _disabled.Add(s);
            }
            catch (Exception ex)
            {
                Log.Warn($"Couldn't read plugin state: {ex.Message}");
            }
            return _disabled;
        }
    }

    public bool IsDisabled(string id) => Disabled.Contains(id);

    public void SetEnabled(string id, bool enabled)
    {
        if (enabled ? !Disabled.Remove(id) : !Disabled.Add(id)) return;
        WriteJson(StatePath, new JsonObject { ["disabled"] = new JsonArray(Disabled.Select(d => (JsonNode)d).ToArray()) });
        if (!enabled) Stopped?.Invoke(id);
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ Settings and storage

    public const int MaxStorageBytes = 256 * 1024;

    private string DataFile(string id, string name) => Path.Combine(DataDir, id, name);

    /// <summary>The values the user set, keyed by setting. Secrets are not here, except ones 1.x kept (encrypted).</summary>
    public JsonObject SavedSettings(string id) => ReadJson(DataFile(id, "settings.json"));

    /// <summary>Defaults overlaid with the user's values and the secrets: what the plugin gets.</summary>
    public JsonObject Settings(PluginManifest manifest)
    {
        var saved = SavedSettings(manifest.Id);
        var merged = new JsonObject();
        foreach (var field in manifest.Settings)
        {
            if (field.Type == "secret")
            {
                merged[field.Key] = Secret(manifest.Id, field.Key, saved) ?? "";
                continue;
            }
            merged[field.Key] = saved[field.Key]?.DeepClone() ?? (field.Default is { } d ? JsonNode.Parse(d.GetRawText()) : null);
        }
        return merged;
    }

    public void SetSetting(PluginManifest manifest, string key, JsonNode? value)
    {
        var field = manifest.Settings.FirstOrDefault(s => s.Key == key);
        if (field is null) return;
        var saved = SavedSettings(manifest.Id);
        if (field.Type == "secret")
        {
            string text = value?.GetValue<string>() ?? "";
            if (!secrets.Set(SecretName(manifest.Id, key), text.Length == 0 ? null : text))
                throw new InvalidOperationException(Phrases.L("The secret couldn't be saved."));
            // The copy 1.x kept goes, so an old value can't come back.
            saved.Remove(key);
        }
        else
        {
            saved[key] = value?.DeepClone();
        }
        WriteJson(DataFile(manifest.Id, "settings.json"), saved);
        SettingsChanged?.Invoke(manifest.Id);
    }

    public JsonObject Storage(string id) => ReadJson(DataFile(id, "storage.json"));

    public void SetStorage(string id, string key, JsonNode? value)
    {
        if (key.Length is 0 or > 100) throw new InvalidOperationException("Storage keys are 1 to 100 characters.");
        var storage = Storage(id);
        storage[key] = value?.DeepClone();
        var json = storage.ToJsonString();
        if (Encoding.UTF8.GetByteCount(json) > MaxStorageBytes) throw new InvalidOperationException("The plugin's storage is full (256 KB).");
        WriteJson(DataFile(id, "storage.json"), storage);
    }

    private static string SecretName(string id, string key) => $"plugin-{id}-{key}";

    private string? Secret(string id, string key, JsonObject saved)
        => secrets.Get(SecretName(id, key)) is { Length: > 0 } value ? value
            : saved[key] is JsonValue old && old.TryGetValue<string>(out var sealedValue) && sealedValue.Length > 0 ? secrets.Unseal(sealedValue)
            : null;

    /// <summary>Whether a secret setting has a value (the settings page never shows the value).</summary>
    public bool HasSecret(PluginManifest manifest, string key) => Secret(manifest.Id, key, SavedSettings(manifest.Id)) is { Length: > 0 };

    private static JsonObject ReadJson(string path)
    {
        try
        {
            if (File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject json) return json;
        }
        catch (Exception ex)
        {
            Log.Warn($"Couldn't read {path}: {ex.Message}");
        }
        return new JsonObject();
    }

    private static void WriteJson(string path, JsonNode json) => JsonFiles.WriteAtomic(path, json);

    // ------------------------------------------------------------------ Install and uninstall

    public const long MaxPackageBytes = 10 * 1024 * 1024;

    /// <summary>Reads a .dockplugin (zip) into a temporary folder without installing it.</summary>
    public static PluginManifest? Inspect(string package, out string? error)
    {
        error = null;
        var temp = Path.Combine(Path.GetTempPath(), "dockhub-plugin-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            if (new FileInfo(package).Length > MaxPackageBytes) { error = Phrases.L("The package is larger than {0} MB.", MaxPackageBytes / 1024 / 1024); return null; }
            using (var zip = ZipFile.OpenRead(package))
            {
                if (zip.Entries.Count > 200 || zip.Entries.Sum(e => e.Length) > 4 * MaxPackageBytes) { error = Phrases.L("The package is too large."); return null; }
            }
            ZipFile.ExtractToDirectory(package, temp);
        }
        catch (Exception ex)
        {
            error = Phrases.L("The package can't be opened: {0}", ex.Message);
            return null;
        }
        string root = File.Exists(Path.Combine(temp, "manifest.json"))
            ? temp
            : Directory.EnumerateDirectories(temp).FirstOrDefault(d => File.Exists(Path.Combine(d, "manifest.json"))) ?? temp;
        return Read(root, out error);
    }

    /// <summary>Copies a checked plugin folder into the user's plugins, replacing an older copy.</summary>
    public void Install(PluginManifest manifest)
    {
        var target = Path.Combine(UserDir, manifest.Id);
        Stopped?.Invoke(manifest.Id);
        if (Path.GetFullPath(manifest.Folder).TrimEnd('\\', '/') != Path.GetFullPath(target).TrimEnd('\\', '/'))
        {
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            CopyFolder(manifest.Folder, target);
        }
        Log.Info($"Installed plugin {manifest.Id} {manifest.Version}");
        Reload();
    }

    /// <summary>Removes an installed plugin (a shipped one goes back to the shipped version) and its data.</summary>
    public void Uninstall(PluginManifest manifest)
    {
        Stopped?.Invoke(manifest.Id);
        var folder = Path.Combine(UserDir, manifest.Id);
        try
        {
            if (!HasBuiltIn(manifest.Id))
                foreach (var setting in manifest.Settings.Where(x => x.Type == "secret")) secrets.Set(SecretName(manifest.Id, setting.Key), null);
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            var data = Path.Combine(DataDir, manifest.Id);
            if (!HasBuiltIn(manifest.Id) && Directory.Exists(data)) Directory.Delete(data, recursive: true);
        }
        catch (Exception ex)
        {
            Log.Warn($"Couldn't remove plugin {manifest.Id}: {ex.Message}");
        }
        Reload();
    }

    public bool HasBuiltIn(string id)
        => Directory.Exists(BuiltInDir) && Directory.EnumerateDirectories(BuiltInDir).Any(d => Read(d, out _)?.Id == id);

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(from, file);
            var target = Path.Combine(to, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    /// <summary>The permissions a plugin asks for, in words (for the install prompt and the plugin's row).</summary>
    public static List<string> PermissionText(PluginManifest manifest)
    {
        var list = new List<string>();
        if (manifest.Permissions.Network.Count > 0) list.Add(Phrases.L("Connect to {0}", string.Join(", ", manifest.Permissions.Network)));
        if (manifest.Permissions.Clipboard) list.Add(Phrases.L("Copy to the clipboard"));
        if (manifest.Permissions.Notifications) list.Add(Phrases.L("Show notifications"));
        if (manifest.Permissions.Screen) list.Add(Phrases.L("Read the color of a pixel you click"));
        return list;
    }
}
