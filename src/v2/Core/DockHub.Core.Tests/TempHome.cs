using DockHub.Core.Settings;

namespace DockHub.Core.Tests;

/// <summary>An empty settings folder for one test, deleted afterwards.</summary>
internal sealed class TempHome : IDisposable
{
    public TempHome()
    {
        Root = Path.Combine(Path.GetTempPath(), "dockhub-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        Paths = new SettingsPaths(Root);
    }

    public string Root { get; }

    public SettingsPaths Paths { get; }

    public static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    /// <summary>Puts 1.x's settings file in place, as a PC on 1.7 would have it.</summary>
    public string With1xConfig()
    {
        File.Copy(Fixture("config-windows.json"), Paths.SharedConfig);
        return File.ReadAllText(Paths.SharedConfig);
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); }
        catch (IOException) { }
    }
}

/// <summary>A clock the test sets.</summary>
internal sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}
