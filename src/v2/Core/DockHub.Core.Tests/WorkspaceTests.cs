using System.Text.Json;
using System.Text.Json.Nodes;
using DockHub.Core.Settings;

namespace DockHub.Core.Tests;

public class WorkspaceTests
{
    private static JsonArray Items(params string[] ids) => new([.. ids.Select(id => (JsonNode)new JsonObject { ["id"] = id, ["kind"] = "App" })]);

    private static string[] Ids(JsonArray a) => [.. a.Select(n => n!["id"]!.GetValue<string>())];

    [Fact]
    public void Switching_keeps_each_dock_apart()
    {
        var v2 = new V2Settings { StartPinned = ["mail"] };
        var work = Workspaces.Create(v2, "Work", "Home")!;
        Assert.Equal(["Home", "Work"], v2.Workspaces.Select(w => w.Name));
        string home = v2.ActiveWorkspace!;

        // A new workspace starts as a copy of the dock.
        var dock = Workspaces.Switch(v2, work.Id, Items("a", "b"))!;
        Assert.Equal(["a", "b"], Ids(dock));
        Assert.Equal(work.Id, v2.ActiveWorkspace);

        dock.RemoveAt(0);
        v2.StartPinned = ["code"];
        var back = Workspaces.Switch(v2, home, dock)!;
        Assert.Equal(["a", "b"], Ids(back));
        Assert.Equal(["mail"], v2.StartPinned);

        var again = Workspaces.Switch(v2, work.Id, back)!;
        Assert.Equal(["b"], Ids(again));
        Assert.Equal(["code"], v2.StartPinned);
        // The one in use keeps nothing twice.
        Assert.Null(v2.Workspaces.Single(w => w.Id == work.Id).Items);
        Assert.Null(Workspaces.Switch(v2, work.Id, again));
        Assert.Null(Workspaces.Switch(v2, "nope", again));
    }

    [Fact]
    public void Desktops_bind_to_one_workspace_and_removing_ends_cleanly()
    {
        var v2 = new V2Settings();
        var a = Workspaces.Create(v2, "A", "Main")!;
        var b = Workspaces.Create(v2, "B", "unused")!;
        Assert.Equal(3, v2.Workspaces.Count);
        Workspaces.Bind(v2, a.Id, "{D1}");
        Workspaces.Bind(v2, b.Id, "{d1}");
        Assert.Null(a.DesktopId);
        Assert.Equal(b, Workspaces.ForDesktop(v2, "{D1}"));

        Assert.False(Workspaces.Remove(v2, v2.ActiveWorkspace!));
        Assert.True(Workspaces.Remove(v2, a.Id));
        Assert.True(Workspaces.Remove(v2, b.Id));
        Assert.Empty(v2.Workspaces);
        Assert.Null(v2.ActiveWorkspace);
    }

    [Fact]
    public void Nine_at_most_and_names_are_trimmed()
    {
        var v2 = new V2Settings();
        for (int i = 0; i < 12; i++) Workspaces.Create(v2, "  " + new string('w', 50) + "  ", "Main");
        Assert.Equal(Workspaces.MaxCount, v2.Workspaces.Count);
        Assert.All(v2.Workspaces.Skip(1), w => Assert.Equal(Workspaces.MaxName, w.Name.Length));
    }

    [Fact]
    public void Workspaces_survive_the_settings_file()
    {
        var v2 = new V2Settings();
        var w = Workspaces.Create(v2, "Work", "Home")!;
        Workspaces.Switch(v2, w.Id, Items("x"));
        string json = JsonSerializer.Serialize(v2, V2SettingsJson.Default.V2Settings);
        var back = JsonSerializer.Deserialize(json, V2SettingsJson.Default.V2Settings)!;
        Assert.Equal(w.Id, back.ActiveWorkspace);
        Assert.Equal(["x"], Ids(back.Workspaces[0].Items!));
    }
}
