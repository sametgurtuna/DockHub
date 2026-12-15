namespace CustomDock.Core;

/// <summary>
/// Whether any dock is on screen. Services that only feed the dock's visuals (CPU, network speed) skip their
/// samples while every dock is hidden (auto-hide, full-screen apps), which saves wake-ups during games and videos.
/// </summary>
public static class DockVisibility
{
    private static readonly HashSet<object> Visible = new();
    private static readonly HashSet<object> Reported = new();

    /// <summary>True while at least one dock is shown (or before any dock reported).</summary>
    public static bool IsAnyDockVisible => Visible.Count > 0 || Reported.Count == 0;

    /// <summary>A dock was shown (true) or hidden (false).</summary>
    public static event Action<object, bool>? Changed;

    /// <summary>Is this dock shown? Anything that never reported (a desktop widget window, a preview) counts as shown.</summary>
    public static bool IsShown(object dock) => !Reported.Contains(dock) || Visible.Contains(dock);

    public static void Report(object dock, bool shown)
    {
        bool was = IsShown(dock);
        Reported.Add(dock);
        if (shown) Visible.Add(dock);
        else Visible.Remove(dock);
        if (was != shown) Changed?.Invoke(dock, shown);
    }
}
