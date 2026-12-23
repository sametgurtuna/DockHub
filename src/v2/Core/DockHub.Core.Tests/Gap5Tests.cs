using System.Text;
using System.Text.Json.Nodes;
using DockHub.Core.Appearance;
using DockHub.Core.Apps;
using DockHub.Core.Design;
using DockHub.Core.Settings;
using Xunit;

namespace DockHub.Core.Tests;

public class Gap5Tests
{
    private static SharedConfig Config(string json) => new((JsonObject)JsonNode.Parse(json)!);

    [Fact]
    public void Windows_keep_the_order_they_were_opened_in()
    {
        var running = new RunningApps();
        running.Update([new(1, "a", "one")]);
        running.Update([new(2, "a", "two"), new(1, "a", "one")]);
        running.Update([new(1, "a", "one", Active: true), new(2, "a", "two")]);
        var app = running.Find("a")!;
        Assert.Equal([1, 2], running.InOrder(app).Select(w => (int)w.Handle));
        Assert.Equal("two", app.Only(2).Title);
        Assert.Empty(app.Only(3).Windows);
        // A handle that comes back after closing is a new window.
        running.Update([new(2, "a", "two")]);
        running.Update([new(1, "a", "one"), new(2, "a", "two")]);
        Assert.Equal([2, 1], running.InOrder(running.Find("a")!).Select(w => (int)w.Handle));
    }

    [Fact]
    public void Known_apps_have_tasks_and_their_own_files()
    {
        Assert.Contains(JumpLists.Tasks(@"C:\Program Files\Google\Chrome\Application\chrome.exe"), t => t.Arguments == "-incognito");
        Assert.Empty(JumpLists.Tasks(@"C:\game.exe"));
        Assert.Empty(JumpLists.Tasks(null));
        Assert.True(JumpLists.Opens("winword", @"C:\a.b\Report.DOCX", folder: false));
        Assert.False(JumpLists.Opens("winword", @"C:\a.docx\file", folder: false));
        Assert.True(JumpLists.Opens("explorer", @"C:\Work", folder: true));
    }

    [Fact]
    public void Paths_are_read_from_a_jump_list_at_even_and_odd_places()
    {
        byte[] text = Encoding.Unicode.GetBytes("\0\u0001C:\\Users\\a\\Work\0x");
        Assert.Contains(@"C:\Users\a\Work", JumpLists.PathsIn(text));
        Assert.Contains(@"C:\Users\a\Work", JumpLists.PathsIn([7, .. text]));
        Assert.Empty(JumpLists.PathsIn([]));
    }

    [Fact]
    public void Code_projects_are_local_paths_and_damage_gives_none()
    {
        var paths = JumpLists.CodeProjects("""{"profileAssociations":{"workspaces":{"file:///c%3A/Users/a/My%20App":"x","vscode-remote://y":"x"}}}""");
        Assert.Equal([@"c:\Users\a\My App"], paths);
        Assert.Empty(JumpLists.CodeProjects("{"));
        Assert.Empty(JumpLists.CodeProjects("""{"profileAssociations":3}"""));
    }

