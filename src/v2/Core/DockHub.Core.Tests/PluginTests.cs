using System.Text.Json;
using System.Text.Json.Nodes;
using DockHub.Core.Plugins;

namespace DockHub.Core.Tests;

public class PluginRulesTests
{
    private const string Minimal = """
        { "id": "acme.tools", "name": "Tools", "version": "1.2.0", "entry": "index.js",
          "commands": [ { "id": "go", "title": "Go", "alias": "go" } ],
          "permissions": { "network": ["api.example.com", "*.acme.dev"] } }
        """;

    [Fact]
    public void A_valid_manifest_is_read()
    {
        var manifest = PluginRules.Parse(Minimal, out var error);
        Assert.Null(error);
        Assert.NotNull(manifest);
        Assert.Equal("acme.tools", manifest!.Id);
        Assert.Equal("acme-tools.plugin.dockhub", manifest.HostName);
        Assert.True(manifest.Commands[0].HasView);
    }

    [Theory]
    [InlineData("""{ "id": "Bad Id", "name": "x", "commands": [ { "id": "a", "title": "A" } ] }""")]
    [InlineData("""{ "id": "acme.x", "name": "", "commands": [ { "id": "a", "title": "A" } ] }""")]
    [InlineData("""{ "id": "acme.x", "name": "x", "commands": [] }""")]
    [InlineData("""{ "id": "acme.x", "name": "x", "entry": "../evil.js", "commands": [ { "id": "a", "title": "A" } ] }""")]
    [InlineData("""{ "id": "acme.x", "name": "x", "entry": "index.html", "commands": [ { "id": "a", "title": "A" } ] }""")]
    [InlineData("""{ "id": "acme.x", "name": "x", "commands": [ { "id": "a", "title": "A" }, { "id": "a", "title": "B" } ] }""")]
    [InlineData("""{ "id": "acme.x", "name": "x", "commands": [ { "id": "a", "title": "A", "mode": "window" } ] }""")]
    [InlineData("""{ "id": "acme.x", "name": "x", "commands": [ { "id": "a", "title": "A", "alias": "Has Space" } ] }""")]
    [InlineData("""{ "id": "acme.x", "name": "x", "commands": [ { "id": "a", "title": "A" } ], "settings": [ { "key": "k", "type": "secret", "default": "x" } ] }""")]
    [InlineData("""{ "id": "acme.x", "name": "x", "commands": [ { "id": "a", "title": "A" } ], "permissions": { "network": ["*"] } }""")]
    [InlineData("""{ "id": "acme.x", "name": "x", "commands": [ { "id": "a", "title": "A" } ], "files": ["C:/x.js"] }""")]
    [InlineData("""{ "id": "acme.x", "name": "x", "version": "one", "commands": [ { "id": "a", "title": "A" } ] }""")]
    [InlineData("not json")]
    public void Invalid_manifests_are_refused_with_a_reason(string json)
    {
        Assert.Null(PluginRules.Parse(json, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData("index.js", true)]
    [InlineData("lib/util.js", true)]
    [InlineData("../index.js", false)]
    [InlineData("lib/../../x.js", false)]
    [InlineData("/etc/passwd", false)]
    [InlineData("\\x.js", false)]
    [InlineData("C:x.js", false)]
    [InlineData("a//b.js", false)]
    [InlineData("", false)]
    public void Paths_stay_inside_the_plugin(string path, bool safe)
        => Assert.Equal(safe, PluginRules.IsSafePath(path));

    [Theory]
    [InlineData("api.example.com", true)]
    [InlineData("API.Example.com", true)]
    [InlineData("example.com", false)]
    [InlineData("evil-api.example.com", false)]
    [InlineData("acme.dev", true)]
    [InlineData("cdn.acme.dev", true)]
    [InlineData("notacme.dev", false)]
    [InlineData("acme-tools.plugin.dockhub", true)]
    public void Only_listed_hosts_are_allowed(string host, bool allowed)
    {
        var manifest = PluginRules.Parse(Minimal, out _)!;
        Assert.Equal(allowed, PluginRules.IsHostAllowed(manifest, host));
    }

    [Theory]
    [InlineData("1.2.1", "1.2.0", true)]
    [InlineData("1.10.0", "1.9.9", true)]
    [InlineData("1.2.0", "1.2.0", false)]
    [InlineData("1.1.0", "1.2.0", false)]
    [InlineData("soon", "1.0.0", false)]
    public void Newer_versions_are_found(string available, string installed, bool newer)
        => Assert.Equal(newer, PluginRules.IsNewer(available, installed));

    [Fact]
    public void Icons_are_glyph_codes_or_one_emoji()
    {
        Assert.Equal("\uE943", PluginRules.Icon("E943").Glyph);
        Assert.Equal("🎨", PluginRules.Icon("🎨").Emoji);
        Assert.Equal((null, null), PluginRules.Icon("not an icon"));
        Assert.Equal((null, null), PluginRules.Icon("0041"));
        Assert.Equal((null, null), PluginRules.Icon(null));
    }

    [Fact]
    public void A_list_view_keeps_valid_items_and_actions()
    {
        var view = PluginRules.ParseView(JsonNode.Parse("""
            { "items": [
                { "title": "One", "subtitle": "first", "accessory": "★ 3", "actions": [
                    { "type": "open", "url": "https://example.com/a" },
                    { "type": "open", "url": "javascript:alert(1)" },
                    { "type": "copy", "text": "hi", "title": "Copy it" },
                    { "type": "run", "id": "more", "value": { "n": 1 } } ] },
                { "subtitle": "no title" },
                { "title": 42 }
              ], "emptyText": "Nothing" }
            """));
        Assert.Equal(PluginViewKind.List, view.Kind);
        Assert.Equal(2, view.Items.Count);
        var actions = view.Items[0].Actions;
        Assert.Equal(new[] { "open", "copy", "run" }, actions.Select(a => a.Type));
        Assert.Equal("Copy it", actions[1].Title);
        Assert.Equal(1, actions[2].Data!["n"]!.GetValue<int>());
        Assert.Equal("★ 3", view.Items[0].Accessory);
        Assert.Equal("42", view.Items[1].Title);
    }

    [Fact]
    public void Nothing_or_close_closes_the_launcher()
    {
        Assert.Equal(PluginViewKind.Close, PluginRules.ParseView(null).Kind);
        Assert.Equal(PluginViewKind.Close, PluginRules.ParseView(JsonNode.Parse("""{ "close": true }""")).Kind);
        Assert.Equal(PluginViewKind.Problem, PluginRules.ParseView(JsonNode.Parse("[1, 2]")).Kind);
        Assert.Equal(PluginViewKind.Problem, PluginRules.ParseView(JsonNode.Parse("""{ "type": "web" }""")).Kind);
    }

    [Fact]
    public void A_form_needs_fields_and_a_submit_action()
    {
        var form = PluginRules.ParseView(JsonNode.Parse("""
            { "type": "form", "title": "New issue", "submit": "create", "fields": [
                { "id": "title", "label": "Title" },
                { "id": "body", "type": "textarea" },
                { "id": "kind", "type": "choice", "options": ["bug", "idea"], "value": "idea" },
                { "id": "kind2", "type": "choice" },
                { "id": "urgent", "type": "toggle", "value": true },
                { "id": "x", "type": "file" } ] }
            """));
        Assert.Equal(PluginViewKind.Form, form.Kind);
        Assert.Equal(new[] { "title", "body", "kind", "urgent" }, form.Fields.Select(f => f.Id));
        Assert.Equal("body", form.Fields[1].Label);
        Assert.Equal(PluginViewKind.Problem, PluginRules.ParseView(JsonNode.Parse("""{ "type": "form", "fields": [ { "id": "a" } ] }""")).Kind);
    }

    [Fact]
    public void Long_answers_are_cut()
    {
        var items = new JsonArray(Enumerable.Range(0, 500).Select(i => (JsonNode)new JsonObject { ["title"] = new string('x', 1000) }).ToArray());
        var view = PluginRules.ParseView(new JsonObject { ["items"] = items });
        Assert.Equal(PluginRules.MaxItems, view.Items.Count);
        Assert.Equal(200, view.Items[0].Title.Length);
    }
}

public class BundledPluginTests
{
    private static string PluginsDir
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "plugins", "index.json"))) dir = dir.Parent;
            return Path.Combine(dir!.FullName, "plugins");
        }
    }

    [Fact]
    public void Every_shipped_plugin_is_valid_and_listed_in_the_store()
    {
        var index = PluginIndex.Parse(File.ReadAllText(Path.Combine(PluginsDir, "index.json")));
        var folders = Directory.GetDirectories(PluginsDir);
        Assert.Equal(folders.Length, index.Plugins.Count);
        foreach (var folder in folders)
        {
            var manifest = PluginRules.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")), out var error);
            Assert.True(manifest is not null, $"{folder}: {error}");
            Assert.True(File.Exists(Path.Combine(folder, manifest!.Entry)), $"{folder}: entry missing");
            foreach (var file in manifest.Files) Assert.True(File.Exists(Path.Combine(folder, file)), $"{folder}: {file} missing");

            var entry = Assert.Single(index.Plugins, p => p.Id == manifest.Id);
            Assert.Equal(manifest.Version, entry.Version);
            Assert.Equal(manifest.Name, entry.Name);
            Assert.Equal("plugins/" + Path.GetFileName(folder), entry.Folder);
        }
    }

    [Fact]
    public void Aliases_are_unique_across_shipped_plugins()
    {
        var aliases = Directory.GetDirectories(PluginsDir)
            .Select(f => PluginRules.Parse(File.ReadAllText(Path.Combine(f, "manifest.json")), out _)!)
            .SelectMany(m => m.Commands).Select(c => c.Alias).OfType<string>().ToList();
        Assert.Equal(aliases.Count, aliases.Distinct().Count());
    }
}
