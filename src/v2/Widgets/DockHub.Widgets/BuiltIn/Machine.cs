using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace DockHub.Widgets.BuiltIn;

/// <summary>What the system widgets read from this PC: drives, the network, the battery, the Recycle Bin.</summary>
internal static class Machine
{
    public sealed record Drive(string Name, string Label, long Total, long Free)
    {
        public double Used => Total <= 0 ? 0 : 1 - (double)Free / Total;
    }

    /// <summary>Fixed drives that are ready, the system drive first.</summary>
    public static List<Drive> Drives()
    {
        var list = new List<Drive>();
        string system = Path.GetPathRoot(Environment.SystemDirectory) is { Length: > 0 } root ? root : "/";
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady || d.DriveType != DriveType.Fixed || d.TotalSize <= 0) continue;
                    // Linux (tests) has many pseudo file systems: only the root there.
                    if (!OperatingSystem.IsWindows() && d.Name != "/") continue;
                    list.Add(new(d.Name, d.VolumeLabel, d.TotalSize, d.AvailableFreeSpace));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return [.. list.OrderBy(d => string.Equals(d.Name, system, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(d => d.Name)];
    }

    public static string Size(long bytes)
    {
        double gb = bytes / 1024.0 / 1024 / 1024;
        return gb >= 1000 ? $"{gb / 1024:0.#} TB" : gb >= 10 ? $"{gb:0} GB" : $"{gb:0.#} GB";
    }

    /// <summary>Bytes per second as "1.2 MB/s".</summary>
    public static string Rate(double bytesPerSecond)
    {
        if (bytesPerSecond < 1024) return $"{bytesPerSecond:0} B/s";
        if (bytesPerSecond < 1024 * 1024) return $"{bytesPerSecond / 1024:0} KB/s";
        return $"{bytesPerSecond / 1024 / 1024:0.#} MB/s";
    }

    /// <summary>The adapter that carries traffic: up, not loopback, with a gateway (else any that is up).</summary>
    public static NetworkInterface? MainAdapter()
    {
        try
        {
            var up = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback).ToList();
            return up.FirstOrDefault(n => n.GetIPProperties().GatewayAddresses.Count > 0) ?? up.FirstOrDefault();
        }
        catch (NetworkInformationException)
        {
            return null;
        }
    }

    /// <summary>Bytes received and sent by every adapter that is up, so a switch from Wi-Fi to cable doesn't jump.</summary>
    public static (long Received, long Sent) Traffic()
    {
        long received = 0, sent = 0;
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var stats = n.GetIPStatistics();
                received += stats.BytesReceived;
                sent += stats.BytesSent;
            }
        }
        catch (Exception e) when (e is NetworkInformationException or PlatformNotSupportedException) { }
        return (received, sent);
    }

    public sealed record Battery(int Percent, bool Charging, bool OnBattery);

    /// <summary>The battery, or null on a desktop (and off Windows).</summary>
    public static Battery? PowerState()
    {
        if (!OperatingSystem.IsWindows() || !GetSystemPowerStatus(out var s)) return null;
        if (s.BatteryFlag == 128 || s.BatteryFlag == 255 || s.BatteryLifePercent > 100) return null;
        return new(s.BatteryLifePercent, (s.BatteryFlag & 8) != 0, s.ACLineStatus == 0);
    }

    /// <summary>Items and bytes in the Recycle Bin of every drive; null off Windows.</summary>
    public static (long Items, long Bytes)? RecycleBin()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        return SHQueryRecycleBin(null, ref info) == 0 ? (info.i64NumItems, info.i64Size) : null;
    }

    /// <summary>Empties the Recycle Bin, without Windows' own question (the panel asked) and without its sound.</summary>
    public static bool EmptyRecycleBin()
    {
        if (!OperatingSystem.IsWindows()) return false;
        const uint NoConfirmation = 0x1, NoProgress = 0x2, NoSound = 0x4;
        int result = SHEmptyRecycleBin(IntPtr.Zero, null, NoConfirmation | NoProgress | NoSound);
        return result == 0 || result == unchecked((int)0x8000FFFF); // E_UNEXPECTED: it was empty already
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [StructLayout(LayoutKind.Sequential)] // 8-byte packing on 64-bit Windows, as shellapi.h has it
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? rootPath, ref SHQUERYRBINFO info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? rootPath, uint flags);
}
