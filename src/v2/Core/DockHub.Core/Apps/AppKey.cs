using System.Text.RegularExpressions;

namespace DockHub.Core.Apps;

/// <summary>
/// The "application key" that matches open windows with pinned items, as 1.x makes it: desktop apps by their .exe
/// (version independent), packaged, UWP and web apps (Chrome and Edge PWAs) by their AppUserModelID. Pure string work
/// on Windows paths, so it runs and is tested anywhere; what needs Windows (reading a shortcut, asking the package
/// manager) comes in through <see cref="AppLookups"/>.
/// </summary>
public static partial class AppKey
{
    public const string AppsFolderPrefix = @"shell:AppsFolder\";

    /// <summary>The key of a window, from its process's executable and the window's AppUserModelID.</summary>
    public static string ForWindow(string? exe, string? aumid, bool packagedWindow, nint handle, AppLookups? lookups = null)
    {
        if (!string.IsNullOrEmpty(aumid) && (packagedWindow || IsWebApp(aumid)))
            return ForAumid(aumid);
        if (!string.IsNullOrEmpty(exe))
        {
            if (AppPaths.ParseMsix(exe) is not null) return Packaged(exe, aumid, lookups);
            return "exe:" + AppPaths.NormalizeExe(exe, null, lookups);
        }
        return "hwnd:" + handle;
    }

    /// <summary>The key of a pinned item's path (and arguments). An item no window can match gets a path key.</summary>
    public static string ForItem(string? path, string? arguments, AppLookups? lookups = null)
    {
        path ??= "";
        if (path.StartsWith(AppsFolderPrefix, StringComparison.OrdinalIgnoreCase))
            return ForAumid(path[AppsFolderPrefix.Length..]);

        if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && lookups?.Shortcut?.Invoke(path) is { } link)
        {
            if (!string.IsNullOrEmpty(link.AppId) && (IsWebApp(link.AppId) || string.IsNullOrEmpty(link.Target)))
                return ForAumid(link.AppId);
            if (!string.IsNullOrEmpty(link.Target) && link.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return ForExecutable(link.Target, link.Arguments, lookups);
        }

        if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return ForExecutable(path, arguments, lookups);

        return "path:" + path.ToLowerInvariant();
    }

    public static string ForAumid(string aumid) => "aumid:" + aumid.ToLowerInvariant();

    /// <summary>
    /// Every key a pin answers to: its own, and for the apps Windows 11 moved to the Store while keeping a stub in
    /// System32 (Notepad, Paint, the Snipping Tool), the packaged app's too. The stub starts the packaged app, so
    /// its windows carry the package's key; on a Windows without the Store app the stub is the app itself.
    /// </summary>
    public static IReadOnlyList<string> AllForItem(string? path, string? arguments, AppLookups? lookups = null)
    {
        string key = ForItem(path, arguments, lookups);
        if (path is not null && key.StartsWith("exe:", StringComparison.Ordinal)
            && AppPaths.Directory(path).EndsWith(@"\System32", StringComparison.OrdinalIgnoreCase)
            && InboxStubs.TryGetValue(AppPaths.FileName(path), out string? aumid))
            return [key, ForAumid(aumid)];
        return [key];
    }

    private static readonly Dictionary<string, string> InboxStubs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["notepad.exe"] = "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App",
        ["mspaint.exe"] = "Microsoft.Paint_8wekyb3d8bbwe!App",
        ["SnippingTool.exe"] = "Microsoft.ScreenSketch_8wekyb3d8bbwe!App",
        ["calc.exe"] = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App",
    };

    /// <summary>The AppUserModelID in a key, or null for an executable key.</summary>
    public static string? AppIdOf(string key) => key.StartsWith("aumid:", StringComparison.Ordinal) ? key[6..] : null;

    /// <summary>Can a window with this key be matched to a pin at all (not just a window handle or a plain file).</summary>
    public static bool IsApp(string key) => key.StartsWith("aumid:", StringComparison.Ordinal) || key.StartsWith("exe:", StringComparison.Ordinal);

    public static bool IsWebApp(string aumid) => aumid.Contains("_crx_", StringComparison.OrdinalIgnoreCase);

    private static string ForExecutable(string exe, string? arguments, AppLookups? lookups) =>
        AppPaths.ParseMsix(exe) is not null ? Packaged(exe, null, lookups) : "exe:" + AppPaths.NormalizeExe(exe, arguments, lookups);

    /// <summary>A packaged app: its AppUserModelID when known, else its version independent package path.</summary>
    private static string Packaged(string exe, string? aumid, AppLookups? lookups)
    {
        if (string.IsNullOrEmpty(aumid) && AppPaths.ParseMsix(exe) is { } msix)
            aumid = lookups?.PackageAppId?.Invoke(msix.FamilyName);
        return !string.IsNullOrEmpty(aumid) ? ForAumid(aumid) : "exe:" + AppPaths.NormalizeExe(exe, null, lookups);
    }
}

