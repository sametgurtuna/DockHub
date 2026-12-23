using DockHub.Core.Diagnostics;
using DockHub.Core.Scenes;
using DockHub.Core.Windowing;
using DockHub.Platform;

namespace DockHub.Scenes;

/// <summary>
/// 1.x's desktop scenes: opening one starts the apps that aren't running, puts every window in its place (waiting for
/// the windows of started apps) and leaves, minimizes or closes the other windows. Saving makes one of the desktop now.
/// </summary>
internal sealed class SceneRunner(AppHost host)
{
    /// <summary>Programs that hold windows of other apps and can't be started on their own.</summary>
    private static readonly string[] Hosts = ["ApplicationFrameHost.exe", "explorer.exe"];

    private bool _opening;

    private readonly record struct AppWindow(nint Handle, string? Path);

    private List<AppWindow> Windows() =>
        host.Dock.WindowsNow().Where(w => w.Title.Length > 0 && WindowPlacer.IsMovable(w.Handle)).Select(w => new AppWindow(w.Handle, w.Exe)).ToList();

    private static bool IsHost(string? path) => path is not null && Hosts.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);

    public void Open(string id)
    {
        if (host.Shared.Scenes.FirstOrDefault(s => s.Id == id) is { } scene) _ = OpenAsync(scene);
    }

    /// <summary>What it did, in a line (the log and the measurement).</summary>
    public async Task<string> OpenAsync(Scene scene)
    {
        if (_opening) return "busy";
        _opening = true;
        try
        {
            if (scene.Widgets is { } widgets && SceneMath.ApplyWidgets(widgets, host.Shared.Items)) host.Shared.NotifyItemsChanged();
            var windows = Windows();
            int[] assigned = SceneMath.Assign(scene.Apps, windows.Select(w => w.Path).ToList());
            var used = new HashSet<nint>();
            var placed = new List<nint>();
            var pending = new List<SceneApp>();
            for (int i = 0; i < scene.Apps.Count; i++)
            {
                var app = scene.Apps[i];
                if (assigned[i] >= 0)
                {
                    nint hwnd = windows[assigned[i]].Handle;
                    used.Add(hwnd);
                    placed.Add(hwnd);
                    Place(hwnd, app);
                }
                else if ((!IsHost(app.Path) || app.Arguments is not null) && ShellLaunch.Start(app.Path, app.Arguments)) pending.Add(app);
            }
            if (scene.Others != SceneOthers.Leave)
                foreach (var window in windows)
                {
                    if (used.Contains(window.Handle) || scene.Apps.Any(a => SceneMath.SamePath(a.Path, window.Path))) continue;
                    if (scene.Others == SceneOthers.Minimize) WindowTracker.Minimize(window.Handle);
                    else WindowTracker.Close(window.Handle);
                }

            // Windows of the apps just started: each takes the first new window of its program.
            var deadline = DateTime.UtcNow + SceneMath.LaunchWait;
            var late = new List<(nint, SceneApp)>();
            while (pending.Count > 0 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(400);
                foreach (var window in Windows())
                {
                    if (used.Contains(window.Handle) || pending.FirstOrDefault(a => SceneMath.SamePath(a.Path, window.Path)) is not { } app) continue;
                    pending.Remove(app);
                    used.Add(window.Handle);
                    placed.Add(window.Handle);
                    late.Add((window.Handle, app));
                    Place(window.Handle, app);
                }
            }
            // Apps often move a new window back to their own last place once it shows: placed once more.
            if (late.Count > 0)
            {
                await Task.Delay(1200);
                foreach (var (hwnd, app) in late) Place(hwnd, app);
            }
            // The scene's first app ends up in front.
            for (int i = placed.Count - 1; i >= 0; i--) WindowTracker.Activate(placed[i]);
            string done = $"scene {scene.Name}: {placed.Count} placed, {late.Count} started"
                + (pending.Count > 0 ? ", no window from " + string.Join(", ", pending.Select(a => Path.GetFileName(a.Path))) : "");
            Log.Info(done);
            return done;
        }
        catch (Exception e)
        {
            Log.Error("scene " + scene.Name, e);
            return "failed: " + e.Message;
        }
        finally
        {
            _opening = false;
        }
    }

    private static DisplayInfo DisplayFor(string? device)
    {
        if (device is not null && Displays.Find(device) is { } found) return found;
        var all = Displays.All();
        return all.FirstOrDefault(d => d.Primary) is { Monitor: not 0 } main ? main : all[0];
    }

    private static void Place(nint hwnd, SceneApp app)
    {
        var display = DisplayFor(app.Display);
        var area = display.WorkArea;
        var work = ScreenBox.FromEdges(area.Left, area.Top, area.Right, area.Bottom);
        if (SceneMath.Resolve(app, work) is { } box)
        {
            WindowPlacer.Place(hwnd, box);
            return;
        }
        // Maximized: onto its display first.
        if (WindowPlacer.IsMaximized(hwnd) && Displays.MonitorOf(hwnd) == display.Monitor) return;
        WindowPlacer.Place(hwnd, WindowLayout.Target(SnapAction.Center, work));
        WindowPlacer.Maximize(hwnd);
    }

    /// <summary>A scene of the open windows: their programs, displays and places, the front one first.</summary>
    public Scene Capture(string name)
    {
        var scene = new Scene { Name = name, Widgets = SceneMath.CaptureWidgets(host.Shared.Items) };
        if (scene.Widgets.Count == 0) scene.Widgets = null;
        var displays = Displays.All();
        foreach (var window in Windows())
        {
            if (string.IsNullOrEmpty(window.Path) || IsHost(window.Path) || WindowPlacer.IsMinimized(window.Handle)) continue;
            nint monitor = Displays.MonitorOf(window.Handle);
            var app = new SceneApp { Path = window.Path, Display = displays.Where(d => d.Monitor == monitor).Select(d => d.Device).FirstOrDefault() };
            SceneMath.Capture(app, WindowPlacer.VisibleFrame(window.Handle), WindowPlacer.WorkAreaOf(window.Handle), WindowPlacer.IsMaximized(window.Handle));
            scene.Apps.Add(app);
        }
        return scene;
    }
}
