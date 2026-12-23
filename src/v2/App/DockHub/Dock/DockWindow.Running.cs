using DockHub.Core.Apps;
using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;
using DockHub.Platform;
using DockHub.UI.Design;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace DockHub.Dock;

/// <summary>
/// Running apps, as in 1.x: a mark under each pinned app that has windows (a group shows one if an app inside it
/// runs), and the running apps that aren't pinned after the dock's own items, behind a separator. A click brings an
/// app forward, minimizes it when it is already in front, and goes through its windows when it has several.
/// </summary>
internal sealed partial class DockWindow
{
    private const string RunningPrefix = "running:";
    private const string RunningSeparatorId = "dockhub-running-separator";

    private readonly RunningApps _running = new();
    private readonly Dictionary<string, (string Path, string? Arguments, IReadOnlyList<string> Keys)> _pinKeys = [];
    private WindowTracker? _tracker;
    private DispatcherQueueTimer? _runningTimer;
    private RunningMatch _match = RunningMatch.Empty;

    public int RunningAppCount => _running.Apps.Count;

    /// <summary>Measurement: the first window of a running app by its file name ("notepad.exe"), or 0.</summary>
    public nint WindowOfExe(string fileName) =>
        _running.Apps.FirstOrDefault(a => a.Exe is { } exe && System.IO.Path.GetFileName(exe).Equals(fileName, StringComparison.OrdinalIgnoreCase))
            ?.Windows.FirstOrDefault()?.Handle ?? 0;

    /// <summary>Starts following the open windows. After the first frame: it isn't needed to draw the dock.</summary>
    private void StartTracking()
    {
        // Running apps are the dock's; the top bar has widgets only.
        if (IsBar) return;
        if (_tracker is not null || Hwnd == 0) return;
        _runningTimer = _ui.CreateTimer();
        _runningTimer.Interval = TimeSpan.FromMilliseconds(120);
        _runningTimer.IsRepeating = false;
        _runningTimer.Tick += (_, _) => RefreshRunning();
        try
        {
            _tracker = new WindowTracker(Hwnd, QueueRunning) { Lookups = AppResolver.Lookups };
        }
        catch (Exception e)
        {
            Log.Error("window tracker", e);
            return;
        }
        RefreshRunning();
    }

    private void StopTracking()
    {
        _runningTimer?.Stop();
        _tracker?.Dispose();
        _tracker = null;
    }

    /// <summary>Windows changed: the list is read again a moment later, once for a burst of changes.</summary>
    private void QueueRunning()
    {
        if (_runningTimer is { IsRunning: false } timer) timer.Start();
    }

    private void RefreshRunning()
    {
        if (_tracker is null) return;
        IReadOnlyList<OpenWindow> windows;
        try
        {
            windows = _tracker.Snapshot();
        }
        catch (Exception e)
        {
            Log.Error("window list", e);
            return;
        }
        // With docks on every display a window that only moved can change which dock lists its app.
        if (_running.Update(windows) == RunningChange.None && !ByDisplay) return;
        MatchRunning();
        if (!_shownRunning.SequenceEqual(RunningPlan())) SyncItems();
        else UpdateIndicators();
        RefreshPreview();
        RunningChanged?.Invoke();
    }

    /// <summary>The open apps, whether the dock shows them or not (automations and the stage manager follow them).</summary>
    public IReadOnlyList<RunningApp> RunningApps => _running.Apps;

    public event Action? RunningChanged;

    /// <summary>The taskbar's windows right now, front to back.</summary>
    public IReadOnlyList<OpenWindow> WindowsNow() => _tracker?.Snapshot() ?? Array.Empty<OpenWindow>();

    /// <summary>The running apps that get their own place on the dock.</summary>
    private IReadOnlyList<RunningApp> UnpinnedShown =>
        !Shared.ShowRunningApps ? [] : ByDisplay ? _match.Unpinned.Where(OnThisDisplay).ToArray() : _match.Unpinned;

    /// <summary>The running apps' places the dock shows now (to see whether a new window list changes them).</summary>
    private List<string> _shownRunning = [];

    /// <summary>One button per app; else one per window (1.x's "Combine app buttons").</summary>
    private bool Combined => Shared.CombineButtons == CombineButtons.Always || !Shared.ShowRunningApps;

    private const char WindowMark = '|';

    /// <summary>The app's windows this dock lists, in the order they were opened.</summary>
    private List<OpenWindow> WindowsHere(RunningApp app)
    {
        nint mine = ByDisplay ? Monitor : 0;
        return _running.InOrder(app).Where(w => mine == 0 || Displays.MonitorOf(w.Handle) == mine).ToList();
    }

