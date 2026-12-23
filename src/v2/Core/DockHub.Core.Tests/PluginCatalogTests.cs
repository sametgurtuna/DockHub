using System.Text.Json.Nodes;
using DockHub.Core.Media;
using DockHub.Core.Plugins;
using DockHub.Core.WebWidgets;

namespace DockHub.Core.Tests;

public sealed class PluginCatalogTests : IDisposable
{
    private sealed class Secrets : PluginCatalog.ISecrets
    {
        public Dictionary<string, string> Values { get; } = [];
        public bool Works { get; set; } = true;
        public string? Get(string name) => Values.GetValueOrDefault(name);
        public bool Set(string name, string? value)
        {
            if (!Works) return false;
            if (value is null) Values.Remove(name);
            else Values[name] = value;
            return true;
        }
        public string? Unseal(string value) => value.StartsWith("sealed:", StringComparison.Ordinal) ? value[7..] : null;
    }

    private readonly TempFolder _dir = new();
    private readonly Secrets _secrets = new();
    private readonly PluginCatalog _catalog;

    public PluginCatalogTests()
    {
        Plugin("built", "acme.tools", "1.0.0");
        _catalog = new PluginCatalog(Path.Combine(_dir.Path, "home"), Path.Combine(_dir.Path, "built"), _secrets);
    }

    public void Dispose() => _dir.Dispose();

    private string Plugin(string parent, string id, string version)
    {
        _dir.File($"{parent}/{id}/index.js", "export {}");
        return Path.GetDirectoryName(_dir.File($"{parent}/{id}/manifest.json", $$"""
            { "id": "{{id}}", "name": "Tools", "version": "{{version}}", "commands": [ { "id": "go", "title": "Go" } ],
              "settings": [ { "key": "token", "type": "secret" }, { "key": "count", "type": "number", "default": 5 } ] }
            """))!;
    }

    [Fact]
    public void An_installed_copy_replaces_the_shipped_one_and_goes_back()
    {
        Assert.True(_catalog.Find("acme.tools")!.BuiltIn);
        var update = PluginCatalog.Read(Plugin("new", "acme.tools", "1.1.0"), out _)!;
        var stopped = new List<string>();
        _catalog.Stopped += stopped.Add;
        _catalog.Install(update);
        Assert.Equal(("1.1.0", false), (_catalog.Find("acme.tools")!.Version, _catalog.Find("acme.tools")!.BuiltIn));
        _catalog.Uninstall(_catalog.Find("acme.tools")!);
        Assert.Equal(("1.0.0", true), (_catalog.Find("acme.tools")!.Version, _catalog.Find("acme.tools")!.BuiltIn));
        Assert.Equal(new[] { "acme.tools", "acme.tools" }, stopped);
    }

