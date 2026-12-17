using System.Runtime.InteropServices;

namespace DockHub.Widgets.BuiltIn;

/// <summary>CPU and memory use, from Windows. Elsewhere (tests on Linux) the values are unknown.</summary>
public sealed class SystemSampler
{
    private ulong _idle, _total;

    /// <summary>CPU use since the last call, 0 to 1; null on the first call and off Windows.</summary>
    public double? Cpu()
    {
        if (!OperatingSystem.IsWindows() || !GetSystemTimes(out var idle, out var kernel, out var user)) return null;
        ulong idleNow = idle.Value, totalNow = kernel.Value + user.Value; // kernel time includes idle time
        ulong idleDelta = idleNow - _idle, totalDelta = totalNow - _total;
        bool first = _total == 0;
        _idle = idleNow;
        _total = totalNow;
        if (first || totalDelta == 0) return null;
        return Math.Clamp(1 - (double)idleDelta / totalDelta, 0, 1);
    }

    /// <summary>Memory in use, 0 to 1.</summary>
    public static double? Memory()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref status) ? status.dwMemoryLoad / 100.0 : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint Low, High;

        public readonly ulong Value => ((ulong)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);
}
