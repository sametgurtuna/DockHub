using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;
using DockHub.Platform;

namespace DockHub;

/// <summary>
/// Workspaces on the dock: switching puts the next workspace's items, Start menu and wallpaper in place (config.json's
/// items are always the one in use), and a workspace given a virtual desktop comes in by itself when Windows shows
/// that desktop. The desktops are only watched while some workspace follows one.
/// </summary>
internal sealed class WorkspaceSwitcher(AppHost host) : IDisposable
{
    private VirtualDesktops? _desktops;

    public Workspace? Active => Workspaces.Active(host.V2);

    public IReadOnlyList<Workspace> All => host.V2.Workspaces;

    public event Action? Changed;

    public Workspace? Create(string name)
    {
        Workspace? made = null;
        host.ChangeV2(v => made = Workspaces.Create(v, name, Strings.MainWorkspace));
        Changed?.Invoke();
        return made;
    }

    public bool Switch(string id)
    {
        System.Text.Json.Nodes.JsonArray? items = null;
        host.ChangeV2(v => items = Workspaces.Switch(v, id, host.Shared.ItemsArray));
        if (items is null) return false;
        host.Shared.Root["items"] = items;
        host.Shared.NotifyItemsChanged();
        host.RestartWidgets();
        var now = Active;
        if (now?.Wallpaper is { } wallpaper)
            _ = Task.Run(() =>
            {
                if (!VirtualDesktops.SetWallpaper(wallpaper)) Log.Warn("workspace wallpaper not set: " + wallpaper);
            });
        if (now is not null) host.Notch?.ShowMessage("\uE8A1", Strings.Workspace, now.Name);
        Log.Info("workspace: " + now?.Name);
        Changed?.Invoke();
        return true;
    }

    public void Rename(string id, string name)
    {
        host.ChangeV2(v =>
        {
            if (v.Workspaces.FirstOrDefault(w => w.Id == id) is { } w) w.Name = Workspaces.Clip(name);
        });
        Changed?.Invoke();
    }

    public bool Remove(string id)
    {
        bool done = false;
        host.ChangeV2(v => done = Workspaces.Remove(v, id));
        Sync();
        Changed?.Invoke();
        return done;
    }

    public void Bind(string id, string? desktopId)
    {
        host.ChangeV2(v => Workspaces.Bind(v, id, desktopId));
        Sync();
        Changed?.Invoke();
    }

    public void SetWallpaper(string id, string? path)
    {
        host.ChangeV2(v =>
        {
            if (v.Workspaces.FirstOrDefault(w => w.Id == id) is { } w) w.Wallpaper = path;
        });
        if (id == host.V2.ActiveWorkspace && path is not null) _ = Task.Run(() => VirtualDesktops.SetWallpaper(path));
        Changed?.Invoke();
    }

    /// <summary>Starts or stops following the desktops, as the workspaces need.</summary>
    public void Sync()
    {
        bool follow = host.V2.Workspaces.Any(w => w.DesktopId is not null);
        if (follow && _desktops is null)
        {
            _desktops = new VirtualDesktops();
            _desktops.Changed += () => host.Ui.TryEnqueue(Follow);
            _desktops.Start();
            Follow();
        }
        else if (!follow && _desktops is not null)
        {
            _desktops.Dispose();
            _desktops = null;
        }
    }

    private void Follow()
    {
        if (Workspaces.ForDesktop(host.V2, VirtualDesktops.Current()) is { } w && w.Id != host.V2.ActiveWorkspace) Switch(w.Id);
    }

    public void Dispose() => _desktops?.Dispose();
}
