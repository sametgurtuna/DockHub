using System.Text.Json;
using System.Text.Json.Nodes;

namespace DockHub.Core.Settings;

/// <summary>What Load found and did, for the log and for telling the user once.</summary>
public sealed record LoadReport
{
    /// <summary>No settings yet: a new install.</summary>
    public bool FirstRun { get; init; }

    /// <summary>2.0 started over 1.x's settings for the first time; <see cref="Backup"/> is the copy made before.</summary>
    public bool Migrated { get; init; }

    public string? Backup { get; init; }

    /// <summary>config.json was broken and this backup was used instead (the broken file is kept next to it).</summary>
    public string? RecoveredFrom { get; init; }

    /// <summary>config.v2.json was broken and was made again.</summary>
    public bool V2Rebuilt { get; init; }

    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>
/// Loads, migrates, backs up and saves DockHub's settings: config.json (shared with 1.x and Mac) and config.v2.json
/// (2.0's own). Rules (plans/v2.0-yol-haritasi.md): take 1.x's settings over automatically, copy them first, and
/// never lose a setting, whichever version wrote it.
/// </summary>
public sealed class SettingsStore(SettingsPaths paths, TimeProvider? time = null)
{
    /// <summary>Daily copies kept of each file, as in 1.x.</summary>
    public const int DailyBackupsKept = 7;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private bool _sharedDirty;
    private bool _v2Dirty;

    public SettingsPaths Paths { get; } = paths;

    public SharedConfig Shared { get; private set; } = SharedConfig.CreateDefault();

    public V2Settings V2 { get; private set; } = new();

    public LoadReport? LastLoad { get; private set; }

    /// <summary>Raised after either file changed in memory: the app saves a moment later.</summary>
    public event Action? Changed;

    /// <param name="defaultItems">The items of a new install (the app reads the Windows taskbar's pins).</param>
    public LoadReport Load(Func<IEnumerable<DockItemNode>>? defaultItems = null)
    {
        Directory.CreateDirectory(Paths.Root);
        var notes = new List<string>();
        bool firstRun = !File.Exists(Paths.SharedConfig);
        string? recoveredFrom = null;

        if (firstRun)
        {
            Shared = SharedConfig.CreateDefault(defaultItems?.Invoke());
            _sharedDirty = true;
        }
        else
        {
            (Shared, recoveredFrom) = ReadShared(notes, defaultItems);
            if (recoveredFrom is not null) _sharedDirty = true;
        }

        bool migrated = false, rebuilt = false;
        string? backup = null;
        if (File.Exists(Paths.V2Config))
        {
            var v2 = TryReadV2(Paths.V2Config, notes);
            if (v2 is null)
            {
                Keep(Paths.V2Config, "corrupt");
                v2 = DailyBackups("config.v2-").Select(f => TryReadV2(f, notes)).FirstOrDefault(s => s is not null);
                rebuilt = v2 is null;
                v2 ??= Migration1x.CreateV2(Shared);
                _v2Dirty = true;
            }
            V2 = v2;
        }
        else if (!firstRun)
        {
            // The first start of 2.0 over 1.x's settings: copy them before anything changes.
            int fromVersion = Shared.FileVersion;
            backup = BackupBefore2();
            V2 = Migration1x.CreateV2(Shared);
            V2.Migration = new MigrationRecord
            {
                At = _time.GetUtcNow(),
                FromVersion = fromVersion,
                Backup = backup is null ? null : Path.GetRelativePath(Paths.Root, backup),
            };
            migrated = true;
            _v2Dirty = true;
            notes.Add($"took over the settings of DockHub {(fromVersion >= 2 ? "1.x" : "0.x")} (version {fromVersion})");
        }
        else
        {
            V2 = new V2Settings();
            _v2Dirty = true;
        }

        Shared.Changed += _ => { _sharedDirty = true; Changed?.Invoke(); };

        // 2.0's own file is written right away, so the migration happens once. config.json is written only when a
        // setting changes: until then 1.x's file stays exactly as it was.
        if (_v2Dirty) Save();

        LastLoad = new LoadReport
        {
            FirstRun = firstRun,
            Migrated = migrated,
            Backup = backup,
            RecoveredFrom = recoveredFrom,
            V2Rebuilt = rebuilt,
            Notes = notes,
        };
        return LastLoad;
    }

    /// <summary>For code that changed <see cref="V2"/>: it is saved a moment later.</summary>
    public void NotifyV2Changed()
    {
        _v2Dirty = true;
        Changed?.Invoke();
    }

