using System.Runtime.InteropServices;
using DockHub.Core.Diagnostics;
using DockHub.Core.Notifications;
using Microsoft.Win32;

namespace DockHub.Platform;

/// <summary>
/// The notifications waiting in Windows' notification center, and whether Do Not Disturb is on, as 1.x reads them:
/// Windows' own notification list (wpndatabase.db) opened read-only through the SQLite that ships with Windows, so no
/// package identity is needed and nothing is ever changed or locked. Clearing them is Windows' notification center's job.
/// </summary>
public sealed class WindowsNotifications : IDisposable
{
    private const string SettingsKey = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    private const ulong QuietHoursProfile = 0x0D83063EA3BF1C75; // WNF_SHEL_QUIETHOURS_ACTIVE_PROFILE_CHANGED

    private FileSystemWatcher? _watcher;
    private Timer? _debounce;
    private Timer? _minute;

    public static string DatabasePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Notifications\wpndatabase.db");

    /// <summary>Raised (on a worker thread, at most every half second) when the list or Do Not Disturb may have changed.</summary>
    public event Action? Changed;

    public void Start()
    {
        if (_debounce is not null) return;
        _debounce = new Timer(_ => Changed?.Invoke());
        try
        {
            string folder = Path.GetDirectoryName(DatabasePath)!;
            if (Directory.Exists(folder))
            {
                // Windows writes the list through its WAL file: any write may mean a new or a cleared notification.
                _watcher = new FileSystemWatcher(folder, "wpndatabase.db*") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size };
                _watcher.Changed += (_, _) => _debounce?.Change(500, Timeout.Infinite);
                _watcher.EnableRaisingEvents = true;
            }
        }
        catch (Exception e)
        {
            Log.Warn("notifications not watched: " + e.Message);
        }
        // Focus sessions and automatic rules turn Do Not Disturb on without a write anywhere we can watch.
        _minute = new Timer(_ => Changed?.Invoke(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _debounce?.Dispose();
        _minute?.Dispose();
    }

    /// <summary>Do Not Disturb (or a Focus session, or notifications turned off) is on.</summary>
    public static bool DoNotDisturb()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(SettingsKey);
            if (key?.GetValue("NOC_GLOBAL_SETTING_DND") is int dnd && dnd != 0) return true;
            if (key?.GetValue("NOC_GLOBAL_SETTING_TOASTS_ENABLED") is int enabled && enabled == 0) return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
        }
        try
        {
            ulong state = QuietHoursProfile;
            uint size = sizeof(int);
            // 0 off, 1 priority only, 2 alarms only.
            if (NtQueryWnfStateData(ref state, 0, 0, out _, out int profile, ref size) == 0 && size >= sizeof(int)) return profile != 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
        }
        return false;
    }

    /// <summary>The notifications in the center, newest first (null when the list couldn't be read just now).</summary>
    public static List<NotificationItem>? Read(int max = 100)
    {
        if (!File.Exists(DatabasePath)) return [];
        nint db = 0, statement = 0;
        try
        {
            if (sqlite3_open_v2(DatabasePath, out db, OpenReadOnly, 0) != Ok) return null;
            sqlite3_busy_timeout(db, 200);
            const string sql = """
                SELECT n.Id, h.PrimaryId, n.Payload, n.ArrivalTime FROM Notification n
                LEFT JOIN NotificationHandler h ON h.RecordId = n.HandlerId
                WHERE n.Type = 'toast' AND (n.ExpiryTime = 0 OR n.ExpiryTime > ?1)
                ORDER BY n.ArrivalTime DESC LIMIT ?2
                """;
            if (sqlite3_prepare16_v2(db, sql, -1, out statement, 0) != Ok) return null;
            sqlite3_bind_int64(statement, 1, DateTime.UtcNow.ToFileTimeUtc());
            sqlite3_bind_int64(statement, 2, max);
            var items = new List<NotificationItem>();
            int step;
            while ((step = sqlite3_step(statement)) == Row)
            {
                long id = sqlite3_column_int64(statement, 0);
                string appId = Marshal.PtrToStringUni(sqlite3_column_text16(statement, 1)) ?? "";
                int length = sqlite3_column_bytes(statement, 2);
                nint blob = sqlite3_column_blob(statement, 2);
                byte[]? payload = null;
                if (blob != 0 && length > 0 && length <= 256 * 1024)
                {
                    payload = new byte[length];
                    Marshal.Copy(blob, payload, 0, length);
                }
                long arrived = sqlite3_column_int64(statement, 3);
                if (NotificationFeed.ParseToast(payload) is not { } text) continue;
                DateTime at = arrived > 0 ? DateTime.FromFileTimeUtc(arrived).ToLocalTime() : DateTime.Now;
                items.Add(new("w" + id, appId, NotificationFeed.AppName(appId), text.Title, text.Body, at));
            }
            return step == Done ? items : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return [];
        }
        catch (Exception e)
        {
            Log.Warn("notifications not read: " + e.Message);
            return null;
        }
        finally
        {
            if (statement != 0) sqlite3_finalize(statement);
            if (db != 0) sqlite3_close(db);
        }
    }

    // The SQLite that ships with Windows (no extra files).
    private const string Sqlite = "winsqlite3.dll";
    private const int Ok = 0, Row = 100, Done = 101, OpenReadOnly = 0x1;

    [DllImport(Sqlite, CallingConvention = CallingConvention.StdCall)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string filename, out nint db, int flags, nint vfs);

    [DllImport(Sqlite, CallingConvention = CallingConvention.StdCall)]
    private static extern int sqlite3_busy_timeout(nint db, int milliseconds);

    [DllImport(Sqlite, CharSet = CharSet.Unicode, CallingConvention = CallingConvention.StdCall)]
    private static extern int sqlite3_prepare16_v2(nint db, string sql, int bytes, out nint statement, nint tail);

    [DllImport(Sqlite, CallingConvention = CallingConvention.StdCall)]
    private static extern int sqlite3_bind_int64(nint statement, int index, long value);

    [DllImport(Sqlite, CallingConvention = CallingConvention.StdCall)]
    private static extern int sqlite3_step(nint statement);

    [DllImport(Sqlite, CallingConvention = CallingConvention.StdCall)]
    private static extern long sqlite3_column_int64(nint statement, int column);

    [DllImport(Sqlite, CallingConvention = CallingConvention.StdCall)]
    private static extern nint sqlite3_column_text16(nint statement, int column);

    [DllImport(Sqlite, CallingConvention = CallingConvention.StdCall)]
    private static extern nint sqlite3_column_blob(nint statement, int column);

    [DllImport(Sqlite, CallingConvention = CallingConvention.StdCall)]
    private static extern int sqlite3_column_bytes(nint statement, int column);

    [DllImport(Sqlite, CallingConvention = CallingConvention.StdCall)]
    private static extern int sqlite3_finalize(nint statement);

    [DllImport(Sqlite, CallingConvention = CallingConvention.StdCall)]
    private static extern int sqlite3_close(nint db);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryWnfStateData(ref ulong stateName, nint typeId, nint explicitScope, out uint changeStamp, out int buffer, ref uint bufferSize);
}
