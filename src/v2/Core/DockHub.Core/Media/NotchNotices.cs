namespace DockHub.Core.Media;

/// <summary>What a notice in the notch is about; the app turns it into words.</summary>
public enum NoticeKind
{
    Connected,
    Disconnected,
    Output,
    Charging,
    OnBattery,
    BatteryLow,
    SaverOn,
    SaverOff,
}

/// <summary>
/// A device or power notice for the notch: the device's name (or none), an icon, a level (0-100) and, on battery, the
/// time Windows thinks is left. <see cref="Key"/> tells notices of the same thing apart (<see cref="NoticeThrottle"/>).
/// </summary>
public sealed record DeviceNotice(NoticeKind Kind, string Key, string Glyph, string Name, int? Percent = null, TimeSpan? Left = null);

/// <summary>
/// One device often shows up several times at once (its interfaces, both Bluetooth radios, the audio output it brings):
/// a notice with the same key within <see cref="Window"/> of the last one is dropped.
/// </summary>
public sealed class NoticeThrottle(TimeProvider? time = null)
{
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(4);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<string, DateTimeOffset> _recent = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>When the last notice was let through (the audio output waits a moment after a Bluetooth one).</summary>
    public DateTimeOffset Last { get; private set; } = DateTimeOffset.MinValue;

    public bool Allow(string key)
    {
        var now = _time.GetUtcNow();
        if (_recent.TryGetValue(key, out var last) && now - last < Window) return false;
        _recent[key] = now;
        foreach (string stale in _recent.Where(p => now - p.Value > TimeSpan.FromMinutes(1)).Select(p => p.Key).ToList())
            _recent.Remove(stale);
        Last = now;
        return true;
    }

    /// <summary>Whether a notice was let through within <paramref name="span"/>.</summary>
    public bool JustTold(TimeSpan span) => _time.GetUtcNow() - Last < span;
}

/// <summary>The rules of the battery notices (1.x's), apart so they can be tested.</summary>
public static class BatteryNotices
{
    /// <summary>The levels the computer's battery gets a notice at on the way down.</summary>
    public static readonly int[] LowLevels = [20, 10];

    /// <summary>The levels a wireless device (headphones, mouse, keyboard) gets a notice at on the way down.</summary>
    public static readonly int[] DeviceLowLevels = [15, 5];

    /// <summary>
    /// The level the battery just fell to or below while on battery, the lowest when it passed several at once; null
    /// when it passed none (charging, rising, or the first reading).
    /// </summary>
    public static int? LowCrossed(int? before, int now, bool onBattery) => LowCrossed(before, now, onBattery, LowLevels);

    public static int? LowCrossed(int? before, int now, bool onBattery, IReadOnlyList<int> levels)
    {
        if (!onBattery || before is not { } previous || now >= previous) return null;
        int? crossed = null;
        foreach (int level in levels)
            if (previous > level && now <= level) crossed = crossed is null ? level : Math.Min(crossed.Value, level);
        return crossed;
    }

    /// <summary>The battery icon of a level: full at 95%, charging or not.</summary>
    public static string Glyph(int percent, bool charging) => charging
        ? percent >= 95 ? "\uE83E" : "\uE85A"
        : percent >= 95 ? "\uE83F" : "\uE850";

    /// <summary>The low battery icon: the emptier one at 10% and below.</summary>
    public static string LowGlyph(int threshold) => threshold <= 10 ? "\uE851" : "\uE852";

    /// <summary>Battery saver's icon at a level (Segoe Fluent's ten steps).</summary>
    public static string SaverGlyph(int percent) => char.ConvertFromUtf32(0xEBB6 + Math.Clamp(percent / 10, 0, 10));
}

/// <summary>An icon for a device from its name and, for USB, the categories Windows gives its container.</summary>
public static class DeviceGlyphs
{
    public const string Phone = "\uE8EA", Tablet = "\uE70A", Storage = "\uEDA2", Mouse = "\uE962", Keyboard = "\uE765",
        Headset = "\uE7F6", Controller = "\uE7FC", Speaker = "\uE7F5", Other = "\uE88E";

    public static string For(string name, IEnumerable<string>? categories = null)
    {
        string all = name + " " + string.Join(" ", categories ?? []);
        bool Has(params string[] words) => words.Any(w => all.Contains(w, StringComparison.OrdinalIgnoreCase));
        if (Has("phone", "iphone", "galaxy", "pixel", "xiaomi", "redmi", "oneplus", "huawei", "telefon")) return Phone;
        if (Has("tablet", "ipad")) return Tablet;
        if (Has("storage", "disk", "drive", "flash", "ssd")) return Storage;
        if (Has("cloud", "headset", "kulak", "headphone", "buds", "arctis", "airpods")) return Headset;
        if (Has("mouse", "fare", "lamzu")) return Mouse;
        if (Has("keyboard", "klavye")) return Keyboard;
        if (Has("controller", "gamepad", "dualsense", "dualshock", "kumanda")) return Controller;
        return Has("speaker", "audio", "sound", "hoparl") ? Speaker : Other;
    }

    /// <summary>An audio output's icon: headphones when Windows (or the name) says so, else a speaker.</summary>
    public static string Output(string name, bool headphones) => headphones || For(name) == Headset ? Headset : Speaker;
}
