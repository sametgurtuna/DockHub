using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using CustomDock.Core;
using Microsoft.Win32;

namespace CustomDock.Services;

/// <summary>
/// Gives memory back to Windows while nobody uses the computer: after a few minutes without input, when the screen
/// is locked, and once shortly after start-up (which leaves a lot behind). It compacts what .NET holds and lets
/// Windows page out what DockHub isn't touching, so Task Manager shows the memory DockHub needs, not what it once
/// used. The first hover afterwards brings back what it needs.
/// </summary>
internal sealed class IdleMemory
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan IdleAfter = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan AfterStart = TimeSpan.FromMinutes(2);

    private readonly DispatcherTimer _timer;
    private readonly DateTime _started = DateTime.UtcNow;
    private bool _startTrimDone;
    private bool _trimmedThisIdle;

    public IdleMemory(Dispatcher dispatcher)
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = CheckEvery };
        _timer.Tick += (_, _) => Check();
    }

    public void Start()
    {
        _timer.Start();
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    public void Stop()
    {
        _timer.Stop();
        SystemEvents.SessionSwitch -= OnSessionSwitch;
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
            _timer.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, Trim);
    }

    private void Check()
    {
        if (!_startTrimDone && DateTime.UtcNow - _started >= AfterStart)
        {
            _startTrimDone = true;
            Trim();
            return;
        }
        var idle = IdleTime();
        if (idle < IdleAfter)
        {
            _trimmedThisIdle = false;
            return;
        }
        if (_trimmedThisIdle) return;
        _trimmedThisIdle = true;
        Trim();
    }

    private static void Trim()
    {
        try
        {
            long before = Environment.WorkingSet;
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            using var process = Process.GetCurrentProcess();
            SetProcessWorkingSetSize(process.Handle, -1, -1);
            Log.Debug($"Idle memory trim: working set {before / 1048576} MB -> {Environment.WorkingSet / 1048576} MB");
        }
        catch (Exception ex)
        {
            Log.Debug($"Idle memory trim failed: {ex.Message}");
        }
    }

    internal static TimeSpan IdleTime()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
        uint idleMs = unchecked((uint)Environment.TickCount - info.dwTime);
        return TimeSpan.FromMilliseconds(idleMs);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, nint minimum, nint maximum);
}
