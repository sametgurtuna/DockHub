using System.Text.Json;
using System.Text.Json.Nodes;

namespace CustomDock.Core;

/// <summary>
/// Dock profiles (e.g. "Work", "Gaming", "Laptop"): each keeps its own items and look. Switching is one undoable
/// step. Automations (<see cref="AutomationRule"/>) switch profiles by themselves.
/// </summary>
public sealed class ProfileService
{
    private readonly ConfigService _service;

    public ProfileService(ConfigService service) => _service = service;

    private AppConfig Config => _service.Config;

    public IReadOnlyList<DockProfile> Profiles => Config.Profiles;

    public DockProfile? Active => Config.Profiles.FirstOrDefault(p => p.Id == Config.ActiveProfileId);

    public event Action? Changed;

    /// <summary>Switches by an automation (no undo step of its own). False if the profile is gone or already active.</summary>
    public bool SwitchAutomatically(string profileId)
    {
        if (Config.Profiles.All(p => p.Id != profileId) || profileId == Config.ActiveProfileId) return false;
        Log.Info("Automation: switching profile");
        SwitchToCore(profileId);
        return true;
    }

    /// <summary>Saves the current setup as a new profile and makes it active.</summary>
    public DockProfile SaveCurrentAs(string name)
    {
        EnsureDefaultProfile();
        StoreActive();
        var profile = new DockProfile { Name = name.Trim().Length > 0 ? name.Trim() : L.T("Profile {0}", Config.Profiles.Count + 1) };
        Config.Profiles.Add(profile);
        Config.ActiveProfileId = profile.Id;
        Save();
        return profile;
    }

    /// <summary>Switches to another profile by hand (current setup is stored in the active profile first).</summary>
    public void SwitchTo(string profileId) => SwitchToCore(profileId);

    private void SwitchToCore(string profileId)
    {
        var target = Config.Profiles.FirstOrDefault(p => p.Id == profileId);
        if (target is null || target.Id == Config.ActiveProfileId) return;

        // An edit of the dock belongs to the profile it was made in.
        Dock.DockEditMode.Exit(announce: false);
        StoreActive();

        var items = target.Items?.Deserialize<List<DockItem>>(JsonStore.Options) ?? new List<DockItem>();
        // The items first (the setter is silent): a top bar the profile turns on opens with the profile's own widgets.
        Config.Items = items;
        target.Items = null;
        if (target.Appearance is { } appearance)
        {
            ConfigHistory.RestoreAppearance(Config, appearance, missingAsDefault: true);
            // The top bar is part of a profile (layout presets and theme files leave it alone). A profile saved before
            // the bar existed has none.
            if (!appearance.ContainsKey(nameof(AppConfig.TopBar))) Config.TopBar = new TopBarSettings();
        }
        Config.ActiveProfileId = target.Id;
        Config.NotifyItemsChanged();
        Save();
        Log.Info($"Switched to profile {target.Name}");
    }

    public void SwitchToNext()
    {
        if (Config.Profiles.Count < 2) return;
        int index = Config.Profiles.FindIndex(p => p.Id == Config.ActiveProfileId);
        SwitchTo(Config.Profiles[(index + 1) % Config.Profiles.Count].Id);
    }

    public void Rename(string profileId, string name)
    {
        if (Config.Profiles.FirstOrDefault(p => p.Id == profileId) is not { } profile || name.Trim().Length == 0) return;
        profile.Name = name.Trim();
        Save();
    }

    /// <summary>Deletes an inactive profile (the active one can't be deleted).</summary>
    public void Delete(string profileId)
    {
        if (profileId == Config.ActiveProfileId) return;
        Config.Profiles.RemoveAll(p => p.Id == profileId);
        if (Config.Profiles.Count == 1 && Config.Profiles[0].Id == Config.ActiveProfileId && Config.Profiles[0].AutoDisplayCount is null)
        {
            // A single profile is the same as having none.
            Config.Profiles.Clear();
            Config.ActiveProfileId = null;
        }
        Save();
    }

    /// <summary>The first profile is the setup the user already had.</summary>
    private void EnsureDefaultProfile()
    {
        if (Config.Profiles.Count > 0 && Active is not null) return;
        var initial = new DockProfile { Name = L.T("Default") };
        Config.Profiles.Insert(0, initial);
        Config.ActiveProfileId = initial.Id;
    }

    /// <summary>Copies the live items and appearance into the active profile.</summary>
    private void StoreActive()
    {
        if (Active is not { } active) return;
        active.Items = JsonSerializer.SerializeToNode(Config.Items, JsonStore.Options) as JsonArray;
        active.Appearance = ConfigHistory.CaptureAppearance(Config);
        active.Appearance[nameof(AppConfig.TopBar)] = JsonSerializer.SerializeToNode(Config.TopBar, JsonStore.Options);
    }

    private void Save()
    {
        // The active profile doesn't keep a copy of the live items.
        if (Active is { } active) active.Items = null;
        _service.ScheduleSave();
        Changed?.Invoke();
    }
}