    /// <summary>What decides which buttons there are: the unpinned apps, and every window when they aren't combined.</summary>
    private List<string> RunningPlan()
    {
        var plan = UnpinnedShown.Select(a => a.Key).ToList();
        if (!Combined)
            foreach (var app in _running.Apps)
                plan.AddRange(WindowsHere(app).Select(w => $"{app.Key}{WindowMark}{w.Handle}"));
        return plan;
    }

    /// <summary>1.x's rule: with docks on several displays, each lists only the apps that have a window on it.</summary>
    private bool ByDisplay => !IsBar && Shared.ShowOnAllDisplays && Shared.RunningAppsOnOwnDisplay && _host.SecondaryDocks.Count > 0;

    private bool OnThisDisplay(RunningApp app)
    {
        nint mine = Monitor;
        return app.Windows.Any(w => Displays.MonitorOf(w.Handle) == mine);
    }

    /// <summary>Matches again. Before the first window list (at start-up) there is nothing to match: no shortcut is read.</summary>
    private void MatchRunning() => _match = _running.Apps.Count == 0 ? RunningMatch.Empty : RunningMatch.Of(PinKeys(), _running.Apps);

    /// <summary>For the measurement: each running app, and the dock item it shows on.</summary>
    public IEnumerable<string> RunningSummary() => _running.Apps.Select(app =>
        $"{app.Key} ({app.Windows.Count}) on " + (_match.ByItem.FirstOrDefault(p => p.Value == app).Key ?? (UnpinnedShown.Contains(app) ? "its own place" : "nothing"))
        + (AppBadge.FromTitles(app.Windows.Select(w => w.Title)) is { Shown: true } badge ? $", badge {badge.Count ?? "dot"}" : ""));

    private IEnumerable<(string ItemId, IReadOnlyList<string> Keys)> PinKeys()
    {
        foreach (var node in Shared.Items)
        {
            if (node.Kind == DockItemKind.App && !string.IsNullOrWhiteSpace(node.Path))
                yield return (node.Id, KeysOf(node.Id, node));
            else if (node.Kind == DockItemKind.Group)
                foreach (var child in node.Children.Where(c => c.Kind == DockItemKind.App && !string.IsNullOrWhiteSpace(c.Path)))
                    yield return (node.Id, KeysOf(node.Id + "/" + child.Id, child));
        }
    }

    /// <summary>A pin's keys, worked out again only when its path changes (a shortcut is read once).</summary>
    private IReadOnlyList<string> KeysOf(string cacheId, DockItemNode node)
    {
        if (_pinKeys.TryGetValue(cacheId, out var known) && known.Path == node.Path && known.Arguments == node.Arguments) return known.Keys;
        var keys = AppKey.AllForItem(node.Path, node.Arguments, AppResolver.Lookups);
        _pinKeys[cacheId] = (node.Path!, node.Arguments, keys);
        return keys;
    }

    /// <summary>The app an item stands for, if it has windows.</summary>
    private RunningApp? RunningOf(DockItemView item) => item.Window == 0 ? AppOf(item) : AppOf(item)?.Only(item.Window);

    private RunningApp? AppOf(DockItemView item) => item.Kind switch
    {
        ItemKind.Running => item.App,
        ItemKind.App or ItemKind.Group => _match.ByItem.GetValueOrDefault(item.Id),
        _ => null,
    };

    /// <summary>Where a running app's icon comes from: its app in the Apps folder, else its executable.</summary>
    internal static string? IconPathOf(RunningApp app) =>
        app.AppId is { } id ? AppKey.AppsFolderPrefix + id : app.Exe;

    // ---------------------------------------------------------------- Indicators

    private void UpdateIndicators()
    {
        foreach (var item in _items)
        {
            var app = RunningOf(item);
            SetIndicator(item, app);
            SetBadge(item, app);
            if (item.TitleText is { } title && WindowTitle(item) is { Length: > 0 } text && title.Text != text) title.Text = text;
        }
    }

    /// <summary>A notification red, the same in both themes (1.x's).</summary>
    private const uint BadgeRed = 0xFFFF3B30;

