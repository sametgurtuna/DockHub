using System.Runtime.InteropServices;
using CustomDock.Core;
using CustomDock.Native;
using CustomDock.Shell;
using static CustomDock.Native.NativeMethods;

namespace CustomDock.Services;

/// <summary>
/// Desktop scenes: opening one starts the apps that aren't running, puts every window in its place (waiting up to
/// <see cref="SceneMath.LaunchWait"/> for windows of started apps) and leaves, minimizes or closes the windows that
/// aren't part of it. Saving the current desktop makes a scene of the open windows.
/// </summary>
public static class SceneService
{
    private const int SW_MINIMIZE = 6;
    private const int SW_MAXIMIZE = 3;
    private const uint WM_CLOSE = 0x0010;

    /// <summary>Programs that hold windows of other apps and can't be started on their own.</summary>
    private static readonly string[] Hosts = { "ApplicationFrameHost.exe", "explorer.exe" };

    private static bool s_opening;

    public static IReadOnlyList<Scene> All => AppServices.Config.Scenes ?? (IReadOnlyList<Scene>)Array.Empty<Scene>();

    public static Scene? Find(string id) => All.FirstOrDefault(s => s.Id == id);

    /// <summary>Registers the shortcut of every scene that has one.</summary>
    public static void RegisterShortcuts()
    {
        if (((App)System.Windows.Application.Current).Hotkeys is not { } hotkeys) return;
        var extra = new List<(string, HotkeyGesture, Action)>();
        foreach (var scene in All)
        {
            if (HotkeyGesture.Parse(scene.Hotkey) is not { } gesture) continue;
            string id = scene.Id;
            extra.Add(($"scene {scene.Name}", gesture, () => { if (Find(id) is { } s) Open(s); }));
        }
        hotkeys.SetExtra("scenes", extra);
    }

    /// <summary>An open app window: its handle and program.</summary>
    private readonly record struct AppWindow(IntPtr Handle, string? Path);

