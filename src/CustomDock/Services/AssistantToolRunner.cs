using System.Globalization;
using System.IO;
using CustomDock.Core;
using CustomDock.Dock;
using CustomDock.Settings;
using CustomDock.Shell;
using ManagedShell.ShellFolders;

namespace CustomDock.Services;

/// <summary>
/// Runs the assistant's tools on Windows. Changes go through the same code as automations (with their undo), so the
/// assistant can do nothing a rule couldn't, plus pinning apps and adding reminders.
/// </summary>
public sealed class AssistantToolRunner
{
    public static AssistantToolRunner Instance { get; } = new();

    private static AppConfig Config => AppServices.Config;

    private List<AppEntry>? _apps;
    private DateTime _appsAt;

    public IReadOnlyList<string> Supported { get; } = new[]
    {
        AssistantTools.SetDockPosition, AssistantTools.SetAutoHide, AssistantTools.SetDarkMode, AssistantTools.SetVolume,
        AssistantTools.SetMute, AssistantTools.Focus, AssistantTools.OpenApp, AssistantTools.PinApp, AssistantTools.UnpinApp,
        AssistantTools.OpenScene, AssistantTools.SwitchProfile, AssistantTools.AddReminder, AssistantTools.ListReminders,
    };

    public static string ItemName(DockItem item)
        => !string.IsNullOrWhiteSpace(item.Name) ? item.Name! : Path.GetFileNameWithoutExtension(item.Path ?? "");

    private static IEnumerable<DockItem> PinnedApps => Config.Items.Where(i => i.Kind == DockItemKind.App && i.Path is not null);

    public string SystemPrompt() => AssistantLogic.SystemPrompt(DateTime.Now, L.Code, "Windows",
        Config.Profiles.Select(p => p.Name), SceneService.All.Select(s => s.Name), PinnedApps.Select(ItemName));

