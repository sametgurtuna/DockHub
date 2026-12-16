using System.Globalization;
using System.Text.Json.Nodes;
using CustomDock.Core;
using CustomDock.Widgets;

namespace CustomDock.Services;

/// <summary>
/// The morning summary (1.6): at the chosen time (or at the first start after it, the same day) the assistant writes
/// a few sentences from today's calendar, to-dos, weather and reminders, shown in the notch and as a notification.
/// Only those facts go to the chosen provider; with a local model nothing leaves the PC.
/// </summary>
public static class AssistantSummary
{
    private sealed class State
    {
        public DateTime? LastShown { get; set; }

        public string? LastText { get; set; }
    }

    private static State? s_state;
    private static bool s_started;
    private static bool s_busy;

    private static AppConfig Config => AppServices.Config;

    private static State Saved => s_state ??= JsonStore.LoadData<State>("assistant-summary");

    /// <summary>The last summary written (for the chat's "Today" button).</summary>
    public static string? LastText => Saved.LastText;

    public static void Start()
    {
        if (s_started) return;
        s_started = true;
        AppServices.Clock.MinuteTick += (_, now) => Check(now);
        Check(DateTime.Now);
    }

    private static void Check(DateTime now)
    {
        if (!Config.AssistantEnabled || !Config.AssistantDailySummary || s_busy) return;
        if (!AssistantLogic.SummaryDue(now, Config.AssistantSummaryTime, Saved.LastShown)) return;
        _ = ShowAsync(manual: false);
    }

    /// <summary>Writes and shows the summary now (Settings' "Show now", or when it's due).</summary>
    public static async Task<string?> ShowAsync(bool manual)
    {
        if (s_busy) return null;
        if (AssistantService.NotReady() is { } reason) return manual ? reason : null;
        s_busy = true;
        try
        {
            // Mark the day first: a failure is not retried every minute.
            Saved.LastShown = DateTime.Now;
            JsonStore.SaveData("assistant-summary", Saved);
            string request = await BuildRequestAsync();
            string? text = await AssistantService.CompleteAsync("You write short, warm daily summaries for a dock app. No markdown.", request);
            if (text is null) return manual ? L.T("The summary couldn't be written. Check Settings › Assistant.") : null;
            Saved.LastText = text;
            JsonStore.SaveData("assistant-summary", Saved);
            LiveActivities.Raise(new LiveAlert("\uE99A", L.T("Your day"), text, TimeSpan.FromSeconds(20), Array.Empty<LiveAction>()));
            try
            {
                AppServices.Notifications.Show(L.T("Your day"), text, "assistant-summary");
            }
            catch (Exception ex)
            {
                Log.Warn($"Summary notification failed: {ex.Message}");
            }
            return null;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Daily summary failed");
            return manual ? ex.Message : null;
        }
        finally
        {
            s_busy = false;
        }
    }

    private static IEnumerable<DockItem> Widgets(string id)
    {
        foreach (var item in Config.Items)
        {
            if (item.Widget == id) yield return item;
            if (item.Children is { } children)
                foreach (var child in children.Where(c => c.Widget == id))
                    yield return child;
        }
    }

    private static string? Setting(DockItem item, string name)
        => item.Settings is { } settings && settings.TryGetPropertyValue(name, out var node) && node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static async Task<string> BuildRequestAsync()
    {
        var today = DateTime.Today;
        var events = new List<string>();
        var feeds = Widgets("calendar").SelectMany(i => (Setting(i, "feeds") ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Distinct().ToList();
        if (feeds.Count > 0)
        {
            try
            {
                var entries = await CalendarService.GetUpcomingAsync(feeds, days: 1);
                events.AddRange(entries.Where(e => e.Start.Date == today || (e.AllDay && e.Start.Date <= today && e.End.Date > today))
                    .Select(e => e.AllDay ? e.Title : $"{e.Start.ToString("HH:mm", CultureInfo.InvariantCulture)} {e.Title}"));
            }
            catch (Exception ex)
            {
                Log.Warn($"Summary: calendar failed: {ex.Message}");
            }
        }

        var todos = Widgets("todo").SelectMany(i => TodoWidget.OpenTasks(i.Id)).Take(8).ToList();
        var reminders = AppServices.Reminders.Items.Where(r => r.Due.Date == today && r.Due >= DateTime.Now)
            .OrderBy(r => r.Due).Select(r => $"{r.Due.ToString("HH:mm", CultureInfo.InvariantCulture)} {r.Text}").ToList();

        string? weather = null;
        if (WeatherHub.Instance.Latest is { } w)
            weather = $"{Math.Round(w.Temperature)}{w.Unit}, {w.Description}, high {Math.Round(w.High)} low {Math.Round(w.Low)}"
                      + (w.Days.FirstOrDefault()?.PrecipitationChance is { } rain ? $", {rain}% rain" : "");

        var headlines = new List<string>();
        if (Config.AssistantSummaryNews)
        {
            try
            {
                var feed = FeedParser.SuggestionsFor(L.Code).FirstOrDefault(s => s.Topic == "News");
                if (feed is not null) headlines.AddRange((await NewsService.ReadAsync(feed.Url)).Items.Take(3).Select(i => i.Title));
            }
            catch (Exception ex)
            {
                Log.Warn($"Summary: news failed: {ex.Message}");
            }
        }
        return AssistantLogic.SummaryRequest(DateTime.Now, L.Code, events, todos, weather, reminders, headlines);
    }
}
