using CustomDock.Core;

namespace CustomDock.Services;

/// <summary>
/// Something that runs right now, shown live in the media notch. <paramref name="EndsAt"/> for one that counts down
/// (focus, countdown), <paramref name="StartedAt"/> for one that counts up (stopwatch). An activity from another app
/// may have neither and a <paramref name="Level"/> instead (a download at 40%), a <paramref name="Detail"/> line and
/// buttons.
/// </summary>
public sealed record LiveTimer(string Id, string Glyph, string Title, DateTime? EndsAt, DateTime? StartedAt, TimeSpan Total,
    string? Detail = null, double? Level = null, IReadOnlyList<LiveAction>? Actions = null)
{
    /// <summary>What the notch shows: the time left, or the time elapsed.</summary>
    public TimeSpan Shown(DateTime now) => EndsAt is { } end ? Max(end - now) : StartedAt is { } start ? Max(now - start) : TimeSpan.Zero;

    /// <summary>How far it has come, 0 to 1; null for a stopwatch.</summary>
    public double? Progress(DateTime now)
        => EndsAt is { } end && Total > TimeSpan.Zero ? Math.Clamp(1 - (end - now).TotalSeconds / Total.TotalSeconds, 0, 1) : Level;

    /// <summary>
    /// The time as the timer widgets write it (a countdown rounds up, so it never shows 0:00 before it ends); for an
    /// activity without a time, its level as a percentage.
    /// </summary>
    public string Text(DateTime now)
        => EndsAt is not null ? CustomDock.Widgets.TimerFormat.FormatRemaining(Shown(now))
            : StartedAt is not null ? CustomDock.Widgets.TimerFormat.Format(Shown(now))
            : Level is { } level ? $"{Math.Round(level * 100)}%" : "";

    /// <summary>Neither a countdown nor a stopwatch: another app's activity with only a level or a detail.</summary>
    public bool Untimed => EndsAt is null && StartedAt is null;

    private static TimeSpan Max(TimeSpan time) => time < TimeSpan.Zero ? TimeSpan.Zero : time;
}

/// <summary>A button of an alert in the notch.</summary>
public sealed record LiveAction(string Glyph, string Name, Action Run);

/// <summary>Something that happens now and wants a moment of attention: an alarm, a reminder, a finished timer.</summary>
/// <remarks><c>Celebrate</c>: confetti in the notch (a reached goal, a streak).</remarks>
public sealed record LiveAlert(string Glyph, string Title, string Detail, TimeSpan Duration, IReadOnlyList<LiveAction> Actions, bool Celebrate = false);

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

    /// <summary>
    /// What the notch shows: the countdown that ends first, else the activity another app updated last, else the
    /// stopwatch started last.
    /// </summary>
    public static LiveTimer? Current => Pick(s_timers);

    internal static LiveTimer? Pick(IEnumerable<LiveTimer> timers)
        => timers.Where(t => t.EndsAt is not null).OrderBy(t => t.EndsAt).FirstOrDefault()
           ?? timers.LastOrDefault(t => t.Untimed)
           ?? timers.Where(t => t.StartedAt is not null).OrderByDescending(t => t.StartedAt).FirstOrDefault();

    public static void SetTimer(LiveTimer timer)
    {
        int index = s_timers.FindIndex(t => t.Id == timer.Id);
        if (index >= 0 && s_timers[index] == timer) return;
        if (index >= 0 && timer.Untimed) s_timers.RemoveAt(index); // updated last: shown first among its kind
        else if (index >= 0)
        {
            s_timers[index] = timer;
            TimersChanged?.Invoke();
            return;
        }
        s_timers.Add(timer);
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