    /// <summary>The Start menu's apps (as the app picker lists them), read again after ten minutes.</summary>
    private List<AppEntry> Apps()
    {
        if (_apps is not null && DateTime.Now - _appsAt < TimeSpan.FromMinutes(10)) return _apps;
        var list = new List<AppEntry>();
        try
        {
            using var folder = new ShellFolder("shell:AppsFolder", IntPtr.Zero, false, false);
            foreach (var file in folder.Files.ToList())
                if (!string.IsNullOrWhiteSpace(file.DisplayName) && !string.IsNullOrWhiteSpace(file.FileName))
                    list.Add(new AppEntry(file.DisplayName, file.FileName));
        }
        catch (Exception ex)
        {
            Log.Warn($"Assistant: couldn't list the apps: {ex.Message}");
        }
        _apps = list
            .GroupBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => g.FirstOrDefault(e => !e.DockPath.StartsWith(AppKeys.AppsFolderPrefix, StringComparison.OrdinalIgnoreCase)) ?? g.First())
            .ToList();
        _appsAt = DateTime.Now;
        return _apps;
    }

    private AppEntry? FindApp(string? name)
    {
        var apps = Apps();
        return AssistantTools.BestMatch(apps.Select(a => a.Name), name) is { } match
            ? apps.First(a => a.Name.Equals(match, StringComparison.CurrentCultureIgnoreCase))
            : null;
    }

    private static (string, bool, Action?) Ok(string text, Action? undo = null) => (text, false, undo);

    private static (string, bool, Action?) Fail(string text) => (text, true, null);

    /// <summary>Runs one call; returns what to tell the model, whether it failed, and how to undo it.</summary>
    public Task<(string Result, bool Error, Action? Undo)> RunAsync(AssistantToolCall call)
    {
        try
        {
            return Task.FromResult(Run(call));
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Assistant tool {call.Name} failed");
            return Task.FromResult<(string, bool, Action?)>((ex.Message, true, null));
        }
    }

    private (string, bool, Action?) Run(AssistantToolCall call)
    {
        var args = AssistantTools.Args(call);
        switch (call.Name)
        {
            case AssistantTools.SetDockPosition:
            {
                if (AssistantTools.Edge(AssistantTools.String(args, "edge")) is not { } edge) return Fail("Unknown edge.");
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
                return Automation(AutomationKinds.Theme, number: AssistantTools.Boolean(args, "dark") == false ? 0 : 1, "Done.");
            case AssistantTools.SetVolume:
                return Automation(AutomationKinds.Volume, number: Math.Clamp(AssistantTools.Integer(args, "percent") ?? 50, 0, 100), "Volume set.");
            case AssistantTools.SetMute:
                return Automation(AutomationKinds.Mute, number: AssistantTools.Boolean(args, "on") == false ? 0 : 1, "Done.");
            case AssistantTools.Focus:
                return Automation(AutomationKinds.Focus, number: AssistantTools.Integer(args, "minutes") ?? -1, "Done.");
            case AssistantTools.OpenApp:
            {
                if (FindApp(AssistantTools.String(args, "name")) is not { } app) return Fail("No installed app by that name.");
                AppLauncher.Launch(app.DockPath);
                return Ok($"Opened {app.Name}.");
            }
            case AssistantTools.PinApp:
            {
                if (FindApp(AssistantTools.String(args, "name")) is not { } app) return Fail("No installed app by that name.");
                if (PinnedApps.Any(i => string.Equals(i.Path, app.DockPath, StringComparison.OrdinalIgnoreCase))) return Ok($"{app.Name} is already pinned.");
                var item = DockItem.App(app.DockPath, app.Name);
                AppServices.ConfigService.AddItem(item, DockItemsIndex.EndOfApps());
                string id = item.Id;
                return Ok($"Pinned {app.Name}.", () => AppServices.ConfigService.RemoveItem(id));
            }
            case AssistantTools.UnpinApp:
            {
                var pinned = PinnedApps.ToList();
                if (AssistantTools.BestMatch(pinned.Select(ItemName), AssistantTools.String(args, "name")) is not { } match)
                    return Fail("No pinned app by that name.");
                var item = pinned.First(i => ItemName(i) == match);
                int index = Config.Items.IndexOf(item);
                AppServices.ConfigService.RemoveItem(item.Id);
                return Ok($"Removed {match} from the dock.", () => AppServices.ConfigService.AddItem(item, Math.Min(index, Config.Items.Count)));
            }
            case AssistantTools.OpenScene:
            {
                var scenes = SceneService.All;
                if (AssistantTools.BestMatch(scenes.Select(s => s.Name), AssistantTools.String(args, "name")) is not { } match)
                    return Fail("No scene by that name.");
                SceneService.Open(scenes.First(s => s.Name == match));
                return Ok($"Opening the scene {match}.");
            }
            case AssistantTools.SwitchProfile:
            {
                var profiles = Config.Profiles;
                if (AssistantTools.BestMatch(profiles.Select(p => p.Name), AssistantTools.String(args, "name")) is not { } match)
                    return Fail("No profile by that name.");
                return Automation(AutomationKinds.Profile, text: profiles.First(p => p.Name == match).Id, $"Switched to {match}.");
            }
            case AssistantTools.AddReminder:
            {
                string? text = AssistantTools.String(args, "text");
                if (text is null) return Fail("The reminder needs a text.");
                if (AssistantTools.ParseTime(AssistantTools.String(args, "at")) is not { } at) return Fail("Couldn't read the time; use yyyy-MM-ddTHH:mm.");
                if (at < DateTime.Now.AddMinutes(-1)) return Fail("That time has passed.");
                var reminders = AppServices.Reminders;
                var reminder = reminders.Add(text, at);
                return Ok($"Reminder set for {at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}.", () => reminders.Remove(reminder));
            }
            case AssistantTools.ListReminders:
            {
                var upcoming = AppServices.Reminders.Items.Where(r => r.Due >= DateTime.Now).OrderBy(r => r.Due).Take(20)
                    .Select(r => $"{r.Due.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} {r.Text}").ToList();
                return Ok(upcoming.Count == 0 ? "No upcoming reminders." : string.Join("\n", upcoming));
            }
            default:
                return Fail("This tool isn't available on Windows.");
        }
    }

    private static (string, bool, Action?) Automation(string kind, int? number = null, string done = "Done.", string? text = null)
    {
        var undo = AutomationService.Run(new AutomationAction { Kind = kind, Number = number, Text = text });
        return Ok(done, undo);
    }

    private static (string, bool, Action?) Automation(string kind, string text, string done) => Automation(kind, null, done, text);
}