/// <summary>What a .lnk file points at.</summary>
public sealed record ShortcutTarget(string? Target, string? Arguments, string? AppId);

/// <summary>
/// The lookups that need Windows. Each may be null (or return null) when it can't answer: keys then fall back to
/// the path itself.
/// </summary>
public sealed class AppLookups
{
    /// <summary>Reads a .lnk file.</summary>
    public Func<string, ShortcutTarget?>? Shortcut { get; init; }

    /// <summary>The AppUserModelID of the only app in a package family, or null.</summary>
    public Func<string, string?>? PackageAppId { get; init; }

    /// <summary>Is this folder a Squirrel install root (an Update.exe beside app-x.y.z folders)?</summary>
    public Func<string, bool>? IsSquirrelRoot { get; init; }
}

/// <summary>
/// Executables in versioned install folders, so pins and window matching survive app updates: Squirrel apps
/// (Discord, Slack...: <c>%LocalAppData%\App\app-1.2.3\App.exe</c>) and MSIX packages
/// (<c>C:\Program Files\WindowsApps\Name_1.2.3.0_x64__publisher\...</c>).
/// </summary>
public static partial class AppPaths
{
    [GeneratedRegex(@"^(?<root>.+?)\\app-\d+(?:\.\d+){1,3}(?:-[^\\]+)?\\(?<rest>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SquirrelRx();

    [GeneratedRegex(@"^(?<prefix>.+?\\WindowsApps)\\(?<name>[^_\\]+)_(?<version>[\d.]+)_(?<arch>[^_\\]*)_(?<resource>[^_\\]*)_(?<publisher>[^_\\]+)\\(?<rest>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MsixRx();

    [GeneratedRegex(@"--processStart(?:AndWait)?\s+(?:""(?<exe>[^""]+)""|(?<exe>\S+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProcessStartRx();

    /// <summary>A Squirrel install's root and the path inside its version folder, or null.</summary>
    public static (string Root, string RelativePath)? ParseSquirrel(string path)
    {
        var match = SquirrelRx().Match(path);
        return match.Success ? (match.Groups["root"].Value, match.Groups["rest"].Value) : null;
    }

    /// <summary>A package's family name (Name_PublisherId) and the path inside the package, or null.</summary>
    public static (string FamilyName, string RelativePath)? ParseMsix(string path)
    {
        var match = MsixRx().Match(path);
        return match.Success ? ($"{match.Groups["name"].Value}_{match.Groups["publisher"].Value}", match.Groups["rest"].Value) : null;
    }

    /// <summary>The executable in Squirrel's <c>Update.exe --processStart App.exe</c> arguments, or null.</summary>
    public static string? ParseProcessStart(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments)) return null;
        var match = ProcessStartRx().Match(arguments);
        return match.Success ? match.Groups["exe"].Value : null;
    }

    public static bool IsSquirrelUpdater(string path) => FileName(path).Equals("Update.exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// An executable's version independent identity, lower case: Squirrel apps become <c>root\app-*\exe</c> whether
    /// the path points into a version folder, at the root stub or at Update.exe; MSIX apps become
    /// <c>msix:family\relative</c>.
    /// </summary>
    public static string NormalizeExe(string exe, string? arguments = null, AppLookups? lookups = null)
    {
        if (ParseSquirrel(exe) is { } squirrel)
            return $@"{squirrel.Root}\app-*\{squirrel.RelativePath}".ToLowerInvariant();
        if (ParseMsix(exe) is { } msix)
            return $@"msix:{msix.FamilyName}\{msix.RelativePath}".ToLowerInvariant();

        string directory = Directory(exe);
        if (directory.Length > 0)
        {
            if (IsSquirrelUpdater(exe) && ParseProcessStart(arguments) is { } started)
                return $@"{directory}\app-*\{started}".ToLowerInvariant();
            // A root stub (%LocalAppData%\Discord\Discord.exe) that starts the newest version folder.
            if (!IsSquirrelUpdater(exe) && lookups?.IsSquirrelRoot?.Invoke(directory) == true)
                return $@"{directory}\app-*\{FileName(exe)}".ToLowerInvariant();
        }
        return exe.ToLowerInvariant();
    }

    /// <summary>The folder of a Windows path ("" when there is none), whatever OS this runs on.</summary>
    public static string Directory(string path)
    {
        int slash = path.LastIndexOfAny(['\\', '/']);
        return slash > 0 ? path[..slash] : "";
    }

    public static string FileName(string path)
    {
        int slash = path.LastIndexOfAny(['\\', '/']);
        return slash >= 0 ? path[(slash + 1)..] : path;
    }

    public static string FileNameWithoutExtension(string path)
    {
        string name = FileName(path);
        int dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }
}
