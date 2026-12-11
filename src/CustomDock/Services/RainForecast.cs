namespace CustomDock.Services;

/// <summary>
/// Rain in one 15-minute slot of the forecast: Open-Meteo stamps a slot with its end, and the amount is what falls in
/// the 15 minutes before it.
/// </summary>
public sealed record RainSlot(DateTime EndUtc, double Millimeters)
{
    public DateTime StartUtc => EndUtc - RainForecast.Slot;
}

/// <summary>Whether rain is about to start: the notch gives a heads-up a little before it does.</summary>
public static class RainForecast
{
    public static readonly TimeSpan Slot = TimeSpan.FromMinutes(15);

    /// <summary>Less than this in a slot is a few drops, not rain worth a notice.</summary>
    public const double RainMm = 0.2;

    /// <summary>How far ahead a notice looks.</summary>
    public static readonly TimeSpan Lead = TimeSpan.FromMinutes(30);

    /// <summary>
    /// When the rain starts, if it is dry now and a slot starting within <see cref="Lead"/> brings rain; otherwise
    /// null. A forecast whose slots no longer cover now says nothing.
    /// </summary>
    public static DateTime? Upcoming(DateTime nowUtc, IReadOnlyList<RainSlot>? slots)
    {
        if (slots is not { Count: > 0 }) return null;
        var current = slots.FirstOrDefault(s => s.StartUtc <= nowUtc && nowUtc < s.EndUtc);
        if (current is null || current.Millimeters >= RainMm) return null;
        foreach (var slot in slots)
        {
            if (slot.StartUtc <= nowUtc) continue;
            if (slot.StartUtc - nowUtc > Lead) break;
            if (slot.Millimeters >= RainMm) return slot.StartUtc;
        }
        return null;
    }
}
