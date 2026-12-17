namespace DockHub.Core.Apps;

/// <summary>An open window the taskbar would show, as the window tracker sees it.</summary>
public sealed record OpenWindow(nint Handle, string Key, string Title, bool Active = false, bool Flashing = false, bool Minimized = false, string? Exe = null);

/// <summary>The open windows of one application.</summary>
public sealed class RunningApp(string key, long order)
{
    public string Key { get; } = key;

    /// <summary>When the app was first seen: unpinned apps are shown in this order.</summary>
    public long Order { get; } = order;

    public IReadOnlyList<OpenWindow> Windows { get; internal set; } = [];

    public bool Active => Windows.Any(w => w.Active);

    public bool Flashing => Windows.Any(w => w.Flashing);

    /// <summary>The window a click brings forward: the active one, else the first.</summary>
    public OpenWindow? Primary => Windows.FirstOrDefault(w => w.Active) ?? Windows.FirstOrDefault();

    public string? Exe => Windows.Select(w => w.Exe).FirstOrDefault(e => !string.IsNullOrEmpty(e));

    public string? AppId => AppKey.AppIdOf(Key);

    /// <summary>What the dock shows for it: the executable's name, else the first window's title.</summary>
    public string Title => Exe is { } exe && AppId is null ? AppPaths.FileNameWithoutExtension(exe) : Primary?.Title ?? "";
}

/// <summary>How the running apps changed in an update.</summary>
public enum RunningChange { None, Windows, Apps }

/// <summary>
/// Open windows grouped into applications. Updated with the full list of windows whenever the tracker sees a change;
/// apps keep the order in which they were first seen.
/// </summary>
public sealed class RunningApps
{
    private readonly Dictionary<string, RunningApp> _apps = [];
    private long _order;

    public IReadOnlyList<RunningApp> Apps => [.. _apps.Values.OrderBy(a => a.Order)];

    public RunningApp? Find(string key) => _apps.GetValueOrDefault(key);

    public RunningChange Update(IEnumerable<OpenWindow> windows)
    {
        var byKey = new Dictionary<string, List<OpenWindow>>();
        foreach (var window in windows)
        {
            if (!byKey.TryGetValue(window.Key, out var list)) byKey[window.Key] = list = [];
            list.Add(window);
        }

        var change = RunningChange.None;
        foreach (string key in _apps.Keys.Where(k => !byKey.ContainsKey(k)).ToList())
        {
            _apps.Remove(key);
            change = RunningChange.Apps;
        }
        foreach (var (key, list) in byKey)
        {
            if (!_apps.TryGetValue(key, out var app))
            {
                _apps[key] = app = new RunningApp(key, ++_order);
                change = RunningChange.Apps;
            }
            if (!app.Windows.SequenceEqual(list))
            {
                app.Windows = list;
                if (change == RunningChange.None) change = RunningChange.Windows;
            }
        }
        return change;
    }
}

/// <summary>Which pinned items are running, and which running apps have no pin.</summary>
public sealed record RunningMatch(IReadOnlyDictionary<string, RunningApp> ByItem, IReadOnlyList<RunningApp> Unpinned)
{
    public static readonly RunningMatch Empty = new(new Dictionary<string, RunningApp>(), []);

    /// <summary>
    /// Matches running apps with pins, given as (item id, key) pairs. A pin inside a group passes the group's id: the
    /// group then shows as running. Every app matches at most one item (the first), and only app keys match.
    /// </summary>
    public static RunningMatch Of(IEnumerable<(string ItemId, string Key)> pins, IReadOnlyList<RunningApp> running)
    {
        var byKey = running.ToDictionary(a => a.Key);
        var byItem = new Dictionary<string, RunningApp>();
        var pinned = new HashSet<string>();
        foreach (var (itemId, key) in pins)
        {
            if (!byKey.TryGetValue(key, out var app)) continue;
            pinned.Add(key);
            byItem.TryAdd(itemId, app);
        }
        return new RunningMatch(byItem, [.. running.Where(a => !pinned.Contains(a.Key)).OrderBy(a => a.Order)]);
    }
}
