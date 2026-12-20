using System.Text.Json.Nodes;

namespace DockHub.Core.Settings;

/// <summary>
/// Making, switching and removing workspaces. Switching keeps what the dock has into the workspace being left and puts
/// the next one's back: config.json's items always belong to the workspace in use, so 1.x (and the Mac) read the dock
/// as it stands, and turning workspaces off is just never switching again.
/// </summary>
public static class Workspaces
{
    public const int MaxCount = 9;
    public const int MaxName = 32;

    public static Workspace? Active(V2Settings v2) => v2.Workspaces.FirstOrDefault(w => w.Id == v2.ActiveWorkspace);

    /// <summary>
    /// A new workspace starting as a copy of the dock now. The first one made also names the dock as it is
    /// (<paramref name="currentName"/>) so there is a workspace to come back to. Null when there are already nine.
    /// </summary>
    public static Workspace? Create(V2Settings v2, string name, string currentName)
    {
        if (v2.Workspaces.Count >= MaxCount) return null;
        if (Active(v2) is null)
        {
            var current = new Workspace { Id = NewId(), Name = Clip(currentName) };
            v2.Workspaces.Insert(0, current);
            v2.ActiveWorkspace = current.Id;
            if (v2.Workspaces.Count >= MaxCount) return null;
        }
        var made = new Workspace { Id = NewId(), Name = Clip(name) };
        v2.Workspaces.Add(made);
        return made;
    }

    /// <summary>
    /// Leaves the workspace in use for <paramref name="targetId"/>: the dock's items (<paramref name="items"/>) and
    /// the Start menu are kept in the one left, and the items to put on the dock are returned (a copy of the dock now
    /// for a workspace never used). Null when there is nothing to switch to.
    /// </summary>
    public static JsonArray? Switch(V2Settings v2, string targetId, JsonArray items)
    {
        var target = v2.Workspaces.FirstOrDefault(w => w.Id == targetId);
        if (target is null || target.Id == v2.ActiveWorkspace) return null;
        if (Active(v2) is { } left)
        {
            left.Items = (JsonArray)items.DeepClone();
            left.StartPinned = [.. v2.StartPinned];
            left.StartWidgets = [.. v2.StartWidgets];
        }
        v2.ActiveWorkspace = target.Id;
        if (target.StartPinned is { } pinned) v2.StartPinned = [.. pinned];
        if (target.StartWidgets is { } widgets) v2.StartWidgets = [.. widgets];
        var next = (JsonArray)(target.Items ?? items).DeepClone();
        // In use now: its items live in config.json, not twice.
        target.Items = null;
        target.StartPinned = null;
        target.StartWidgets = null;
        return next;
    }

    /// <summary>The workspace that follows a virtual desktop, if any.</summary>
    public static Workspace? ForDesktop(V2Settings v2, string? desktopId)
        => desktopId is null ? null : v2.Workspaces.FirstOrDefault(w => string.Equals(w.DesktopId, desktopId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Removes a workspace that isn't in use. When one is left, workspaces end: the dock stays as it is.</summary>
    public static bool Remove(V2Settings v2, string id)
    {
        if (id == v2.ActiveWorkspace && v2.Workspaces.Count > 1) return false;
        if (v2.Workspaces.RemoveAll(w => w.Id == id) == 0) return false;
        if (v2.Workspaces.Count == 1 && v2.Workspaces[0].Id == v2.ActiveWorkspace) v2.Workspaces.Clear();
        if (v2.Workspaces.Count == 0) v2.ActiveWorkspace = null;
        return true;
    }

    /// <summary>A desktop follows one workspace at most: giving it to one takes it from another.</summary>
    public static void Bind(V2Settings v2, string id, string? desktopId)
    {
        foreach (var w in v2.Workspaces)
            if (w.Id == id) w.DesktopId = desktopId;
            else if (desktopId is not null && string.Equals(w.DesktopId, desktopId, StringComparison.OrdinalIgnoreCase)) w.DesktopId = null;
    }

    public static string Clip(string name)
    {
        name = name.Trim();
        if (name.Length == 0) name = "Workspace";
        return name.Length <= MaxName ? name : name[..MaxName];
    }

    private static string NewId() => "ws-" + Guid.NewGuid().ToString("N")[..8];
}
