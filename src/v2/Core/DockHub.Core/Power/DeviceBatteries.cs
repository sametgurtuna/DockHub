using System.Text.RegularExpressions;

namespace DockHub.Core.Power;

// The Bluetooth part of 1.x's device batteries (src/CustomDock/Services/Battery): the address parsing, the kind guess
// and the low battery warnings. The readers of receivers and controllers are in DockHub.Platform.

public enum BatteryDeviceKind { Unknown, Headset, Mouse, Keyboard, Controller }

public sealed record BatteryDevice(string Id, string Name, int Percent, bool Charging, BatteryDeviceKind Kind = BatteryDeviceKind.Unknown)
{
    /// <summary>The known kind, or a guess from the name for devices that don't report one (Bluetooth).</summary>
    public BatteryDeviceKind EffectiveKind => Kind != BatteryDeviceKind.Unknown ? Kind : GuessKind(Name);

    public static BatteryDeviceKind GuessKind(string name)
    {
        if (Any(name, "cloud", "headset", "kulak", "headphone", "buds", "arctis", "airpods")) return BatteryDeviceKind.Headset;
        if (Any(name, "mouse", "fare", "lamzu")) return BatteryDeviceKind.Mouse;
        if (Any(name, "keyboard", "klavye")) return BatteryDeviceKind.Keyboard;
        if (Any(name, "controller", "gamepad", "dualsense", "dualshock", "kumanda")) return BatteryDeviceKind.Controller;
        return BatteryDeviceKind.Unknown;
    }

    private static bool Any(string text, params string[] words) => words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
}

public static partial class BluetoothAddress
{
    [GeneratedRegex(@"([0-9a-f]{2}(?::[0-9a-f]{2}){5})\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ColonAddress();

    [GeneratedRegex(@"dev_([0-9a-f]{12})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LeDevAddress();

    [GeneratedRegex(@"&([0-9a-f]{12})_c[0-9a-f]{8}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ClassicAddress();

    /// <summary>The device's address (12 upper-case hex digits) from an endpoint or device node id.</summary>
    public static string? Parse(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        var match = ColonAddress().Match(id);
        if (match.Success) return match.Groups[1].Value.Replace(":", "").ToUpperInvariant();
        match = LeDevAddress().Match(id);
        if (match.Success) return match.Groups[1].Value.ToUpperInvariant();
        match = ClassicAddress().Match(id);
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : null;
    }

    /// <summary>An address in any common spelling ("AA:BB:…", "aabb…", 0xAABB…) as 12 upper-case hex digits.</summary>
    public static string? Normalize(object? value) => value switch
    {
        ulong number => number.ToString("X12", System.Globalization.CultureInfo.InvariantCulture),
        string text when text.Replace(":", "").Replace("-", "") is { Length: 12 } hex && hex.All(Uri.IsHexDigit) => hex.ToUpperInvariant(),
        _ => null,
    };
}

/// <summary>
/// When to warn about a low device battery: once when a device drops to the threshold, and again only after it has
/// charged or climbed back above the threshold plus <see cref="RearmMargin"/>.
/// </summary>
public sealed class LowBatteryAlerts
{
    public const int RearmMargin = 5;

    private readonly HashSet<string> _warned = [];

    /// <summary>Devices that just reached the threshold (0 turns warnings off).</summary>
    public IReadOnlyList<BatteryDevice> Check(IEnumerable<BatteryDevice> devices, int threshold)
    {
        var alerts = new List<BatteryDevice>();
        if (threshold <= 0) return alerts;
        foreach (var device in devices)
        {
            if (device.Charging || device.Percent > threshold + RearmMargin) _warned.Remove(device.Id);
            else if (device.Percent <= threshold && _warned.Add(device.Id)) alerts.Add(device);
        }
        return alerts;
    }
}
