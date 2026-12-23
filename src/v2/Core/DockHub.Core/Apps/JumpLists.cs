using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DockHub.Core.Apps;

/// <summary>A task in an app's menu: what starts, with which arguments.</summary>
public sealed record JumpTask(string Title, string Target, string? Arguments = null, bool Admin = false);

/// <summary>
/// The tasks and recent files 1.x offered in an app's menu: known browsers, editors, terminals and Explorer have
/// tasks; recent files are the ones in Windows' recent list the app opens.
/// </summary>
public static class JumpLists
{
    /// <summary>The titles are English texts, looked up in the language tables.</summary>
    public static IReadOnlyList<JumpTask> Tasks(string? exe)
    {
        if (string.IsNullOrWhiteSpace(exe)) return [];
        switch (AppName(exe))
        {
            case "msedge":
                return [new("New window", exe, "--new-window"), new("New InPrivate window", exe, "-inprivate")];
            case "chrome" or "brave" or "opera" or "vivaldi":
                return [new("New window", exe, "--new-window"), new("New incognito window", exe, "-incognito")];
            case "firefox":
                return [new("New window", exe, "-new-window"), new("New private window", exe, "-private-window")];
            case "code" or "code - insiders":
                return [new("New empty window", exe, "-n")];
            case "explorer":
                return
                [
                    new("Downloads", "explorer.exe", "shell:Downloads"), new("Documents", "explorer.exe", "shell:Personal"),
                    new("Desktop", "explorer.exe", "shell:Desktop"), new("Pictures", "explorer.exe", "shell:My Pictures"),
                ];
            default:
                return [];
        }
    }

    public static string AppName(string exe) => AppPaths.FileNameWithoutExtension(exe).ToLowerInvariant();

    /// <summary>Whether a recent file (or folder) is one the app opens.</summary>
    public static bool Opens(string app, string target, bool folder)
    {
        int dot = target.LastIndexOf('.');
        string ext = !folder && dot > target.LastIndexOfAny(['\\', '/']) ? target[dot..].ToLowerInvariant() : "";
        return app switch
        {
            "explorer" => folder,
            "code" or "code - insiders" => folder || ext is ".cs" or ".js" or ".ts" or ".json" or ".html" or ".css" or ".py" or ".cpp" or ".h"
                or ".md" or ".xml" or ".xaml" or ".sql" or ".vue" or ".jsx" or ".tsx",
            "notepad" or "notepad++" => ext is ".txt" or ".log" or ".ini" or ".cfg" or ".md" or ".json" or ".xml" or ".yaml" or ".yml",
            "vlc" or "wmplayer" or "potplayer" => ext is ".mp4" or ".mkv" or ".avi" or ".mp3" or ".flac" or ".wav" or ".mov" or ".m4a" or ".aac" or ".wmv",
            "chrome" or "msedge" or "firefox" or "brave" or "opera" => ext is ".pdf" or ".html" or ".htm" or ".svg",
            "winword" => ext is ".docx" or ".doc" or ".dotx" or ".rtf" or ".pdf",
            "excel" => ext is ".xlsx" or ".xls" or ".csv" or ".xlsm",
            "powerpnt" => ext is ".pptx" or ".ppt" or ".ppsx",
            "acrobat" or "foxitreader" or "sumatrapdf" => ext is ".pdf",
            "photoshop" or "gimp" => ext is ".psd" or ".png" or ".jpg" or ".jpeg" or ".tiff" or ".webp",
            "mspaint" => ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif",
            _ => false,
        };
    }

    /// <summary>The paths in one of Explorer's jump list files (UTF-16 text inside a compound file), in its order.</summary>
    public static IReadOnlyList<string> PathsIn(byte[] jumpList)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths = new List<string>();
        if (jumpList.Length < 8) return paths;
        // A path may start at an even or an odd byte.
        foreach (int start in new[] { 0, 1 })
            foreach (Match match in Regex.Matches(Encoding.Unicode.GetString(jumpList, start, Math.Max(0, (jumpList.Length - start) & ~1)), @"[A-Za-z]:\\[^\x00-\x1F""<>|*?]{0,260}"))
                if (match.Value.Trim() is { Length: > 3 } path && seen.Add(path)) paths.Add(path);
        return paths;
    }

    /// <summary>The folders and workspaces VS Code remembers (its storage.json), as local paths.</summary>
    public static IReadOnlyList<string> CodeProjects(string storage)
    {
        var paths = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(storage);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("profileAssociations", out var profiles)
                || profiles.ValueKind != JsonValueKind.Object || !profiles.TryGetProperty("workspaces", out var workspaces)
                || workspaces.ValueKind != JsonValueKind.Object) return paths;
            foreach (var entry in workspaces.EnumerateObject())
                if (entry.Name.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
                    paths.Add(Uri.UnescapeDataString(entry.Name["file:///".Length..]).Replace('/', '\\'));
        }
        catch (JsonException)
        {
        }
        return paths;
    }
}
