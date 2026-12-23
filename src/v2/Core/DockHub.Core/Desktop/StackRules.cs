namespace DockHub.Core.Desktop;

/// <summary>
/// Desktop widget stacks: widgets dropped on the same card take turns there. A smart stack brings forward the one that
/// matters now (the calendar in the morning, the scores while a followed match is on, the moon in the evening). The
/// rules are simple and local: nothing is sent anywhere.
/// </summary>
public static class StackRules
{
    /// <summary>A switch by hand holds for this long before the smart stack turns again.</summary>
    public static readonly TimeSpan ManualHold = TimeSpan.FromHours(1);

    /// <summary>A widget must matter this much more than the one in front to take its place (no flipping back and forth).</summary>
    public const int Margin = 10;

    /// <summary>How much a widget matters at this time of day alone (0-100); widgets add what they know (a match on).</summary>
    public static int TimeScore(string widget, DateTime now)
    {
        int hour = now.Hour;
        bool weekend = now.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        return widget switch
        {
            "calendar" or "meetings" => !weekend && hour is >= 7 and < 11 ? 45 : !weekend && hour is >= 11 and < 18 ? 25 : 5,
            "weather" => hour is >= 6 and < 9 ? 40 : hour is >= 17 and < 19 ? 25 : 15,
            "news" => hour is >= 7 and < 10 ? 35 : hour is >= 12 and < 14 ? 25 : 10,
            "todo" or "habits" => hour is >= 9 and < 12 ? 30 : hour is >= 20 and < 23 ? 30 : 10,
            "sky" => hour is >= 19 || hour < 1 ? 45 : 5,
            "sports" => weekend && hour is >= 14 and < 23 ? 30 : hour is >= 19 and < 23 ? 25 : 5,
            "crypto" or "stocks" => !weekend && hour is >= 9 and < 18 ? 25 : 10,
            "pet" => hour >= 22 || hour < 7 ? 20 : 10,
            "clock" or "world-clock" => 15,
            _ => 10,
        };
    }

    /// <summary>
    /// The card a smart stack shows: the one that matters most, unless the front one is within <see cref="Margin"/> of
    /// it, or the user turned the stack by hand less than <see cref="ManualHold"/> ago.
    /// </summary>
    public static int PickFront(IReadOnlyList<int> scores, int current, DateTime now, DateTime? turnedByHand)
    {
        if (scores.Count == 0) return 0;
        current = Math.Clamp(current, 0, scores.Count - 1);
        if (turnedByHand is { } at && now - at < ManualHold) return current;
        int best = current;
        for (int i = 0; i < scores.Count; i++)
            if (scores[i] > scores[best]) best = i;
        return scores[best] >= scores[current] + Margin ? best : current;
    }

    /// <summary>The next card for a wheel turn or a swipe, wrapping around.</summary>
    public static int Turn(int current, int count, int direction) => count <= 0 ? 0 : ((current + Math.Sign(direction)) % count + count) % count;
}
