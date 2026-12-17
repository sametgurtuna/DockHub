using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;

namespace DockHub.Platform;

/// <summary>
/// Gives memory back to Windows, as 1.x does while nobody uses the computer: compacts what .NET holds and lets
/// Windows page out what DockHub isn't touching. The first hover afterwards brings back what it needs.
/// </summary>
public static class Memory
{
    /// <summary>Trims now; returns the working set before and after, in bytes.</summary>
    public static (long Before, long After) Trim()
    {
        long before = Environment.WorkingSet;
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            using var process = Process.GetCurrentProcess();
            SetProcessWorkingSetSize(process.Handle, -1, -1);
        }
        catch (Exception)
        {
            // Trimming is a nicety: nothing depends on it.
        }
        return (before, Environment.WorkingSet);
    }

    /// <summary>How long since the last keyboard or mouse input anywhere in the session.</summary>
    public static TimeSpan IdleTime()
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

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(nint process, nint minimum, nint maximum);
}
