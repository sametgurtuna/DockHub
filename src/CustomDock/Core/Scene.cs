using System.Text.Json.Serialization;

namespace CustomDock.Core;

/// <summary>What a scene does with the windows that aren't part of it.</summary>
public enum SceneOthers
{
    Leave,
    Minimize,
    Close,
}

/// <summary>Where an app of a scene goes on its display.</summary>
public enum ScenePlace
{
    /// <summary>The place it had when the scene was saved (<see cref="SceneApp.X"/>... as shares of the work area).</summary>
    Saved,
    Maximized,
    LeftHalf,
    RightHalf,
    LeftThird,
    MiddleThird,
    RightThird,
    LeftTwoThirds,
    RightTwoThirds,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
    Center,
}

/// <summary>One app of a scene: what to start and where its window goes.</summary>
public sealed class SceneApp
{
    public string Path { get; set; } = "";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Arguments { get; set; }

    /// <summary>The display by device name; a missing or unplugged one means the primary display.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Display { get; set; }

    public ScenePlace Place { get; set; } = ScenePlace.Saved;

    /// <summary>For <see cref="ScenePlace.Saved"/>: the frame as shares (0 to 1) of the display's work area.</summary>
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 0.5;
    public double Height { get; set; } = 1;
}

/// <summary>A desktop opened at once: apps started if needed and their windows put in place.</summary>
public sealed class Scene
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    public string Name { get; set; } = "";

    public List<SceneApp> Apps { get; set; } = new();

    public SceneOthers Others { get; set; } = SceneOthers.Leave;

    /// <summary>The shortcut that opens the scene, as <see cref="HotkeyGesture"/> text; null for none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Hotkey { get; set; }
}

/// <summary>Scene arithmetic: places to rectangles and back, and which open window belongs to which app.</summary>
public static class SceneMath
{
    /// <summary>The longest a scene waits for the window of an app it started.</summary>
    public static readonly TimeSpan LaunchWait = TimeSpan.FromSeconds(20);

    /// <summary>The visible frame for an app on a work area (null for maximized: the window is maximized instead).</summary>
    public static Box? Resolve(SceneApp app, Box work)
    {
        int third = work.Width / 3;
        switch (app.Place)
        {
            case ScenePlace.Maximized: return null;
            case ScenePlace.LeftHalf: return WindowLayout.Target(SnapAction.Left, work);
            case ScenePlace.RightHalf: return WindowLayout.Target(SnapAction.Right, work);
            case ScenePlace.LeftThird: return WindowLayout.Zones(ZoneLayout.Thirds, work)[0];
            case ScenePlace.MiddleThird: return WindowLayout.Zones(ZoneLayout.Thirds, work)[1];
            case ScenePlace.RightThird: return WindowLayout.Zones(ZoneLayout.Thirds, work)[2];
            case ScenePlace.LeftTwoThirds: return new Box(work.X, work.Y, work.Width - third, work.Height);
            case ScenePlace.RightTwoThirds: return new Box(work.X + third, work.Y, work.Width - third, work.Height);
            case ScenePlace.TopLeft: return WindowLayout.Target(SnapAction.TopLeft, work);
            case ScenePlace.TopRight: return WindowLayout.Target(SnapAction.TopRight, work);
            case ScenePlace.BottomLeft: return WindowLayout.Target(SnapAction.BottomLeft, work);
            case ScenePlace.BottomRight: return WindowLayout.Target(SnapAction.BottomRight, work);
            case ScenePlace.Center: return WindowLayout.Target(SnapAction.Center, work);
        }

        double w = Math.Clamp(app.Width, 0.05, 1), h = Math.Clamp(app.Height, 0.05, 1);
        double x = Math.Clamp(app.X, 0, 1 - w), y = Math.Clamp(app.Y, 0, 1 - h);
        return new Box(work.X + (int)Math.Round(x * work.Width), work.Y + (int)Math.Round(y * work.Height),
            (int)Math.Round(w * work.Width), (int)Math.Round(h * work.Height));
    }

    /// <summary>Records a window's frame as a saved place: a named place when it is one, shares otherwise.</summary>
    public static void Capture(SceneApp app, Box frame, Box work, bool maximized)
    {
        if (maximized)
        {
            app.Place = ScenePlace.Maximized;
            return;
        }
        foreach (var place in Enum.GetValues<ScenePlace>())
        {
            if (place is ScenePlace.Saved or ScenePlace.Maximized) continue;
            app.Place = place;
            if (Resolve(app, work) is { } box && box.Near(frame, 16)) return;
        }
        app.Place = ScenePlace.Saved;
        if (work.IsEmpty) return;
        app.X = Math.Round((frame.X - work.X) / (double)work.Width, 4);
        app.Y = Math.Round((frame.Y - work.Y) / (double)work.Height, 4);
        app.Width = Math.Round(frame.Width / (double)work.Width, 4);
        app.Height = Math.Round(frame.Height / (double)work.Height, 4);
    }

    /// <summary>The same program: the same file, whatever the letter case or slashes.</summary>
    public static bool SamePath(string? a, string? b) =>
        !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) &&
        string.Equals(a.Replace('/', '\\').Trim(), b.Replace('/', '\\').Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gives each app the first open window of its program not taken by an earlier app (two apps of the same program
    /// take two of its windows). The result has one entry per app: the window's index, or -1 when it must be started.
    /// </summary>
    public static int[] Assign(IReadOnlyList<SceneApp> apps, IReadOnlyList<string?> windowPaths)
    {
        var taken = new bool[windowPaths.Count];
        var result = new int[apps.Count];
        for (int i = 0; i < apps.Count; i++)
        {
            result[i] = -1;
            for (int w = 0; w < windowPaths.Count; w++)
            {
                if (taken[w] || !SamePath(apps[i].Path, windowPaths[w])) continue;
                taken[w] = true;
                result[i] = w;
                break;
            }
        }
        return result;
    }

    /// <summary>The scenes whose name matches what was typed in the launcher (all of them for "scene" or "sahne").</summary>
    public static IEnumerable<Scene> Find(IEnumerable<Scene> scenes, string query)
    {
        query = query.Trim();
        foreach (var keyword in new[] { "scene", "sahne", "szene", "escena" })
        {
            if (!query.StartsWith(keyword, StringComparison.OrdinalIgnoreCase)) continue;
            query = query[keyword.Length..].TrimStart(' ', ':');
            break;
        }
        foreach (var scene in scenes)
            if (query.Length == 0 || scene.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                yield return scene;
    }
}