    /// <summary>The app windows on the desktop, front to back.</summary>
    private static List<AppWindow> AppWindows()
    {
        var list = new List<AppWindow>();
        EnumWindows((hwnd, _) =>
        {
            if (!WindowManager.IsMovable(hwnd) || GetWindowTextLength(hwnd) == 0 || IsCloaked(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            list.Add(new AppWindow(hwnd, GetProcessPath(pid)));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static bool IsHost(string? path) =>
        path is not null && Hosts.Any(h => string.Equals(System.IO.Path.GetFileName(path), h, StringComparison.OrdinalIgnoreCase));

    // ------------------------------------------------------------------ Open

    public static async void Open(Scene scene)
    {
        if (s_opening) return;
        s_opening = true;
        try
        {
            Log.Info($"Opening scene {scene.Name} ({scene.Apps.Count} apps)");
            if (scene.Widgets is { } widgets && SceneMath.ApplyWidgets(widgets, AppServices.Config.Items))
            {
                AppServices.ConfigService.ScheduleSave();
                AppServices.Config.NotifyItemsChanged();
            }
            var windows = AppWindows();
            var assigned = SceneMath.Assign(scene.Apps, windows.Select(w => w.Path).ToList());
            var used = new HashSet<IntPtr>();
            var placed = new List<IntPtr>();
            var pending = new List<SceneApp>();

            for (int i = 0; i < scene.Apps.Count; i++)
            {
                var app = scene.Apps[i];
                if (assigned[i] >= 0)
                {
                    var hwnd = windows[assigned[i]].Handle;
                    used.Add(hwnd);
                    Place(hwnd, app);
                    placed.Add(hwnd);
                }
                else if (!IsHost(app.Path) || app.Arguments is not null)
                {
                    AppLauncher.Launch(app.Path, app.Arguments, newInstance: true);
                    pending.Add(app);
                }
            }

            if (scene.Others != SceneOthers.Leave)
            {
                foreach (var window in windows)
                {
                    if (used.Contains(window.Handle) || scene.Apps.Any(a => SceneMath.SamePath(a.Path, window.Path))) continue;
                    if (scene.Others == SceneOthers.Minimize) ShowWindow(window.Handle, SW_MINIMIZE);
                    else PostMessage(window.Handle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                }
            }

            // Windows of the apps just started: each takes the first new window of its program.
            var deadline = DateTime.UtcNow + SceneMath.LaunchWait;
            var late = new List<(IntPtr, SceneApp)>();
            while (pending.Count > 0 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(400);
                foreach (var window in AppWindows())
                {
                    if (used.Contains(window.Handle)) continue;
                    var app = pending.FirstOrDefault(a => SceneMath.SamePath(a.Path, window.Path));
                    if (app is null) continue;
                    pending.Remove(app);
                    used.Add(window.Handle);
                    Place(window.Handle, app);
                    placed.Add(window.Handle);
                    late.Add((window.Handle, app));
                }
            }
            if (pending.Count > 0) Log.Warn($"Scene {scene.Name}: no window from {string.Join(", ", pending.Select(a => System.IO.Path.GetFileName(a.Path)))}");

            // Apps often move their new window back to their own last place once it shows: place them once more.
            if (late.Count > 0)
            {
                await Task.Delay(1200);
                foreach (var (hwnd, app) in late) Place(hwnd, app);
            }

            // The scene's first app ends up in front.
            for (int i = placed.Count - 1; i >= 0; i--) SetForegroundWindow(placed[i]);
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Scene {scene.Name} failed");
        }
        finally
        {
            s_opening = false;
        }
    }

    private static void Place(IntPtr hwnd, SceneApp app)
    {
        var monitor = MonitorHelper.GetPreferred(app.Display);
        var work = Box.FromEdges(monitor.WorkArea.Left, monitor.WorkArea.Top, monitor.WorkArea.Right, monitor.WorkArea.Bottom);
        if (SceneMath.Resolve(app, work) is { } box)
        {
            WindowManager.Place(hwnd, box);
            return;
        }
        // Maximized: first onto its display, then maximized there.
        if (IsZoomed(hwnd) && MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) == monitor.Handle) return;
        WindowManager.Place(hwnd, WindowLayout.Target(SnapAction.Center, work));
        ShowWindow(hwnd, SW_MAXIMIZE);
    }

    // ------------------------------------------------------------------ Save

    /// <summary>A scene of the open windows: their programs, displays and places, front window first.</summary>
    public static Scene Capture(string name)
    {
        var scene = new Scene { Name = name, Widgets = SceneMath.CaptureWidgets(AppServices.Config.Items) };
        if (scene.Widgets.Count == 0) scene.Widgets = null;
        foreach (var window in AppWindows())
        {
            if (string.IsNullOrEmpty(window.Path) || IsHost(window.Path) || IsIconic(window.Handle)) continue;
            var (work, _, device) = WindowManager.MonitorOf(MonitorFromWindow(window.Handle, MONITOR_DEFAULTTONEAREST));
            var app = new SceneApp { Path = window.Path, Display = device.Length > 0 ? device : null };
            SceneMath.Capture(app, WindowManager.VisibleFrame(window.Handle), work, IsZoomed(window.Handle));
            scene.Apps.Add(app);
        }
        return scene;
    }

    /// <summary>Saves a scene (replacing the one with the same id).</summary>
    public static void Save(Scene scene)
    {
        var list = All.Where(s => s.Id != scene.Id).ToList();
        int index = All.ToList().FindIndex(s => s.Id == scene.Id);
        list.Insert(index < 0 ? list.Count : index, scene);
        AppServices.Config.Scenes = list;
    }

    public static void Delete(string id) => AppServices.Config.Scenes = All.Where(s => s.Id != id).ToList();

    private static bool IsCloaked(IntPtr hwnd) =>
        DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}
