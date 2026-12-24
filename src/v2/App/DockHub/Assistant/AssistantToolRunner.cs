using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Assistant;
using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;
using DockHub.Core.Start;
using DockHub.Platform;

namespace DockHub.Assistant;

/// <summary>
/// Runs the assistant's tools in 2.0: the same names and schemas as 1.x and the Mac (AssistantTools). Each change
/// returns how to undo it. A profile is a workspace here. Reminders belong to the Reminders widget, which rings them:
/// without one those tools are left out of the request, so the model doesn't offer them.
/// </summary>
internal sealed class AssistantToolRunner(AppHost host)
{
    public IEnumerable<string> Supported => host.WidgetOf("reminders") is null ? Always : Always.Concat(new[] { AssistantTools.AddReminder, AssistantTools.ListReminders });

    private static readonly string[] Always =
    [
        AssistantTools.SetDockPosition, AssistantTools.SetAutoHide, AssistantTools.SetDarkMode, AssistantTools.SetVolume,
        AssistantTools.SetMute, AssistantTools.OpenApp, AssistantTools.PinApp, AssistantTools.UnpinApp,
        AssistantTools.Focus, AssistantTools.OpenScene, AssistantTools.SwitchProfile,
    ];

    private SharedConfig Config => host.Shared;

    private static string ItemName(DockItemNode item) =>
        !string.IsNullOrWhiteSpace(item.Name) ? item.Name! : Path.GetFileNameWithoutExtension(item.Path ?? "");

    private IEnumerable<DockItemNode> PinnedApps => Config.Items.Where(i => i.Kind == DockItemKind.App && i.Path is not null);

    public Task<string> SystemPromptAsync() => Task.FromResult(AssistantLogic.SystemPrompt(DateTime.Now, Strings.Code, "Windows",
        host.V2.Workspaces.Select(w => w.Name), Config.Scenes.Select(s => s.Name), PinnedApps.Select(ItemName)));

    private static async Task<StartApp?> FindAppAsync(string? name)
    {
        var apps = await Start.StartMenuWindow.AppsAsync();
        return AssistantTools.BestMatch(apps.Select(a => a.Name), name) is { } match
            ? apps.First(a => a.Name.Equals(match, StringComparison.CurrentCultureIgnoreCase))
            : null;
    }

    private static (string, bool, Action?) Ok(string text, Action? undo = null) => (text, false, undo);

    private static (string, bool, Action?) Fail(string text) => (text, true, null);

    /// <summary>Runs one call; returns what to tell the model, whether it failed, and how to undo it.</summary>
    public async Task<(string Result, bool Error, Action? Undo)> RunAsync(AssistantToolCall call)
    {
        try
        {
            return await RunCoreAsync(call);
        }
        catch (Exception e)
        {
            Log.Warn($"assistant tool {call.Name}: {e.Message}");
            return Fail("It failed: " + e.Message);
        }
    }

