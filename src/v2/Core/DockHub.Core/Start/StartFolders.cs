namespace DockHub.Core.Start;

/// <summary>A folder among the Start menu's pinned apps: its name and its apps, by id, in order.</summary>
public sealed class StartFolder
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Apps { get; set; } = [];
}

/// <summary>
/// Folders of pinned apps. A folder sits in the pinned list as "folder:&lt;id&gt;" where it was made; an app moved into
/// one leaves the pinned list, and taken out it goes back after the folder. An emptied folder goes away.
/// </summary>
public static class StartFolders
{
    public const string Prefix = "folder:";

    public static bool IsFolder(string pinned) => pinned.StartsWith(Prefix, StringComparison.Ordinal);

    public static StartFolder? Find(IEnumerable<StartFolder> folders, string pinned) =>
        IsFolder(pinned) ? folders.FirstOrDefault(f => f.Id == pinned[Prefix.Length..]) : null;

    /// <summary>A new folder in the app's place, with the app in it; its name is "baseName", or "baseName 2" when taken.</summary>
    public static StartFolder Create(List<string> pinned, List<StartFolder> folders, string appId, string baseName)
    {
        int n = 1;
        while (folders.Any(f => f.Id == n.ToString())) n++;
        string name = baseName;
        for (int i = 2; folders.Any(f => string.Equals(f.Name, name, StringComparison.CurrentCultureIgnoreCase)); i++) name = $"{baseName} {i}";
        int at = pinned.IndexOf(appId);
        RemoveEverywhere(pinned, folders, appId);
        var folder = new StartFolder { Id = n.ToString(), Name = name, Apps = [appId] };
        folders.Add(folder);
        pinned.Insert(at < 0 ? pinned.Count : Math.Min(at, pinned.Count), Prefix + folder.Id);
        return folder;
    }

    public static void MoveTo(List<string> pinned, List<StartFolder> folders, string appId, StartFolder folder)
    {
        if (folder.Apps.Contains(appId)) return;
        RemoveEverywhere(pinned, folders, appId);
        folder.Apps.Add(appId);
    }

    /// <summary>Out of its folder, back among the pinned apps right after the folder.</summary>
    public static void TakeOut(List<string> pinned, List<StartFolder> folders, string appId)
    {
        var folder = folders.FirstOrDefault(f => f.Apps.Contains(appId));
        if (folder is null) return;
        folder.Apps.Remove(appId);
        int at = pinned.IndexOf(Prefix + folder.Id);
        pinned.Insert(at < 0 ? pinned.Count : at + 1, appId);
        DropEmpty(pinned, folders);
    }

    /// <summary>Unpinned altogether: out of the pinned list and of any folder.</summary>
    public static void Unpin(List<string> pinned, List<StartFolder> folders, string appId)
    {
        pinned.Remove(appId);
        RemoveEverywhere(pinned, folders, appId);
    }

    public static bool IsPinned(IEnumerable<string> pinned, IEnumerable<StartFolder> folders, string appId) =>
        pinned.Contains(appId) || folders.Any(f => f.Apps.Contains(appId));

    private static void RemoveEverywhere(List<string> pinned, List<StartFolder> folders, string appId)
    {
        pinned.Remove(appId);
        foreach (var f in folders) f.Apps.Remove(appId);
        DropEmpty(pinned, folders);
    }

    private static void DropEmpty(List<string> pinned, List<StartFolder> folders)
    {
        foreach (var empty in folders.Where(f => f.Apps.Count == 0).ToList())
        {
            folders.Remove(empty);
            pinned.Remove(Prefix + empty.Id);
        }
    }
}
