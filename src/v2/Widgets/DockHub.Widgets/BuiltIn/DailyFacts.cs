using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Diagnostics;
using DockHub.Core.Feeds;
using DockHub.Core.Settings;

namespace DockHub.Widgets.BuiltIn;

/// <summary>
/// What the user's own widgets know about today, as plain lines for the assistant's daily summary (1.x's): the
/// Calendar widget's feeds, open to-dos, the Weather widget's place, today's reminders and, if asked, a few headlines.
/// A part that can't be read is left out.
/// </summary>
public static class DailyFacts
{
    /// <summary>A running widget: its type, its settings and, for to-dos and reminders, its data file.</summary>
    public sealed record Source(string Type, JsonObject Settings, JsonObject Data);

    public static async Task<JsonObject> Gather(IReadOnlyList<Source> widgets, bool news, string language, DateTime now)
    {
        var events = new List<string>();
        var links = widgets.Where(w => w.Type is "calendar" or "meetings").SelectMany(w => Calendars.Links(w.Settings.GetString("feeds"))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (string link in links)
            if (await Try("calendar", async () => (List<CalendarEntry>?)await Calendars.Upcoming(new[] { link }, 1).ConfigureAwait(false)).ConfigureAwait(false) is { } entries)
                events.AddRange(Today(entries, now));

        string? weather = null;
        if (widgets.FirstOrDefault(w => w.Type == "weather") is { } widget)
        {
            var place = Place.Of(widget.Settings);
            if (await Try("weather", async () => Forecast.Parse(await Net.Json(Forecast.Url(place), TimeSpan.FromMinutes(15)).ConfigureAwait(false))).ConfigureAwait(false) is { } forecast)
                weather = Describe(forecast, place.Fahrenheit);
        }

        var headlines = new List<string>();
        if (news && FeedParser.SuggestionsFor(language).FirstOrDefault(s => s.Topic == "News") is { } source)
        {
            string host = new Uri(source.Url).Host;
            var titles = await Try("news", async () =>
            {
                byte[] bytes = await Net.Bytes(source.Url, TimeSpan.FromMinutes(18)).ConfigureAwait(false);
                return FeedParser.Parse(FeedParser.Decode(bytes, null, host), host)?.Items.Take(3).Select(i => i.Title).ToList();
            }).ConfigureAwait(false);
            if (titles is not null) headlines.AddRange(titles);
        }

        var facts = new JsonObject
        {
            ["calendar"] = Array(events),
            ["todos"] = Array(widgets.Where(w => w.Type == "todo").SelectMany(w => Todos(w.Data)).Take(8)),
            ["reminders"] = Array(widgets.FirstOrDefault(w => w.Type == "reminders") is { } r ? Reminders(r.Data, now) : new List<string>()),
            ["headlines"] = Array(headlines),
        };
        if (weather is not null) facts["weather"] = weather;
        return facts;
    }

    public static List<string> Today(IEnumerable<CalendarEntry> entries, DateTime now) =>
        [.. entries.Where(e => e.Start.Date == now.Date || (e.AllDay && e.Start.Date <= now.Date && e.End.Date > now.Date))
            .Select(e => e.AllDay ? e.Title : $"{Time(e.Start)} {e.Title}")];

    public static List<string> Todos(JsonObject data) =>
        [.. (data["items"] as JsonArray ?? []).OfType<JsonObject>().Select(t => (Ui.Str(t, "text") ?? "").Trim()).Where(t => t.Length > 0)];

    public static List<string> Reminders(JsonObject data, DateTime now) =>
        [.. RemindersWidget.Read(data).Where(r => r.Due.Date == now.Date && r.Due >= now).Select(r => $"{Time(r.Due)} {r.Text}")];

    /// <summary>In English, for the model; it writes in the user's language.</summary>
    public static string Describe(Forecast f, bool fahrenheit)
    {
        string text = $"{Math.Round(f.Temperature).ToString(CultureInfo.InvariantCulture)}{(fahrenheit ? "°F" : "°C")}, {Forecast.Describe(f.Code, "en")}";
        if (f.Days.Count == 0) return text;
        var today = f.Days[0];
        text += string.Create(CultureInfo.InvariantCulture, $", high {Math.Round(today.High)} low {Math.Round(today.Low)}");
        return today.Rain is { } rain ? string.Create(CultureInfo.InvariantCulture, $"{text}, {rain}% rain") : text;
    }

    private static string Time(DateTime t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);

    private static JsonArray Array(IEnumerable<string> lines) => new([.. lines.Select(l => (JsonNode)JsonValue.Create(l))]);

    private static async Task<T?> Try<T>(string what, Func<Task<T?>> read) where T : class
    {
        try
        {
            return await read().WaitAsync(TimeSpan.FromSeconds(12)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Warn($"daily facts, {what}: {e.Message}");
            return null;
        }
    }
}
