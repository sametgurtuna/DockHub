using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using CustomDock.Core;

namespace CustomDock.Services;

/// <summary>
/// Live activities from other apps and scripts (the command line, the local API, web widgets) put into the notch. Each
/// lives until it is ended or goes without an update for its lifetime (two hours unless it says otherwise), so a script
/// that dies doesn't leave one behind. At most <see cref="MaxActivities"/> at once.
/// </summary>
public static class ActivityHub
{
    public const int MaxActivities = 8;
    private const string Prefix = "app:";

    private static readonly Dictionary<string, (ActivityRequest Request, DateTime Expires)> s_activities = new();
    private static DispatcherTimer? s_expiry;

    /// <summary>What another app may do: off with *Apps can show activities in the notch* off.</summary>
    public static bool Allowed => !AppServices.Config.NotchNoAppActivities;

    /// <summary>The activities other apps show now (for the local API's GET).</summary>
    public static IReadOnlyList<ActivityRequest> Active => s_activities.Values.Select(a => a.Request).ToList();

    /// <summary>Applies a request on the UI thread. Returns null when done, or why it was refused.</summary>
    public static string? Apply(ActivityRequest request)
    {
        if (request.Problem() is { } problem) return problem;
        if (!Allowed) return "Activities from apps are turned off in DockHub's settings.";
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return "DockHub is shutting down.";
        if (!dispatcher.CheckAccess()) return dispatcher.Invoke(() => Apply(request));

        switch (request.Action)
        {
            case ActivityRequest.Kind.Alert:
                if (FocusMode.HoldsNotifications)
                {
                    FocusMode.Hold(request.Title!);
                    return null;
                }
                LiveActivities.Raise(new LiveAlert(request.Glyph() ?? "", request.Title!, request.Detail ?? "",
                    request.Lifetime ?? TimeSpan.FromSeconds(8), Actions(request) ?? Array.Empty<LiveAction>()));
                Log.Info($"Notch alert from {request.Source ?? "an app"}");
                return null;
            case ActivityRequest.Kind.End:
                if (s_activities.Remove(request.Id)) LiveActivities.ClearTimer(Prefix + request.Id);
                return null;
        }

        s_activities.TryGetValue(request.Id, out var before);
        if (request.Action == ActivityRequest.Kind.Update && before.Request is null) return $"No activity with id '{request.Id}': start it first.";
        if (before.Request is null && s_activities.Count >= MaxActivities) return $"At most {MaxActivities} activities at once.";
        var merged = request.Action == ActivityRequest.Kind.Start ? request : request.MergedOnto(before.Request);
        if (string.IsNullOrWhiteSpace(merged.Title)) return "title is required.";
        s_activities[request.Id] = (merged, DateTime.UtcNow + (merged.Lifetime ?? ActivityRequest.DefaultLifetime));
        LiveActivities.SetTimer(ToTimer(merged, before.Request));
        EnsureExpiry();
        return null;
    }

    /// <summary>
    /// The notch's view of an activity. A countdown keeps its end time across updates that don't change it, and a
    /// stopwatch its start, so an update of the progress doesn't restart the clock.
    /// </summary>
    internal static LiveTimer ToTimer(ActivityRequest a, ActivityRequest? before, DateTime? now = null)
    {
        var at = now ?? DateTime.Now;
        string id = Prefix + a.Id;
        var existing = LiveActivities.Timers.FirstOrDefault(t => t.Id == id);
        DateTime? endsAt = null, startedAt = null;
        var total = TimeSpan.Zero;
        if (a.Countdown is { } countdown)
        {
            bool same = before?.Countdown == countdown && existing?.EndsAt is not null;
            endsAt = same ? existing!.EndsAt : at + countdown;
            total = countdown;
        }
        else if (a.Stopwatch)
        {
            startedAt = before?.Stopwatch == true && existing?.StartedAt is { } started ? started : at;
        }
        return new LiveTimer(id, a.Glyph() ?? "", a.Title ?? "", endsAt, startedAt, total,
            a.Detail, a.Progress is { } p ? p / 100 : null, Actions(a));
    }

    private static IReadOnlyList<LiveAction>? Actions(ActivityRequest a)
        => a.Buttons is { Count: > 0 } buttons
            ? buttons.Select(b => new LiveAction("", b.Label, () => Open(b.Url))).ToList()
            : null;

    private static void Open(string url)
    {
        // Checked again here: only web links, never a program or a file.
        if (!ActivityRequest.IsWebLink(url)) return;
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private static void EnsureExpiry()
    {
        if (s_expiry is not null) return;
        s_expiry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        s_expiry.Tick += (_, _) =>
        {
            var now = DateTime.UtcNow;
            foreach (var id in s_activities.Where(a => a.Value.Expires <= now).Select(a => a.Key).ToList())
            {
                s_activities.Remove(id);
                LiveActivities.ClearTimer(Prefix + id);
            }
            if (s_activities.Count == 0)
            {
                s_expiry.Stop();
                s_expiry = null;
            }
        };
        s_expiry.Start();
    }

    /// <summary>Ends every activity from apps (the setting was turned off).</summary>
    public static void Clear()
    {
        foreach (var id in s_activities.Keys.ToList()) LiveActivities.ClearTimer(Prefix + id);
        s_activities.Clear();
    }

    /// <summary>Requests the command line queued for the running DockHub (each a JSON line).</summary>
    public static void ProcessQueued()
    {
        foreach (var line in RequestQueue.Activities.DequeueLines())
        {
            try
            {
                if (System.Text.Json.Nodes.JsonNode.Parse(line) is System.Text.Json.Nodes.JsonObject json
                    && Apply(ActivityRequest.FromJson(json)) is { } problem)
                    Log.Info($"Notch activity from the command line refused: {problem}");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Couldn't read a queued notch activity");
            }
        }
    }
}
