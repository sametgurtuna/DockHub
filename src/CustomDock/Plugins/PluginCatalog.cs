using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CustomDock.Core;

namespace CustomDock.Plugins;

/// <summary>
/// The launcher plugins: the ones shipped with DockHub (the app's Plugins folder) and the ones installed from the
/// store or a .dockplugin file (%AppData%\DockHub\plugins). An installed copy with the same id replaces the shipped one.
/// </summary>
public static class PluginCatalog
{
    public static string UserDir => Path.Combine(AppPaths.Root, "plugins");

    public static string BuiltInDir => Path.Combine(AppContext.BaseDirectory, "Plugins");

    /// <summary>Settings, storage and the on/off state of every plugin: on this PC only, never synced.</summary>
    public static string DataDir => Path.Combine(AppPaths.Root, "plugins-data");

    private static List<PluginManifest>? s_plugins;
    private static HashSet<string>? s_disabled;

    public static event Action? Changed;

    public static IReadOnlyList<PluginManifest> All => s_plugins ??= Load();

    public static IEnumerable<PluginManifest> Enabled => All.Where(p => !IsDisabled(p.Id));

    public static PluginManifest? Find(string id) => All.FirstOrDefault(p => p.Id == id);

    public static void Reload()
    {
        s_plugins = Load();
        Changed?.Invoke();
    }