    /// <summary>A count ("(3) Inbox") or a dot ("*draft") from the app's window titles, on the icon's far corner.</summary>
    private void SetBadge(DockItemView item, RunningApp? app)
    {
        var badge = app is null ? AppBadge.None : AppBadge.FromTitles(app.Windows.Select(w => w.Title));
        if (!badge.Shown)
        {
            if (item.Badge is not null) item.Badge.Visibility = Visibility.Collapsed;
            item.BadgeLook = null;
            return;
        }
        string look = $"{badge.Count}|{badge.Dot}|{Edge}|{Shared.Size}";
        if (look == item.BadgeLook && item.Badge is { Parent: not null })
        {
            item.Badge.Visibility = Visibility.Visible;
            return;
        }
        item.BadgeLook = look;
        if (item.Badge?.Parent is Panel old) old.Children.Remove(item.Badge);

        double icon = Metrics.Icon;
        double size = badge.Count is null ? Math.Round(icon * 0.24) : Math.Round(Math.Max(14, icon * 0.36));
        var border = new Border
        {
            MinWidth = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            Background = Brushes.Of(BadgeRed),
            BorderBrush = Brushes.Of(0xE6FFFFFF),
            BorderThickness = new Thickness(1),
            Padding = badge.Count is null ? new Thickness(0) : new Thickness(Math.Round(size / 4), 0, Math.Round(size / 4), 0),
            IsHitTestVisible = false,
        };
        if (badge.Count is { } count)
            border.Child = new TextBlock
            {
                Text = count,
                FontSize = Math.Round(size * 0.62),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Brushes.Of(0xFFFFFFFF),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextLineBounds = TextLineBounds.Tight,
            };
        double nudge = -Math.Round(size / 5);
        // On the corner away from the screen edge (and away from the running mark).
        (border.HorizontalAlignment, border.VerticalAlignment, border.Margin) = Edge switch
        {
            DockEdge.Top => (HorizontalAlignment.Right, VerticalAlignment.Bottom, new Thickness(0, 0, nudge, nudge)),
            DockEdge.Right => (HorizontalAlignment.Left, VerticalAlignment.Top, new Thickness(nudge, nudge, 0, 0)),
            _ => (HorizontalAlignment.Right, VerticalAlignment.Top, new Thickness(0, nudge, nudge, 0)),
        };
        item.Badge = border;
        // Inside the scaled part: it grows with the icon.
        item.Inner.Children.Add(border);
    }

    private void SetIndicator(DockItemView item, RunningApp? app)
    {
        var style = Shared.RunningIndicator;
        if (app is null || style == RunningIndicatorStyle.Off || app.Windows.Count == 0)
        {
            if (item.Indicator is not null) item.Indicator.Visibility = Visibility.Collapsed;
            item.IndicatorLook = null;
            return;
        }

        uint color = app.Flashing ? _palette.Warn : app.Active ? _palette.Accent : _palette.TextDim;
        int dots = Math.Min(app.Windows.Count, 3);
        string look = $"{style}|{Edge}|{Shared.Size}|{color:X8}|{(style == RunningIndicatorStyle.Dots ? dots : app.Active ? 1 : 0)}";
        if (look == item.IndicatorLook && item.Indicator is not null)
        {
            item.Indicator.Visibility = Visibility.Visible;
            return;
        }
        item.IndicatorLook = look;
        if (item.Indicator is not null) item.Container.Children.Remove(item.Indicator);

        var m = Metrics;
        double thick = Math.Max(3, Math.Round(m.Icon / 16));
        // In the middle of the room between the icon and the bar's outer side.
        double offset = Math.Max(thick + 1, Math.Round(m.Pad / 2 + thick / 2));
        var brush = Brushes.Of(color);
        FrameworkElement mark;
        if (style == RunningIndicatorStyle.Dots)
        {
            var panel = new StackPanel { Orientation = Vertical ? Orientation.Vertical : Orientation.Horizontal, Spacing = thick };
            for (int i = 0; i < dots; i++) panel.Children.Add(new Ellipse { Width = thick + 1, Height = thick + 1, Fill = brush });
            mark = panel;
        }
        else
        {
            double length = Math.Round(m.Icon * (app.Active ? 0.42 : 0.26));
            mark = new Border
            {
                Width = Vertical ? thick : length,
                Height = Vertical ? length : thick,
                CornerRadius = new CornerRadius(thick / 2),
                Background = brush,
            };
        }
        (mark.HorizontalAlignment, mark.VerticalAlignment, mark.Margin) = Edge switch
        {
            DockEdge.Top => (HorizontalAlignment.Center, VerticalAlignment.Top, new Thickness(0, -offset, 0, 0)),
            DockEdge.Left => (HorizontalAlignment.Left, VerticalAlignment.Center, new Thickness(-offset, 0, 0, 0)),
            DockEdge.Right => (HorizontalAlignment.Right, VerticalAlignment.Center, new Thickness(0, 0, -offset, 0)),
            _ => (HorizontalAlignment.Center, VerticalAlignment.Bottom, new Thickness(0, 0, 0, -offset)),
        };
        item.Indicator = mark;
        item.Container.Children.Add(mark);
    }

