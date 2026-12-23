using System.Runtime.InteropServices;

namespace DockHub.Platform;

/// <summary>A connected display: its device name as 1.x stores it (\\.\DISPLAY2), its monitor handle, and where it is.</summary>
public readonly record struct DisplayInfo(string Device, nint Monitor, bool Primary, Win32.RECT Bounds, Win32.RECT WorkArea);

/// <summary>The connected displays, by the names 1.x uses for the dock's display.</summary>
public static class Displays
{
    /// <summary>Every connected display, primary first, then left to right and top to bottom.</summary>
    public static IReadOnlyList<DisplayInfo> All()
    {
        var found = new List<DisplayInfo>();
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfoW(monitor, ref info))
                found.Add(new DisplayInfo(info.szDevice, monitor, (info.dwFlags & MONITORINFOF_PRIMARY) != 0, info.rcMonitor, info.rcWork));
            return true;
        }, 0);
        return found
            .OrderByDescending(d => d.Primary)
            .ThenBy(d => d.Bounds.Left)
            .ThenBy(d => d.Bounds.Top)
            .ToList();
    }

    /// <summary>The display with this device name, or the primary one when it is null or not connected now.</summary>
    public static DisplayInfo? Find(string? device)
    {
        var all = All();
        if (!string.IsNullOrWhiteSpace(device))
            foreach (var d in all)
                if (string.Equals(d.Device, device, StringComparison.OrdinalIgnoreCase)) return d;
        return all.Count > 0 ? all[0] : null;
    }

    /// <summary>The display a point of the screen is on.</summary>
    public static DisplayInfo? At(int x, int y)
    {
        foreach (var d in All())
            if (x >= d.Bounds.Left && x < d.Bounds.Right && y >= d.Bounds.Top && y < d.Bounds.Bottom) return d;
        return null;
    }

    /// <summary>The monitor handle of the display a window is on (most of it).</summary>
    public static nint MonitorOf(nint hwnd) => MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);

    /// <summary>The display a window is on (most of it).</summary>
    public static string? DeviceOf(nint hwnd)
    {
        nint monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        return monitor != 0 && GetMonitorInfoW(monitor, ref info) ? info.szDevice : null;
    }

    private const uint MONITORINFOF_PRIMARY = 1;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public Win32.RECT rcMonitor;
        public Win32.RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    private delegate bool MonitorEnumProc(nint monitor, nint hdc, nint rect, nint data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorEnumProc callback, nint data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MONITORINFOEX info);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);
}