    private static List<PluginManifest> Load()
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
        if (!File.Exists(path)) { error = L.T("manifest.json is missing."); return null; }
        var manifest = PluginRules.Parse(File.ReadAllText(path), out var problem);
        if (manifest is null) { error = L.T(problem ?? "manifest.json is invalid."); return null; }
        if (!File.Exists(Path.Combine(folder, manifest.Entry))) { error = L.T("The entry file {0} doesn't exist.", manifest.Entry); return null; }
        if (manifest.MinDockHubVersion is { } min && Version.TryParse(min, out var required) &&
            Version.TryParse(AppInfo.Version, out var current) && current < required)
        {
            error = L.T("Needs DockHub {0} or newer.", min);
            return null;
        }
        manifest.Folder = folder;
        return manifest;
    }

    // ------------------------------------------------------------------ On and off

    private static string StatePath => Path.Combine(DataDir, "state.json");

    private static HashSet<string> Disabled
    {
        get
        {
            if (s_disabled is not null) return s_disabled;
            s_disabled = new HashSet<string>();
            try
            {
                if (File.Exists(StatePath) && JsonNode.Parse(File.ReadAllText(StatePath))?["disabled"] is JsonArray list)
                    foreach (var id in list) if (id?.GetValue<string>() is { } s) s_disabled.Add(s);
            }
            catch (Exception ex)
            {
                Log.Warn($"Couldn't read plugin state: {ex.Message}");
            }
            return s_disabled;
        }
    }

    public static bool IsDisabled(string id) => Disabled.Contains(id);

    public static void SetEnabled(string id, bool enabled)
    {
        if (enabled ? !Disabled.Remove(id) : !Disabled.Add(id)) return;
        WriteJson(StatePath, new JsonObject { ["disabled"] = new JsonArray(Disabled.Select(d => (JsonNode)d).ToArray()) });
        if (!enabled) PluginHost.Stop(id);
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ Settings and storage

    public const int MaxStorageBytes = 256 * 1024;

    private static string DataFile(string id, string name) => Path.Combine(DataDir, id, name);

    /// <summary>The values the user set (secrets still encrypted), keyed by setting.</summary>
    public static JsonObject SavedSettings(string id) => ReadJson(DataFile(id, "settings.json"));

    /// <summary>Defaults overlaid with the user's values, secrets decrypted: what the plugin gets.</summary>
    public static JsonObject Settings(PluginManifest manifest)
    {
        var saved = SavedSettings(manifest.Id);
        var merged = new JsonObject();
        foreach (var field in manifest.Settings)
        {
            if (field.Type == "secret")
            {
                merged[field.Key] = saved[field.Key]?.GetValue<string>() is { Length: > 0 } sealedValue ? Unprotect(sealedValue) : "";
                continue;
            }
            merged[field.Key] = saved[field.Key]?.DeepClone() ?? (field.Default is { } d ? JsonNode.Parse(d.GetRawText()) : null);
        }
        return merged;
    }

    public static void SetSetting(PluginManifest manifest, string key, JsonNode? value)
    {
        var field = manifest.Settings.FirstOrDefault(s => s.Key == key);
        if (field is null) return;
        var saved = SavedSettings(manifest.Id);
        if (field.Type == "secret")
        {
            string text = value?.GetValue<string>() ?? "";
            saved[key] = text.Length == 0 ? null : Protect(text);
        }
        else
        {
            saved[key] = value?.DeepClone();
        }
        WriteJson(DataFile(manifest.Id, "settings.json"), saved);
        PluginHost.SettingsChanged(manifest.Id);
    }

    public static JsonObject Storage(string id) => ReadJson(DataFile(id, "storage.json"));

    public static void SetStorage(string id, string key, JsonNode? value)
    {
        if (key.Length is 0 or > 100) throw new InvalidOperationException("Storage keys are 1 to 100 characters.");
        var storage = Storage(id);
        storage[key] = value?.DeepClone();
        var json = storage.ToJsonString();
        if (Encoding.UTF8.GetByteCount(json) > MaxStorageBytes) throw new InvalidOperationException("The plugin's storage is full (256 KB).");
        WriteJson(DataFile(id, "storage.json"), storage);
    }

    private static string Protect(string text)
        => Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(text), null, DataProtectionScope.CurrentUser));

    private static string Unprotect(string sealedText)
    {
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(sealedText), null, DataProtectionScope.CurrentUser)); }
        catch { return ""; }
    }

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

    private static void WriteJson(string path, JsonNode json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, json.ToJsonString());
        File.Move(temp, path, overwrite: true);
    }

    // ------------------------------------------------------------------ Install and uninstall

    public const long MaxPackageBytes = 10 * 1024 * 1024;

    /// <summary>Reads a .dockplugin (zip) into a temporary folder without installing it.</summary>
    public static PluginManifest? Inspect(string package, out string? error)
    {
        error = null;
        var temp = Path.Combine(Path.GetTempPath(), "dockhub-plugin-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            if (new FileInfo(package).Length > MaxPackageBytes) { error = L.T("The package is larger than {0} MB.", MaxPackageBytes / 1024 / 1024); return null; }
            using (var zip = ZipFile.OpenRead(package))
            {
                if (zip.Entries.Count > 200 || zip.Entries.Sum(e => e.Length) > 4 * MaxPackageBytes) { error = L.T("The package is too large."); return null; }
            }
            ZipFile.ExtractToDirectory(package, temp);
        }
        catch (Exception ex)
        {
            error = L.T("The package can't be opened: {0}", ex.Message);
            return null;
        }
        string root = File.Exists(Path.Combine(temp, "manifest.json"))
            ? temp
            : Directory.EnumerateDirectories(temp).FirstOrDefault(d => File.Exists(Path.Combine(d, "manifest.json"))) ?? temp;
        return Read(root, out error);
    }

    /// <summary>Copies a checked plugin folder into the user's plugins, replacing an older copy.</summary>
    public static void Install(PluginManifest manifest)
    {
        var target = Path.Combine(UserDir, manifest.Id);
        PluginHost.Stop(manifest.Id);
        if (Path.GetFullPath(manifest.Folder).TrimEnd('\\', '/') != Path.GetFullPath(target).TrimEnd('\\', '/'))
        {
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            CopyFolder(manifest.Folder, target);
        }
        Log.Info($"Installed plugin {manifest.Id} {manifest.Version}");
        Reload();
    }

    /// <summary>Removes an installed plugin (a shipped one goes back to the shipped version) and its data.</summary>
    public static void Uninstall(PluginManifest manifest)
    {
        PluginHost.Stop(manifest.Id);
        var folder = Path.Combine(UserDir, manifest.Id);
        try
        {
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

    public static bool HasBuiltIn(string id)
        => Directory.Exists(BuiltInDir) && Directory.EnumerateDirectories(BuiltInDir).Any(d => Read(d, out _)?.Id == id);

    /// <summary>True for a plugin the user installed (not the shipped copy).</summary>
    public static bool IsUserInstalled(PluginManifest manifest)
        => !manifest.BuiltIn;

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
        if (manifest.Permissions.Network.Count > 0) list.Add(L.T("Connect to {0}", string.Join(", ", manifest.Permissions.Network)));
        if (manifest.Permissions.Clipboard) list.Add(L.T("Copy to the clipboard"));
        if (manifest.Permissions.Notifications) list.Add(L.T("Show notifications"));
        if (manifest.Permissions.Screen) list.Add(L.T("Read the color of a pixel you click"));
        return list;
    }

    public static JsonSerializerOptions JsonOptions => PluginRules.Options;
}