    private async Task<(string, bool, Action?)> RunCoreAsync(AssistantToolCall call)
    {
        var args = AssistantTools.Args(call);
        switch (call.Name)
        {
            case AssistantTools.SetDockPosition:
            {
                if (AssistantTools.String(args, "edge") is not { } text || !Enum.TryParse<DockEdge>(text, true, out var edge) || !Enum.IsDefined(edge))
                    return Fail("Unknown edge.");
                var before = Config.Edge;
                Config.Edge = edge;
                return Ok($"The dock is now at the {edge.ToString().ToLowerInvariant()}.", () => Config.Edge = before);
            }
            case AssistantTools.SetAutoHide:
            {
                bool on = AssistantTools.Boolean(args, "on") ?? true, before = Config.AutoHide;
                Config.AutoHide = on;
                return Ok(on ? "Auto-hide is on." : "Auto-hide is off.", () => Config.AutoHide = before);
            }
            case AssistantTools.SetDarkMode:
            {
                bool dark = AssistantTools.Boolean(args, "dark") ?? true, before = WindowsTheme.IsDark();
                var theme = Config.Theme;
                SetDark(host, dark);
                return Ok(dark ? "Dark mode is on." : "Light mode is on.", () =>
                {
                    WindowsTheme.SetDark(before);
                    Config.Theme = theme;
                });
            }
            case AssistantTools.SetVolume:
            {
                if (Volume.Level is not { } level) return Fail("There is no sound output.");
                int percent = Math.Clamp(AssistantTools.Integer(args, "percent") ?? 50, 0, 100);
                Volume.Set(percent / 100f);
                return Ok($"The volume is {percent}%.", () => Volume.Set(level));
            }
            case AssistantTools.SetMute:
            {
                if (Volume.Level is null) return Fail("There is no sound output.");
                bool on = AssistantTools.Boolean(args, "on") ?? true, before = Volume.Muted;
                Volume.SetMuted(on);
                return Ok(on ? "The sound is muted." : "The sound is on.", () => Volume.SetMuted(before));
            }
            case AssistantTools.OpenApp:
            {
                if (await FindAppAsync(AssistantTools.String(args, "name")) is not { } app) return Fail("No installed app has that name.");
                return ShellLaunch.Start(app.Launch) ? Ok($"Opened {app.Name}.") : Fail($"{app.Name} didn't start.");
            }
            case AssistantTools.PinApp:
            {
                if (await FindAppAsync(AssistantTools.String(args, "name")) is not { } app) return Fail("No installed app has that name.");
                if (PinnedApps.Any(i => string.Equals(i.Path, app.Launch, StringComparison.OrdinalIgnoreCase))) return Ok($"{app.Name} is already on the dock.");
                var node = DockItemNode.App(app.Launch, app.Name);
                Config.AddItem(node);
                string id = node.Id;
                return Ok($"Pinned {app.Name} to the dock.", () => Config.RemoveItem(id));
            }
            case AssistantTools.UnpinApp:
            {
                var pinned = PinnedApps.ToList();
                if (AssistantTools.BestMatch(pinned.Select(ItemName), AssistantTools.String(args, "name")) is not { } match)
                    return Fail("No app with that name is pinned.");
                var item = pinned.First(i => ItemName(i) == match);
                int index = Config.Items.ToList().FindIndex(i => i.Id == item.Id);
                Config.RemoveItem(item.Id);
                var restored = DockItemNode.App(item.Path!, item.Name, item.Arguments);
                return Ok($"Removed {match} from the dock.", () => Config.AddItem(restored, index >= 0 ? index : null));
            }
            case AssistantTools.Focus:
            {
                int minutes = AssistantTools.Integer(args, "minutes") ?? -1;
                if (minutes == 0)
                {
                    host.Focus.End();
                    return Ok("Focus mode ended.");
                }
                host.Focus.Begin(minutes > 0 ? TimeSpan.FromMinutes(Math.Min(minutes, 600)) : null);
                return Ok(minutes > 0 ? $"Focus mode is on for {minutes} minutes." : "Focus mode is on until turned off.", host.Focus.End);
            }
            case AssistantTools.OpenScene:
            {
                var scenes = Config.Scenes;
                if (AssistantTools.BestMatch(scenes.Select(s => s.Name), AssistantTools.String(args, "name")) is not { } name) return Fail("No scene has that name.");
                host.Scenes.Open(scenes.First(s => s.Name == name).Id);
                return Ok($"Opening the scene {name}.");
            }
            case AssistantTools.SwitchProfile:
            {
                var all = host.V2.Workspaces;
                if (AssistantTools.BestMatch(all.Select(w => w.Name), AssistantTools.String(args, "name")) is not { } name) return Fail("No workspace has that name.");
                string? before = host.V2.ActiveWorkspace;
                string id = all.First(w => w.Name == name).Id;
                if (id != before) host.Workspaces.Switch(id);
                return Ok($"Switched to {name}.", before is null || before == id ? null : () => host.Workspaces.Switch(before));
            }
            case AssistantTools.AddReminder:
            {
                if (AssistantTools.String(args, "text") is not { } text) return Fail("The reminder needs a text.");
                if (AssistantTools.ParseTime(AssistantTools.String(args, "at")) is not { } at) return Fail("Couldn't read the time; use yyyy-MM-ddTHH:mm.");
                if (at < DateTime.Now.AddMinutes(-1)) return Fail("That time has passed.");
                if (host.WidgetOf("reminders") is not { } widget) return Fail("There is no Reminders widget to keep it.");
                string id = Guid.NewGuid().ToString("N");
                host.Widgets.Press(widget, "add-at:" + id, at.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture) + "|" + text);
                return Ok($"Reminder set for {at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}.", () =>
                {
                    if (host.WidgetOf("reminders") is { } now) host.Widgets.Press(now, "remove:" + id);
                });
            }
            case AssistantTools.ListReminders:
            {
                var upcoming = Reminders().Where(r => r.Due >= DateTime.Now).OrderBy(r => r.Due).Take(20)
                    .Select(r => $"{r.Due.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} {r.Text}").ToList();
                return Ok(upcoming.Count == 0 ? "No upcoming reminders." : string.Join("\n", upcoming));
            }
            default:
                return Fail("DockHub 2.0 can't do that yet.");
        }
    }

    /// <summary>The widget's own file, only read here.</summary>
    private static List<(string Text, DateTime Due)> Reminders()
    {
        string file = Path.Combine(Program.Paths.Data, "reminders.json");
        if (!File.Exists(file) || JsonNode.Parse(File.ReadAllText(file)) is not JsonObject saved || saved["items"] is not JsonArray items) return [];
        var list = new List<(string, DateTime)>();
        foreach (var item in items.OfType<JsonObject>())
            if (AssistantTools.String(item, "text") is { } text && AssistantTools.ParseTime(AssistantTools.String(item, "due")) is { } due) list.Add((text, due));
        return list;
    }

    /// <summary>Windows and DockHub dark or light together, as the control center's switch.</summary>
    internal static void SetDark(AppHost host, bool dark)
    {
        WindowsTheme.SetDark(dark);
        if (host.Shared.Theme != ThemePreference.System) host.Shared.Theme = dark ? ThemePreference.Dark : ThemePreference.Light;
    }
}
