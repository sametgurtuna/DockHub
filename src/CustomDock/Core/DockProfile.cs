using System.Text.Json.Nodes;

namespace CustomDock.Core;

/// <summary>A saved dock setup: its items and appearance. The active profile's items live in <see cref="AppConfig.Items"/>.</summary>
public sealed class DockProfile
{
    public string Id { get; set; } = DockItem.NewId();

    public string Name { get; set; } = "";

    /// <summary>Items as JSON (only stored for inactive profiles; the active one is the live config).</summary>
    public JsonArray? Items { get; set; }

    public JsonObject? Appearance { get; set; }

    // The Auto* fields are the 1.2 profile rules; 1.3 moves them into automations (AutomationLogic.MigrateProfiles).

    /// <summary>Switch to this profile automatically when this many displays are connected (null = never).</summary>
    public int? AutoDisplayCount { get; set; }

    /// <summary>Switch in while an app with this executable name (e.g. "steam") has a window open.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? AutoApp { get; set; }

    /// <summary>Switch in between these times ("HH:mm"); the range may pass midnight.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? AutoTimeFrom { get; set; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? AutoTimeTo { get; set; }

    /// <summary>The time rule only applies Monday to Friday.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AutoWeekdaysOnly { get; set; }

    internal bool HasTimeRule => ProfileRules.TryParseTime(AutoTimeFrom, out _) && ProfileRules.TryParseTime(AutoTimeTo, out _);
}

/// <summary>Matching logic of automatic profile switches (kept free of UI and shell types for tests).</summary>
public static class ProfileRules
{
    public static bool TryParseTime(string? text, out TimeSpan time)
    {
        time = default;
        return !string.IsNullOrWhiteSpace(text)
               && TimeSpan.TryParseExact(text.Trim(), new[] { @"h\:mm", @"hh\:mm" }, System.Globalization.CultureInfo.InvariantCulture, out time)
               && time < TimeSpan.FromDays(1);
    }

    /// <summary>Is <paramref name="now"/> inside the profile's time window?</summary>
    public static bool InTimeWindow(DockProfile profile, DateTime now)
    {
        if (!TryParseTime(profile.AutoTimeFrom, out var from) || !TryParseTime(profile.AutoTimeTo, out var to) || from == to) return false;
        // A window passing midnight belongs to the day it started.
        var day = now.TimeOfDay >= from || from < to ? now.DayOfWeek : now.AddDays(-1).DayOfWeek;
        if (profile.AutoWeekdaysOnly && day is DayOfWeek.Saturday or DayOfWeek.Sunday) return false;
        var t = now.TimeOfDay;
        return from < to ? t >= from && t < to : t >= from || t < to;
    }

    /// <summary>Normalizes "Steam.exe", "steam" and full paths to "steam".</summary>
    public static string NormalizeApp(string app)
    {
        var name = app.Trim().Split('\\', '/').Last();
        return (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name).ToLowerInvariant();
    }

    /// <summary>
    /// The profile the rules ask for: an app rule wins over a time rule (a game started during work hours).
    /// Returns null when no rule applies.
    /// </summary>
    public static DockProfile? Pick(IEnumerable<DockProfile> profiles, IReadOnlySet<string> runningApps, DateTime now)
    {
        var list = profiles.ToList();
        return list.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p.AutoApp) && runningApps.Contains(NormalizeApp(p.AutoApp!)))
               ?? list.FirstOrDefault(p => InTimeWindow(p, now));
    }
}
