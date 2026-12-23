using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DockHub.Platform;

/// <summary>The app in front, and how long the user has been away.</summary>
public static class ForegroundApp
{
    /// <param name="Exe">The program's name without ".exe", in small letters.</param>
    public sealed record Front(nint Window, uint ProcessId, string Exe);

    public static Front? Read()
    {
        nint hwnd = Win32.GetForegroundWindow();
        if (hwnd == 0) return null;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return null;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return new Front(hwnd, pid, process.ProcessName.ToLowerInvariant());
        }
        catch (Exception)
        {
            // It ended meanwhile.
            return null;
        }
    }

    /// <summary>The app's own name ("Visual Studio Code"); null for another user's or an elevated program.</summary>
    public static string? NameOf(uint processId)
    {
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.MainModule?.FileVersionInfo.FileDescription is { Length: > 0 } name ? name : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static TimeSpan IdleFor()
    {
        var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref info) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time)) : TimeSpan.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size, Time; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInput info);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
}
