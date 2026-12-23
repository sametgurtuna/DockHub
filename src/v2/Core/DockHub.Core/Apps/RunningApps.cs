namespace DockHub.Core.Apps;

/// <summary>An open window the taskbar would show, as the window tracker sees it.</summary>
/// <param name="AppId">The AppUserModelID the window itself names, when it differs from what its key says
/// (Edge's windows say "MSEdge"): pins of that ID match it too.</param>
public sealed record OpenWindow(nint Handle, string Key, string Title, bool Active = false, bool Flashing = false, bool Minimized = false, string? Exe = null, string? AppId = null);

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

    /// <summary>Its key, then the AppUserModelIDs its windows name.</summary>
    public IEnumerable<string> Keys => Windows.Where(w => !string.IsNullOrEmpty(w.AppId)).Select(w => AppKey.ForAumid(w.AppId!)).Prepend(Key).Distinct();

    /// <summary>The app with one of its windows only (buttons not combined); with none when that window is gone.</summary>
    public RunningApp Only(nint window) => new(Key, Order) { Windows = Windows.Where(w => w.Handle == window).ToList() };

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
    private readonly Dictionary<nint, long> _windowOrder = [];
    private long _order;

    public IReadOnlyList<RunningApp> Apps => [.. _apps.Values.OrderBy(a => a.Order)];

    public RunningApp? Find(string key) => _apps.GetValueOrDefault(key);

    /// <summary>The app's windows in the order they were first seen: their buttons don't move when another comes forward.</summary>
    public IReadOnlyList<OpenWindow> InOrder(RunningApp app) => [.. app.Windows.OrderBy(w => _windowOrder.GetValueOrDefault(w.Handle))];

    public RunningChange Update(IEnumerable<OpenWindow> windows)
    {
        var byKey = new Dictionary<string, List<OpenWindow>>();
        foreach (var window in windows)
        {
            if (!byKey.TryGetValue(window.Key, out var list)) byKey[window.Key] = list = [];
            list.Add(window);
        }
        var open = byKey.Values.SelectMany(l => l).Select(w => w.Handle).ToHashSet();
        foreach (nint gone in _windowOrder.Keys.Where(h => !open.Contains(h)).ToList()) _windowOrder.Remove(gone);
        // A list comes front to back: windows seen together for the first time get the back one (the older) first.
        foreach (nint handle in byKey.Values.SelectMany(l => l).Select(w => w.Handle).Reverse())
            if (!_windowOrder.ContainsKey(handle)) _windowOrder[handle] = ++_order;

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
    /// Matches running apps with pins, given as (item id, keys) pairs (<see cref="AppKey.AllForItem"/>). A pin inside a
    /// group passes the group's id: the group then shows as running. An app pinned twice shows as running on both
    /// pins. An app's own key wins over an ID only its windows name.
    /// </summary>
    public static RunningMatch Of(IEnumerable<(string ItemId, IReadOnlyList<string> Keys)> pins, IReadOnlyList<RunningApp> running)
    {
        var byKey = new Dictionary<string, RunningApp>();
        foreach (var app in running) byKey[app.Key] = app;
        foreach (var app in running)
            foreach (string key in app.Keys.Skip(1))
                byKey.TryAdd(key, app);

        var byItem = new Dictionary<string, RunningApp>();
        var pinned = new HashSet<RunningApp>();
        foreach (var (itemId, keys) in pins)
        {
            foreach (string key in keys)
            {
                if (!byKey.TryGetValue(key, out var app)) continue;
                pinned.Add(app);
                byItem.TryAdd(itemId, app);
                break;
            }
        }
        return new RunningMatch(byItem, [.. running.Where(a => !pinned.Contains(a)).OrderBy(a => a.Order)]);
    }
}
