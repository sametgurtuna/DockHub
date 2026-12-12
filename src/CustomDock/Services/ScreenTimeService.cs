using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Threading;
using CustomDock.Core;
using static CustomDock.Native.NativeMethods;

namespace CustomDock.Services;

/// <summary>
/// Counts the time each app is in front while you use the PC (not while it is idle or locked), and the time in focus
/// mode. Only when *Keep screen time* is on; kept in screen-time.json on this PC, never synced or sent anywhere.
/// </summary>
public sealed class ScreenTimeService
{
    private static readonly TimeSpan Step = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(3);

    private readonly DispatcherTimer _timer;
    private ScreenTimeLog? _log;
    private DateTime _last;
    private bool _dirty;
    private int _sinceSave;

    public ScreenTimeService()
    {
        _timer = new DispatcherTimer(Step, DispatcherPriority.Background, (_, _) => Sample(), Dispatcher.CurrentDispatcher);
    }

    public static string FilePath => Path.Combine(AppPaths.Root, "screen-time.json");

    /// <summary>The log (read from disk the first time).</summary>
    public ScreenTimeLog Data => _log ??= Load();

    /// <summary>Starts or stops counting to match the setting.</summary>
    public void Apply(bool on)
    {
        if (on == _timer.IsEnabled) return;
        if (on)
        {
            _last = DateTime.Now;
            _timer.Start();
        }
        else
        {
            _timer.Stop();
            Save();
        }
    }

    /// <summary>Forgets everything counted so far.</summary>
    public void Clear()
    {
        _log = new ScreenTimeLog();
        _dirty = true;
        Save();
    }

    private void Sample()
    {
        var now = DateTime.Now;
        int seconds = (int)Math.Round((now - _last).TotalSeconds);
        _last = now;
        // A long gap is sleep or a paused timer, not use.
        if (seconds <= 0 || seconds > 60 || IdleFor() > Idle) return;
        if (ForegroundApp() is { } app)
        {
            Data.Add(now, app.Exe, seconds);
            if (app.Name is { Length: > 0 } name) Data.Names[app.Exe] = name;
            _dirty = true;
        }
        if (FocusMode.Active)
        {
            Data.Add(now, ScreenTimeLog.FocusKey, seconds);
            _dirty = true;
        }
        if (++_sinceSave >= 20) Save();
    }

    public void Save()
    {
        _sinceSave = 0;
        if (!_dirty || _log is null) return;
        try
        {
            _log.Prune(DateTime.Today);
            Directory.CreateDirectory(AppPaths.Root);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_log));
            File.Move(temp, FilePath, overwrite: true);
            _dirty = false;
        }
        catch (Exception ex)
        {
            CustomDock.Core.Log.Warn($"Couldn't save screen time: {ex.Message}");
        }
    }

    private static ScreenTimeLog Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<ScreenTimeLog>(File.ReadAllText(FilePath)) ?? new ScreenTimeLog();
        }
        catch (Exception ex)
        {
            CustomDock.Core.Log.Warn($"Couldn't read screen time: {ex.Message}");
        }
        return new ScreenTimeLog();
    }

    private static (string Exe, string? Name)? ForegroundApp()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return null;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            var exe = process.ProcessName.ToLowerInvariant();
            // The desktop and the lock screen aren't an app.
            if (exe is "lockapp" or "idle" or "logonui") return null;
            string? name = null;
            try { name = process.MainModule?.FileVersionInfo.FileDescription; }
            catch { /* another user's or an elevated process */ }
            return (exe, name);
        }
        catch
        {
            return null;
        }
    }

    private static TimeSpan IdleFor()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.dwTime));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
}
