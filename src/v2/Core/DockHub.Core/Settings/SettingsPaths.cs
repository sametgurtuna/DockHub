namespace DockHub.Core.Settings;

/// <summary>Where DockHub keeps its files: %AppData%\DockHub, or the folder in DOCKHUB_HOME (tests, portable use).</summary>
public sealed class SettingsPaths
{
    public SettingsPaths(string root, string? cache = null)
    {
        Root = Path.GetFullPath(root);
        Cache = cache is null ? Path.Combine(Root, "cache") : Path.GetFullPath(cache);
    }

    public string Root { get; }

    /// <summary>
    /// What DockHub can make again (lyrics it looked up), as in 1.x: %LocalAppData%\DockHub\cache, so it doesn't roam
    /// with the profile, or a cache folder in a custom home. Not part of backups.
    /// </summary>
    public string Cache { get; }

    /// <summary>
    /// The settings that DockHub 1.x, 2.0 and DockHub for Mac share, under the same names. Sync carries this file
    /// between computers, so a Mac on 1.7 keeps reading what a PC on 2.0 writes.
    /// </summary>
    public string SharedConfig => Path.Combine(Root, "config.json");

    /// <summary>Settings only 2.0 has. 1.x never reads or writes this file, so going back to 1.7 changes nothing.</summary>
    public string V2Config => Path.Combine(Root, "config.v2.json");

    /// <summary>Daily copies of the settings, and the copy made before 2.0 first changed them.</summary>
    public string Backups => Path.Combine(Root, "backups");

    /// <summary>Widget data (notes, reminders...), as in 1.x.</summary>
    public string Data => Path.Combine(Root, "data");

    public string Logs => Path.Combine(Root, "logs");

    /// <summary>What must be undone if DockHub stops without cleaning up (a hidden taskbar). Shared with 1.x.</summary>
    public string Session => Path.Combine(Root, "session.json");

    public static SettingsPaths FromEnvironment()
    {
        string? custom = Variable("DOCKHUB_HOME") ?? Variable("CUSTOMDOCK_HOME");
        if (custom is not null) return new SettingsPaths(custom);
        return new SettingsPaths(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DockHub"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DockHub", "cache"));
    }

    private static string? Variable(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;
}