    [Fact]
    public void Secrets_never_reach_a_file()
    {
        var plugin = _catalog.Find("acme.tools")!;
        _catalog.SetSetting(plugin, "token", "very-secret");
        _catalog.SetSetting(plugin, "count", 7);
        Assert.Equal("very-secret", _catalog.Settings(plugin)["token"]!.GetValue<string>());
        Assert.Equal(7, _catalog.Settings(plugin)["count"]!.GetValue<int>());
        Assert.True(_catalog.HasSecret(plugin, "token"));
        foreach (string file in Directory.EnumerateFiles(_dir.Path, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain("very-secret", File.ReadAllText(file));
        _catalog.SetSetting(plugin, "token", "");
        Assert.False(_catalog.HasSecret(plugin, "token"));
    }

    [Fact]
    public void A_secret_that_cannot_be_saved_is_an_error()
    {
        _secrets.Works = false;
        Assert.Throws<InvalidOperationException>(() => _catalog.SetSetting(_catalog.Find("acme.tools")!, "token", "x"));
    }

    [Fact]
    public void A_secret_of_1x_is_read_until_a_new_one_is_set()
    {
        var plugin = _catalog.Find("acme.tools")!;
        string file = _dir.File("home/plugins-data/acme.tools/settings.json", """{ "token": "sealed:old" }""");
        Assert.Equal("old", _catalog.Settings(plugin)["token"]!.GetValue<string>());
        _catalog.SetSetting(plugin, "token", "new");
        Assert.Equal("new", _catalog.Settings(plugin)["token"]!.GetValue<string>());
        Assert.DoesNotContain("sealed", File.ReadAllText(file));
    }

    [Fact]
    public void A_plugin_stays_off_until_it_is_turned_on()
    {
        _catalog.SetEnabled("acme.tools", false);
        Assert.Empty(_catalog.Enabled);
        var again = new PluginCatalog(Path.Combine(_dir.Path, "home"), Path.Combine(_dir.Path, "built"), _secrets);
        Assert.True(again.IsDisabled("acme.tools"));
        again.SetEnabled("acme.tools", true);
        Assert.Single(again.Enabled);
    }

    [Fact]
    public void Storage_has_a_limit()
    {
        _catalog.SetStorage("acme.tools", "a", 1);
        Assert.Equal(1, _catalog.Storage("acme.tools")["a"]!.GetValue<int>());
        Assert.Throws<InvalidOperationException>(() => _catalog.SetStorage("acme.tools", "b", new string('x', PluginCatalog.MaxStorageBytes)));
        Assert.Single(_catalog.Storage("acme.tools"));
    }
}

public class WebWidgetInstallTests
{
    [Fact]
    public void A_widget_is_installed_updated_and_uninstalled()
    {
        using var dir = new TempFolder();
        var catalog = new WebWidgetCatalog(dir.Path);
        WebWidgetManifest Make(string version)
        {
            dir.File("new/index.html", "<p>" + version);
            dir.File("new/manifest.json", $$"""{ "id": "dev.test.one", "name": "One", "version": "{{version}}" }""");
            return WebWidgetCatalog.Read(Path.Combine(dir.Path, "new"), out _)!;
        }
        catalog.Install(Make("1.0.0"));
        catalog.Install(Make("1.1.0"));
        Assert.Equal("1.1.0", Assert.Single(catalog.Installed).Version);
        Assert.NotNull(catalog.ForWidgetId("web.dev.test.one"));

        var again = new WebWidgetCatalog(dir.Path);
        again.LoadAll();
        Assert.Single(again.Installed);
        again.Uninstall(again.Installed[0]);
        Assert.Empty(again.Installed);
        // The files may still be open: the next start must not list it again.
        catalog.LoadAll();
        Assert.Empty(catalog.Installed);
    }

    [Fact]
    public void An_entry_in_a_folder_beside_the_widget_is_refused()
    {
        using var dir = new TempFolder();
        dir.File("one-more/index.html", "<p>");
        dir.File("one/manifest.json", """{ "id": "dev.test.one", "name": "One", "entry": "../one-more/index.html" }""");
        Assert.Null(WebWidgetCatalog.Read(Path.Combine(dir.Path, "one"), out var error));
        Assert.NotNull(error);
    }
}

public class ActivityBoardTests
{
    private readonly FixedTime _time = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

    private static ActivityRequest Ask(string json) => ActivityRequest.FromJson((JsonObject)JsonNode.Parse(json)!);

    [Fact]
    public void A_countdown_keeps_its_end_across_updates()
    {
        var board = new ActivityBoard(_time);
        Assert.Null(board.Apply(Ask("""{ "id": "a", "title": "Tea", "countdown": 300 }""")));
        _time.Now += TimeSpan.FromSeconds(60);
        Assert.Null(board.Apply(Ask("""{ "action": "update", "id": "a", "detail": "Green" }""")));
        Assert.Equal("4:00 \u00B7 Green", board.Current!.Detail(_time.Now));
        Assert.Equal(0.2, board.Current.Level(_time.Now)!.Value, 3);
    }

    [Fact]
    public void Activities_expire_and_have_a_limit()
    {
        var board = new ActivityBoard(_time);
        for (int i = 0; i < ActivityBoard.Max; i++) Assert.Null(board.Apply(Ask($$"""{ "id": "a{{i}}", "title": "x" }""")));
        Assert.NotNull(board.Apply(Ask("""{ "id": "more", "title": "x" }""")));
        Assert.NotNull(board.Apply(Ask("""{ "action": "update", "id": "none" }""")));
        _time.Now += ActivityRequest.DefaultLifetime;
        Assert.Null(board.Current);
        Assert.Null(board.Apply(Ask("""{ "id": "more", "title": "x" }""")));
        board.End("more");
        Assert.Null(board.Current);
    }

    [Theory]
    [InlineData("""{ "id": "bad id", "title": "x" }""")]
    [InlineData("""{ "id": "a" }""")]
    [InlineData("""{ "id": "a", "title": "x", "progress": 101 }""")]
    [InlineData("""{ "id": "a", "title": "x", "countdown": 5, "stopwatch": true }""")]
    [InlineData("""{ "id": "a", "title": "x", "buttons": [ { "label": "Go", "url": "file:///c:/x.exe" } ] }""")]
    public void What_does_not_fit_is_refused(string json) => Assert.NotNull(new ActivityBoard(_time).Apply(Ask(json)));
}