    public bool HasUnsavedChanges => _sharedDirty || _v2Dirty;

    /// <summary>Writes what changed. Each file is replaced in one step.</summary>
    public void Save()
    {
        if (_sharedDirty)
        {
            JsonFiles.WriteAtomic(Paths.SharedConfig, Shared.ToJson());
            _sharedDirty = false;
        }
        if (_v2Dirty)
        {
            JsonFiles.WriteAtomic(Paths.V2Config, JsonSerializer.Serialize(V2, V2SettingsJson.Default.V2Settings));
            _v2Dirty = false;
        }
    }

    /// <summary>
    /// The first save of each day keeps a copy of both files, for a week. config.json's copies use 1.x's names
    /// (config-yyyyMMdd.json), so 1.x can recover from them too.
    /// </summary>
    public void DailyBackup()
    {
        string day = _time.GetLocalNow().ToString("yyyyMMdd");
        Directory.CreateDirectory(Paths.Backups);
        Copy(Paths.SharedConfig, Path.Combine(Paths.Backups, $"config-{day}.json"));
        Copy(Paths.V2Config, Path.Combine(Paths.Backups, $"config.v2-{day}.json"));
        foreach (string prefix in new[] { "config-", "config.v2-" })
            foreach (string old in DailyBackups(prefix).Skip(DailyBackupsKept))
                File.Delete(old);

        static void Copy(string from, string to)
        {
            if (File.Exists(from) && !File.Exists(to)) File.Copy(from, to);
        }
    }

    /// <summary>A copy of config.json before something replaces much of it (config-before-sync.json; the last one is kept).</summary>
    public void CopyBefore(string what)
    {
        Directory.CreateDirectory(Paths.Backups);
        JsonFiles.WriteAtomic(Path.Combine(Paths.Backups, $"before-{what}.json"), Shared.ToJson());
    }

    /// <summary>Daily backups whose name starts with the prefix, newest first.</summary>
    public IEnumerable<string> DailyBackups(string prefix)
    {
        if (!Directory.Exists(Paths.Backups)) return [];
        return Directory.EnumerateFiles(Paths.Backups, prefix + "*.json")
            .Where(f => IsDaily(Path.GetFileNameWithoutExtension(f), prefix))
            .OrderByDescending(f => f, StringComparer.Ordinal)
            .ToList();
    }

    private static bool IsDaily(string name, string prefix) => name.Length == prefix.Length + 8 && name[prefix.Length..].All(char.IsAsciiDigit);

    private (SharedConfig Config, string? RecoveredFrom) ReadShared(List<string> notes, Func<IEnumerable<DockItemNode>>? defaultItems)
    {
        try
        {
            if (JsonFiles.ReadObject(Paths.SharedConfig) is { } root) return (new SharedConfig(root), null);
            notes.Add("config.json holds no settings object");
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            notes.Add("config.json is unreadable: " + e.Message);
        }
        Keep(Paths.SharedConfig, "corrupt");
        foreach (string backup in DailyBackups("config-"))
        {
            try
            {
                if (JsonFiles.ReadObject(backup) is { } root)
                {
                    notes.Add("settings restored from " + Path.GetFileName(backup));
                    return (new SharedConfig(root), backup);
                }
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
            {
                // An older one, then.
            }
        }
        notes.Add("no usable backup: starting with the defaults");
        return (SharedConfig.CreateDefault(defaultItems?.Invoke()), "defaults");
    }

    private static V2Settings? TryReadV2(string path, List<string> notes)
    {
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(path), V2SettingsJson.Default.V2Settings);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            notes.Add($"{Path.GetFileName(path)} is unreadable: {e.Message}");
            return null;
        }
    }

    /// <summary>The copy of 1.x's config.json made before 2.0 first changes anything. 1.x never deletes it.</summary>
    private string? BackupBefore2()
    {
        Directory.CreateDirectory(Paths.Backups);
        string target = Path.Combine(Paths.Backups, $"before-2.0-config-{_time.GetLocalNow():yyyyMMdd-HHmmss}.json");
        File.Copy(Paths.SharedConfig, target, overwrite: true);
        return target;
    }

    /// <summary>A broken file is kept next to the original, never deleted.</summary>
    private void Keep(string path, string why)
    {
        try
        {
            if (File.Exists(path)) File.Copy(path, $"{path}.{why}-{_time.GetLocalNow():yyyyMMddHHmmss}", overwrite: true);
        }
        catch (IOException)
        {
            // Nothing more to do: the file is still there.
        }
    }
}
