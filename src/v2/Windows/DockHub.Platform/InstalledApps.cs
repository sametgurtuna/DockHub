using System.Runtime.InteropServices;
using DockHub.Core.Diagnostics;
using DockHub.Core.Start;

namespace DockHub.Platform;

/// <summary>
/// Every app Windows' own Start menu lists, from the shell's Applications folder (shell:AppsFolder): desktop programs
/// and Store apps alike, with the names Windows shows. Each opens through "shell:AppsFolder\" and its parsing name.
/// Read on a background STA thread, as the shell wants.
/// </summary>
public static class InstalledApps
{
    private static readonly string[] Skipped = [".url", ".chm", ".txt", ".pdf", ".htm", ".html", ".rtf", ".ini", ".log"];
    private static readonly string[] SkippedWords = ["uninstall", "kaldır", "readme", "release notes", "documentation", "website", "help"];

    public static Task<IReadOnlyList<StartApp>> ListAsync()
    {
        var done = new TaskCompletionSource<IReadOnlyList<StartApp>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.TrySetResult(List()); }
            catch (Exception e)
            {
                Log.Warn("installed apps: " + e.Message.Split('\n')[0].Trim());
                done.TrySetResult(Array.Empty<StartApp>());
            }
        }) { IsBackground = true, Name = "DockHub.Apps" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private static IReadOnlyList<StartApp> List()
    {
        var found = new Dictionary<string, StartApp>(StringComparer.OrdinalIgnoreCase);
        var folderId = new Guid("1e87508d-89c2-42f0-8a7e-645a0f50ca58");
        var itemId = typeof(IShellItem).GUID;
        if (SHGetKnownFolderItem(ref folderId, 0, 0, ref itemId, out var folder) != 0 || folder is null) return Array.Empty<StartApp>();
        var bhid = new Guid("94f60519-2850-4924-aa5a-d15e84868039");
        var enumId = typeof(IEnumShellItems).GUID;
        if (folder.BindToHandler(0, ref bhid, ref enumId, out object o) != 0 || o is not IEnumShellItems items) return Array.Empty<StartApp>();
        while (items.Next(1, out var item, out uint fetched) == 0 && fetched == 1 && item is not null)
        {
            try
            {
                string? name = Name(item, 0);
                string? parsing = Name(item, unchecked((int)0x80018001));
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(parsing)) continue;
                if (!Keep(name, parsing)) continue;
                string launch = Core.Apps.AppKey.AppsFolderPrefix + parsing;
                found.TryAdd(name + "\n" + parsing, new StartApp(name, launch, StartCategories.Of(name, parsing)));
            }
            finally
            {
                Marshal.ReleaseComObject(item);
            }
        }
        Marshal.ReleaseComObject(items);
        Marshal.ReleaseComObject(folder);
        return found.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    /// <summary>Apps only: no uninstallers, read-me files, help or web links (Windows' list has them).</summary>
    public static bool Keep(string name, string parsing)
    {
        if (parsing.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return false;
        foreach (string ending in Skipped)
            if (parsing.EndsWith(ending, StringComparison.OrdinalIgnoreCase)) return false;
        string lower = name.ToLowerInvariant();
        foreach (string word in SkippedWords)
            if (lower.Contains(word, StringComparison.Ordinal)) return false;
        return true;
    }

    private static string? Name(IShellItem item, int sigdn)
    {
        if (item.GetDisplayName(sigdn, out nint text) != 0 || text == 0) return null;
        try { return Marshal.PtrToStringUni(text); }
        finally { Marshal.FreeCoTaskMem(text); }
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(nint bindContext, ref Guid handler, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object result);
        [PreserveSig] int GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(int sigdn, out nint name);
        [PreserveSig] int GetAttributes(uint mask, out uint attributes);
        [PreserveSig] int Compare(IShellItem other, uint hint, out int order);
    }

    [ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig] int Next(uint count, out IShellItem item, out uint fetched);
        [PreserveSig] int Skip(uint count);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone(out IEnumShellItems copy);
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderItem(ref Guid folderId, uint flags, nint token, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);
}

/// <summary>Windows' power and session actions, for the Start menu.</summary>
public static class SessionActions
{
    public static void Lock() => LockWorkStation();

    public static void Sleep() => SetSuspendState(false, false, false);

    /// <summary>Through Windows' own shutdown.exe, which asks apps to close as the Start menu does.</summary>
    public static void Restart() => ShellLaunch.Start("shutdown.exe", "/r /t 0");

    public static void ShutDown() => ShellLaunch.Start("shutdown.exe", "/s /t 0");

    public static void SignOut() => ShellLaunch.Start("shutdown.exe", "/l");

    /// <summary>The signed-in user's display name, or the account name.</summary>
    public static string UserName
    {
        get
        {
            try
            {
                uint size = 256;
                var buffer = new char[size];
                // NameDisplay = 3
                if (GetUserNameExW(3, buffer, ref size) && size > 0) return new string(buffer, 0, (int)size);
            }
            catch (Exception)
            {
            }
            return Environment.UserName;
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    [DllImport("powrprof.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSuspendState(bool hibernate, bool force, bool disableWake);

    [DllImport("secur32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserNameExW(int format, char[] buffer, ref uint size);
}
