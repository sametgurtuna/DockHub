using System.IO;
using System.Reflection;
using System.Text.Json;
using CustomDock.Core;

namespace CustomDock.Tests;

public class ThemeStoreTests
{
    [Fact]
    public void ThemeProperties_AreAppConfigSettings()
    {
        foreach (var name in ThemePackage.Properties)
            Assert.True(typeof(AppConfig).GetProperty(name)?.CanWrite == true, name);
    }

    [Fact]
    public void StoreThemes_SettingsHaveValidValues()
    {
        string folder = Path.Combine(TestEnvironment.RepositoryRoot, "themes");
        foreach (var entry in ThemeIndexEntry.Parse(File.ReadAllText(Path.Combine(folder, "index.json"))))
        {
            var theme = ThemePackage.Parse(File.ReadAllText(Path.Combine(folder, entry.File)), out _)!;
            foreach (var (key, value) in theme.Settings)
            {
                var property = typeof(AppConfig).GetProperty(key, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)!;
                var ex = Record.Exception(() => value!.Deserialize(property.PropertyType, JsonStore.Options));
                Assert.True(ex is null, $"{entry.File}: {key} = {value}");
            }
        }
    }
}
