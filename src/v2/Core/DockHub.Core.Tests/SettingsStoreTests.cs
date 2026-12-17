using System.Text.Json.Nodes;
using DockHub.Core.Settings;

namespace DockHub.Core.Tests;

public class SettingsStoreTests
{
    private static readonly DateTimeOffset Morning = new(2026, 12, 18, 7, 30, 0, TimeSpan.Zero);

    [Fact]
    public void A_new_install_gets_defaults_and_its_own_items()
    {
        using var home = new TempHome();
        var store = new SettingsStore(home.Paths);
        var report = store.Load(() => [DockItemNode.App(@"C:\Windows\explorer.exe", "File Explorer")]);

        Assert.True(report.FirstRun);
        Assert.False(report.Migrated);
        Assert.Single(store.Shared.Items);
        Assert.Equal(GlassKind.Shaped, store.V2.Glass);
        Assert.Equal(StartMenuChoice.DockHub, store.V2.StartMenu);
        Assert.False(store.Shared.AssistantEnabled);
        store.Save();
        Assert.True(File.Exists(home.Paths.SharedConfig));
        Assert.True(File.Exists(home.Paths.V2Config));
    }

    [Fact]
    public void Taking_over_1x_copies_the_file_first_and_leaves_it_untouched()
    {
        using var home = new TempHome();
        string original = home.With1xConfig();
        var store = new SettingsStore(home.Paths, new FixedTime(Morning));
        var report = store.Load();

        Assert.True(report.Migrated);
        Assert.NotNull(report.Backup);
        Assert.Equal(original, File.ReadAllText(report.Backup!));
        Assert.StartsWith("before-2.0-config-", Path.GetFileName(report.Backup));
        // Until a setting changes, 1.x's file is exactly as it was: going back to 1.7 loses nothing.
        Assert.Equal(original, File.ReadAllText(home.Paths.SharedConfig));
        Assert.True(File.Exists(home.Paths.V2Config));
        Assert.Equal(2, store.V2.Migration!.FromVersion);
        Assert.Equal(Path.Combine("backups", Path.GetFileName(report.Backup)), store.V2.Migration.Backup);
    }

    [Fact]
    public void The_takeover_happens_once()
    {
        using var home = new TempHome();
        home.With1xConfig();
        new SettingsStore(home.Paths, new FixedTime(Morning)).Load();
        var second = new SettingsStore(home.Paths, new FixedTime(Morning.AddDays(1))).Load();

        Assert.False(second.Migrated);
        Assert.Single(Directory.GetFiles(home.Paths.Backups, "before-2.0-*"));
    }

    [Fact]
    public void The_1x_backup_name_is_not_one_1x_would_prune_or_restore_from()
    {
        // 1.x keeps a week of "config-*.json" and restores the newest of them: the copy made before 2.0 must not match.
        using var home = new TempHome();
        home.With1xConfig();
        var report = new SettingsStore(home.Paths, new FixedTime(Morning)).Load();
        Assert.DoesNotContain(report.Backup!, Directory.GetFiles(home.Paths.Backups, "config-*.json"));
    }

    [Fact]
    public void The_1x_glass_maps_to_the_closest_2_0_glass()
    {
        Assert.Equal(GlassKind.Shaped, Migration1x.GlassFor(BackdropKind.Blur));
        Assert.Equal(GlassKind.Acrylic, Migration1x.GlassFor(BackdropKind.Acrylic));
        Assert.Equal(GlassKind.Color, Migration1x.GlassFor(BackdropKind.Solid));
        Assert.Equal(GlassKind.Color, Migration1x.GlassFor(BackdropKind.Transparent));

        using var home = new TempHome();
        home.With1xConfig(); // "backdrop": "Transparent"
        var store = new SettingsStore(home.Paths);
        store.Load();
        Assert.Equal(GlassKind.Color, store.V2.Glass);
    }

