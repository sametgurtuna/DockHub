using System.Globalization;

namespace DockHub.Core.Automations;

/// <summary>1.x's small rules for times and app names in automations and focus mode.</summary>
public static class AppRules
{
    public static bool TryParseTime(string? text, out TimeSpan time)
    {
        time = default;
        return !string.IsNullOrWhiteSpace(text)
               && TimeSpan.TryParseExact(text.Trim(), [@"h\:mm", @"hh\:mm"], CultureInfo.InvariantCulture, out time)
               && time < TimeSpan.FromDays(1);
    }

    /// <summary>"Steam.exe", "steam" and full paths all become "steam".</summary>
    public static string NormalizeApp(string app)
    {
        var name = app.Trim().Split('\\', '/').Last();
        return (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name).ToLowerInvariant();
    }
}
