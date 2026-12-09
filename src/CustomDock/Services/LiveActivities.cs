using CustomDock.Core;

namespace CustomDock.Services;

/// <summary>
/// A timer that runs right now, shown live in the media notch. <paramref name="EndsAt"/> for one that counts down
/// (focus, countdown), <paramref name="StartedAt"/> for one that counts up (stopwatch).
/// </summary>
public sealed record LiveTimer(string Id, string Glyph, string Title, DateTime? EndsAt, DateTime? StartedAt, TimeSpan Total)
{
    /// <summary>What the notch shows: the time left, or the time elapsed.</summary>
    public TimeSpan Shown(DateTime now) => EndsAt is { } end ? Max(end - now) : StartedAt is { } start ? Max(now - start) : TimeSpan.Zero;

    /// <summary>How far it has come, 0 to 1; null for a stopwatch.</summary>
    public double? Progress(DateTime now)
        => EndsAt is { } end && Total > TimeSpan.Zero ? Math.Clamp(1 - (end - now).TotalSeconds / Total.TotalSeconds, 0, 1) : null;

    /// <summary>The time as the timer widgets write it: a countdown rounds up, so it never shows 0:00 before it ends.</summary>
    public string Text(DateTime now)
        => EndsAt is not null ? CustomDock.Widgets.TimerFormat.FormatRemaining(Shown(now)) : CustomDock.Widgets.TimerFormat.Format(Shown(now));

    private static TimeSpan Max(TimeSpan time) => time < TimeSpan.Zero ? TimeSpan.Zero : time;
}

/// <summary>A button of an alert in the notch.</summary>
public sealed record LiveAction(string Glyph, string Name, Action Run);

/// <summary>Something that happens now and wants a moment of attention: an alarm, a reminder, a finished timer.</summary>
public sealed record LiveAlert(string Glyph, string Title, string Detail, TimeSpan Duration, IReadOnlyList<LiveAction> Actions);

/// <summary>
/// Where timers, alarms and reminders tell the media notch what they do. They report whether or not the notch is on;
/// nothing is kept or shown while no one listens.
/// </summary>
public static class LiveActivities
{
    private static readonly List<LiveTimer> s_timers = new();

    /// <summary>The running timers, the one that ends first first.</summary>
    public static IReadOnlyList<LiveTimer> Timers => s_timers;

    public static event Action? TimersChanged;

    public static event Action<LiveAlert>? AlertRaised;

    /// <summary>The timer the notch shows: the countdown that ends first, else the stopwatch started last.</summary>
    public static LiveTimer? Current => Pick(s_timers);

    internal static LiveTimer? Pick(IEnumerable<LiveTimer> timers)
        => timers.Where(t => t.EndsAt is not null).OrderBy(t => t.EndsAt).FirstOrDefault()
           ?? timers.Where(t => t.StartedAt is not null).OrderByDescending(t => t.StartedAt).FirstOrDefault();

    public static void SetTimer(LiveTimer timer)
    {
        int index = s_timers.FindIndex(t => t.Id == timer.Id);
        if (index >= 0 && s_timers[index] == timer) return;
        if (index >= 0) s_timers[index] = timer;
        else s_timers.Add(timer);
        TimersChanged?.Invoke();
    }

    /// <summary>Sets the timer, or clears the one with this id when <paramref name="timer"/> is null.</summary>
    public static void Report(string id, LiveTimer? timer)
    {
        if (timer is null) ClearTimer(id);
        else SetTimer(timer);
    }

    public static void ClearTimer(string id)
    {
        if (s_timers.RemoveAll(t => t.Id == id) > 0) TimersChanged?.Invoke();
    }

    public static void Raise(LiveAlert alert)
    {
        try
        {
            AlertRaised?.Invoke(alert);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Live alert failed");
        }
    }
}
