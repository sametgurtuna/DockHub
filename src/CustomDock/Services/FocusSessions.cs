namespace CustomDock.Services;

/// <summary>Whether a focus session (not a break) is running in any focus timer, for automations and focus mode.</summary>
public static class FocusSessions
{
    private static readonly HashSet<string> s_running = new();

    public static bool Active => s_running.Count > 0;

    /// <summary>Raised on the UI thread when <see cref="Active"/> changes.</summary>
    public static event Action? Changed;

    public static void Report(string timerId, bool focusing)
    {
        bool before = Active;
        if (focusing) s_running.Add(timerId);
        else s_running.Remove(timerId);
        if (Active != before) Changed?.Invoke();
    }
}
