namespace DockHub.Core.Shell;

/// <summary>A Wi-Fi network in range: its name, signal (0 to 4 bars), whether it asks for a password, whether it is the one in use.</summary>
public sealed record WifiNetwork(string Ssid, int Bars, bool Secured, bool Connected);

/// <summary>A Bluetooth device paired with this PC.</summary>
public sealed record PairedDevice(string Name, bool Connected);

/// <summary>How 1.x's control center lists networks and devices: the one in use first, each name once.</summary>
public static class NetworkLists
{
    /// <summary>The connected network first, then by signal, each name once (a network seen through several access points).</summary>
    public static IReadOnlyList<T> Networks<T>(IEnumerable<T> networks, Func<T, WifiNetwork> of) =>
        networks.Where(n => !string.IsNullOrWhiteSpace(of(n).Ssid))
            .GroupBy(n => of(n).Ssid)
            .Select(g => g.OrderByDescending(n => of(n).Connected).ThenByDescending(n => of(n).Bars).First())
            .OrderByDescending(n => of(n).Connected).ThenByDescending(n => of(n).Bars)
            .ThenBy(n => of(n).Ssid, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>Connected first, then by name; a device paired over both kinds of Bluetooth shows once.</summary>
    public static IReadOnlyList<PairedDevice> Devices(IEnumerable<PairedDevice> devices) =>
        devices.Where(d => !string.IsNullOrWhiteSpace(d.Name))
            .GroupBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => g.OrderByDescending(d => d.Connected).First())
            .OrderByDescending(d => d.Connected).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>The signal's glyph (Segoe Fluent Icons): one to four bars.</summary>
    public static string SignalGlyph(int bars) => bars switch { <= 1 => "\uE872", 2 => "\uE873", 3 => "\uE874", _ => "\uE701" };

    /// <summary>A device's glyph from its name, as 1.x guessed it (headphones, keyboard, mouse, controller, speaker, phone).</summary>
    public static string DeviceGlyph(string name)
    {
        string n = name.ToLowerInvariant();
        if (n.Contains("bud") || n.Contains("head") || n.Contains("pod") || n.Contains("ear") || n.Contains("wh-") || n.Contains("wf-")) return "\uE7F6";
        if (n.Contains("keyboard") || n.Contains("klavye")) return "\uE765";
        if (n.Contains("mouse") || n.Contains("mx ")) return "\uE962";
        if (n.Contains("controller") || n.Contains("xbox") || n.Contains("dualsense")) return "\uE7FC";
        if (n.Contains("speaker") || n.Contains("jbl") || n.Contains("boom")) return "\uE7F5";
        if (n.Contains("phone") || n.Contains("iphone") || n.Contains("galaxy")) return "\uE8EA";
        return "\uE702";
    }
}