    [Fact]
    public void A_theme_changes_the_look_only_and_can_be_undone()
    {
        var config = Config("""{"theme":"Light","edge":"Top","tintOpacity":0.4,"items":[{"id":"a"}]}""");
        var before = Themes.Snapshot(config);
        string original = config.Root.ToJsonString();
        var theme = ThemePackage.Parse("""{"format":1,"id":"night","name":"Night","settings":{"theme":"Dark","backdrop":"Acrylic","edge":"Left","tintOpacity":0.6},"colors":{"tint":"#101020","accent":"#6CA8FF"}}""", out _)!;
        Assert.Equal(GlassKind.Acrylic, Themes.Apply(config, theme));
        Assert.Equal(ThemePreference.Dark, config.Theme);
        Assert.Equal(DockEdge.Top, config.Edge);
        Assert.Equal("#101020", config.ThemeTint);
        Assert.Equal("Night", config.ThemeName);
        config.Lay(before);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(original), config.Root));
    }

    [Fact]
    public void A_look_saved_as_a_theme_reads_back()
    {
        var config = Config("""{"theme":"Dark","items":[]}""");
        var theme = ThemePackage.Parse(Themes.Capture(config, GlassKind.Color, " My look ", "me", "#101020", "#6CA8FF").ToJson(), out string? error);
        Assert.Null(error);
        Assert.Equal("my-look", theme!.Id);
        Assert.Equal(GlassKind.Color, Themes.Apply(Config("{}"), theme));
    }

    [Fact]
    public void A_tint_keeps_how_strongly_each_glass_covers()
    {
        var tinted = Palette.Dark.WithTint(0xFF123456);
        Assert.Equal((Palette.Dark.GlassTint & 0xFF000000) | 0x123456, tinted.GlassTint);
        Assert.Equal((Palette.Dark.Surface & 0xFF000000) | 0x123456, tinted.Surface);
        Assert.Equal(Palette.Dark, Palette.Dark.WithTint(null));
    }

    [Fact]
    public void Lay_announces_what_changed_once_everything_is_in_place()
    {
        var config = Config("""{"a":1,"b":2}""");
        var seen = new List<string>();
        config.Changed += name => seen.Add(name + (config.Root["c"] is null ? "" : "+c"));
        config.Lay(new Dictionary<string, JsonNode?> { ["a"] = 1, ["b"] = null, ["c"] = "x" });
        Assert.Equal(["b+c", "c+c"], seen);
        Assert.False(config.Root.ContainsKey("b"));
    }

    [Fact]
    public void Dock_sounds_are_short_wav_files()
    {
        foreach (var sound in Enum.GetValues<DockSound>())
        {
            byte[] wav = DockSoundSynth.Wav(sound);
            Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
            Assert.InRange(DockSoundSynth.Duration(sound), 0.02, 0.3);
        }
    }

    // ---------------------------------------------------------------- Sync

    [Fact]
    public void Sync_shares_the_look_but_no_secret_and_nothing_of_one_pc()
    {
        var shared = SyncMerge.Extract((JsonObject)JsonNode.Parse("""
            {"theme":"Dark","language":"Turkish","monitorDevice":"x","syncFolder":"y","protectedKey":"s",
             "items":[{"id":"t","display":"d2","settings":{"protectedToken":"s","source":"Todoist"}}]}
            """)!);
        string text = shared.ToJsonString();
        Assert.Contains("Dark", text);
        foreach (string kept in new[] { "Turkish", "monitorDevice", "syncFolder", "protected", "d2" }) Assert.DoesNotContain(kept, text);
    }

    [Fact]
    public void Merging_keeps_this_pcs_own_things()
    {
        var local = (JsonObject)JsonNode.Parse("""{"theme":"Dark","language":"Turkish","items":[{"id":"t","display":"d2","settings":{"protectedToken":"mine"}}]}""")!;
        var merged = SyncMerge.Merge(local, (JsonObject)JsonNode.Parse("""{"theme":"Light","language":"English","items":[{"id":"t","settings":{"protectedToken":"theirs","source":"a"}}]}""")!);
        Assert.Equal("Light", (string?)merged["theme"]);
        Assert.Equal("Turkish", (string?)merged["language"]);
        Assert.Equal("d2", (string?)merged["items"]![0]!["display"]);
        Assert.Equal("mine", (string?)merged["items"]![0]!["settings"]!["protectedToken"]);
        Assert.Equal("a", (string?)merged["items"]![0]!["settings"]!["source"]);
    }

    [Fact]
    public void The_shared_file_is_taken_only_from_another_pc_and_only_when_newer()
    {
        var at = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        var file = SyncFile.Parse(new SyncFile("pc1", "Desk", at, new JsonObject { ["theme"] = "Dark" }).ToJson())!;
        Assert.False(file.IsNewFor("pc1", null));
        Assert.True(file.IsNewFor("pc2", null));
        Assert.False(file.IsNewFor("pc2", at));
        Assert.Null(SyncFile.Parse("{"));
        var config = Config("{}");
        config.SyncAppliedAt = at;
        Assert.Equal(at, config.SyncAppliedAt);
    }
}