    // ---------------------------------------------------------------- Acting

    /// <summary>A click on a running app: forward, or minimized when in front, or the next of its windows.</summary>
    private void PressRunning(DockItemView item, RunningApp app)
    {
        var windows = app.Windows;
        if (windows.Count == 0) return;
        var active = windows.FirstOrDefault(w => w.Active);
        if (active is null) WindowTracker.Activate(windows[0].Handle); // the one used last (Windows keeps them topmost first)
        else if (windows.Count == 1) WindowTracker.Minimize(active.Handle);
        else WindowTracker.Activate(windows[^1].Handle); // the one used longest ago: clicking again goes through them all
        if (active is null) Hop(item, 1);
        QueueRunning();
    }

    /// <summary>The app's part of the menu: its windows, its tasks and recent files, then what can be done to it.</summary>
    private void AddAppMenu(MenuFlyout menu, DockItemView item, IReadOnlyList<AppMenus.Recent> recent)
    {
        if (item.Kind is not (ItemKind.App or ItemKind.Running)) return;
        var all = AppOf(item);
        // A window's own button is that window: no list of the app's windows.
        if (item.Window == 0 && all is { Windows.Count: > 1 })
        {
            foreach (var window in all.Windows.Take(12))
            {
                nint handle = window.Handle;
                string title = string.IsNullOrWhiteSpace(window.Title) ? NameOf(all) : window.Title;
                menu.Items.Add(Item(title.Length > 50 ? title[..49] + "…" : title, () => WindowTracker.Activate(handle)));
            }
            menu.Items.Add(new MenuFlyoutSeparator());
        }

        string? exe = ExeOf(item);
        var tasks = JumpLists.Tasks(exe);
        foreach (var task in tasks) menu.Items.Add(Item(Strings.L(task.Title), () => ShellLaunch.Start(task.Target, task.Arguments)));
        if (tasks.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var file in recent)
        {
            var entry = Item(file.Name, () => ShellLaunch.Start(file.Path));
            ToolTipService.SetToolTip(entry, file.Path);
            menu.Items.Add(entry);
        }
        if (recent.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());

        string? path = item.Node?.Path ?? (all is null ? null : IconPathOf(all));
        if (path is not null) menu.Items.Add(Item(Strings.L(all is null ? "Open" : "New window"), () =>
        {
            if (ShellLaunch.Start(path, item.Node?.Arguments)) Hop(item, 1);
        }));
        if (exe is not null)
        {
            menu.Items.Add(Item(Strings.L("Run as administrator"), () => ShellLaunch.StartAsAdmin(exe)));
            menu.Items.Add(Item(Strings.L("Open file location"), () => ShellLaunch.Start("explorer.exe", $"/select,\"{exe}\"")));
        }
        if (item.Kind == ItemKind.Running && item.Node is null && path is not null)
            menu.Items.Add(Item(Strings.PinToDock, () => Shared.AddItem(DockItemNode.App(path, NameOf(all!)))));
        if (all is { Windows.Count: > 0 })
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            var windows = all.Windows.Select(w => w.Handle).ToList();
            var own = item.Window != 0 ? windows.Where(w => w == item.Window).ToList() : windows;
            void Close(List<nint> handles)
            {
                foreach (nint handle in handles) WindowTracker.Close(handle);
            }
            menu.Items.Add(Item(own.Count == 1 ? Strings.CloseWindow : Strings.CloseWindows(own.Count), () => Close(own)));
            if (own.Count < windows.Count) menu.Items.Add(Item(Strings.CloseWindows(windows.Count), () => Close(windows)));
            menu.Items.Add(Item(Strings.L("End process"), () => _ = AppMenus.EndAsync(own)));
        }
        menu.Items.Add(new MenuFlyoutSeparator());
    }

    /// <summary>The executable behind a pin or a running app; null for a Store app or a folder.</summary>
    private string? ExeOf(DockItemView item)
    {
        string? path = item.Node?.Path is { } own && own.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? AppResolver.ReadShortcut(own)?.Target : item.Node?.Path;
        if (path is null || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) path = AppOf(item) is { AppId: null, Exe: { } running } ? running : null;
        if (path is null) return null;
        path = Environment.ExpandEnvironmentVariables(path);
        return File.Exists(path) ? path : null;
    }
}