    [Fact]
    public void Every_1x_setting_survives_a_2_0_save()
    {
        using var home = new TempHome();
        var before = JsonNode.Parse(home.With1xConfig())!.AsObject();
        var store = new SettingsStore(home.Paths);
        store.Load();
        store.Shared.Theme = ThemePreference.Light;
        store.Save();

        var after = JsonNode.Parse(File.ReadAllText(home.Paths.SharedConfig))!.AsObject();
        Assert.Equal(3, after["version"]!.GetValue<int>());
        Assert.Equal("Light", after["theme"]!.GetValue<string>());
        foreach (var (name, value) in before)
        {
            if (name is "version" or "theme") continue;
            Assert.True(after.ContainsKey(name), $"{name} was lost");
            Assert.True(JsonNode.DeepEquals(value, after[name]), $"{name} changed");
        }
    }

    [Fact]
    public void A_broken_config_is_kept_and_the_newest_daily_backup_is_used()
    {
        using var home = new TempHome();
        Directory.CreateDirectory(home.Paths.Backups);
        File.Copy(TempHome.Fixture("config-windows.json"), Path.Combine(home.Paths.Backups, "config-20261215.json"));
        File.WriteAllText(Path.Combine(home.Paths.Backups, "config-20261216.json"), "{ broken");
        File.WriteAllText(home.Paths.SharedConfig, "{ \"theme\": ");

        var store = new SettingsStore(home.Paths, new FixedTime(Morning));
        var report = store.Load();

        Assert.EndsWith("config-20261215.json", report.RecoveredFrom);
        Assert.Equal(DockEdge.Left, store.Shared.Edge);
        Assert.Single(Directory.GetFiles(home.Root, "config.json.corrupt-*"));
    }

    [Fact]
    public void A_broken_v2_file_is_rebuilt_without_another_takeover()
    {
        using var home = new TempHome();
        home.With1xConfig();
        new SettingsStore(home.Paths).Load();
        File.WriteAllText(home.Paths.V2Config, "not json");

        var store = new SettingsStore(home.Paths);
        var report = store.Load();
        Assert.True(report.V2Rebuilt);
        Assert.False(report.Migrated);
        Assert.Equal(GlassKind.Color, store.V2.Glass);
    }

    [Fact]
    public void Unknown_2_x_settings_are_kept()
    {
        using var home = new TempHome();
        File.WriteAllText(home.Paths.SharedConfig, "{\"version\":3}");
        File.WriteAllText(home.Paths.V2Config, "{\"schema\":1,\"glass\":\"Acrylic\",\"fromTheFuture\":{\"a\":1}}");
        var store = new SettingsStore(home.Paths);
        store.Load();
        Assert.Equal(GlassKind.Acrylic, store.V2.Glass);
        store.V2.TourDone = true;
        store.NotifyV2Changed();
        store.Save();
        var written = JsonNode.Parse(File.ReadAllText(home.Paths.V2Config))!.AsObject();
        Assert.Equal(1, written["fromTheFuture"]!["a"]!.GetValue<int>());
        Assert.True(written["tourDone"]!.GetValue<bool>());
    }

    [Fact]
    public void Daily_backups_keep_a_week_of_each_file()
    {
        using var home = new TempHome();
        var time = new FixedTime(Morning);
        var store = new SettingsStore(home.Paths, time);
        store.Load();
        store.Shared.Theme = ThemePreference.Light;
        store.Save();
        for (int day = 0; day < 10; day++)
        {
            store.DailyBackup();
            time.Now = time.Now.AddDays(1);
        }
        Assert.Equal(SettingsStore.DailyBackupsKept, store.DailyBackups("config-").Count());
        Assert.Equal(SettingsStore.DailyBackupsKept, store.DailyBackups("config.v2-").Count());
        Assert.EndsWith("config-20261227.json", store.DailyBackups("config-").First());
    }

    [Fact]
    public void Writing_replaces_the_file_in_one_step()
    {
        using var home = new TempHome();
        var store = new SettingsStore(home.Paths);
        store.Load();
        store.Save();
        Assert.Empty(Directory.GetFiles(home.Root, "*.tmp"));
    }
}
