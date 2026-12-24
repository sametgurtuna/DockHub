using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DockHub.Core.Protocol;
using DockHub.Core.Settings;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;

namespace DockHub.Widgets.BuiltIn;

/// <summary>An event from a subscribed calendar, with its meeting link when it has one.</summary>
public sealed record CalendarEntry(string Title, DateTime Start, DateTime End, bool AllDay, string? Location, string? JoinUrl);

/// <summary>
/// Calendars from their iCal (.ics) links, as 1.x reads them: Google's "secret address in iCal format", Outlook's
/// published calendar, any ICS feed. No sign-in; a feed is kept for fifteen minutes.
/// </summary>
public static partial class Calendars
{
    [GeneratedRegex(@"https://(?:teams\.microsoft\.com|teams\.live\.com|meet\.google\.com|[\w.-]*zoom\.us|[\w.-]*webex\.com)/[^\s""'<>)\]]+", RegexOptions.IgnoreCase)]
    private static partial Regex MeetingLink();

    /// <summary>The feed links in a setting: one per line, webcal:// read as https://, only web addresses.</summary>
    public static List<string> Links(string? text) =>
        [.. (text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(u => u.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase) ? "https://" + u[9..] : u)
            .Where(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    public static async Task<List<CalendarEntry>> Upcoming(IEnumerable<string> links, int days)
    {
        var from = DateTime.Today;
        var to = from.AddDays(days + 1);
        var all = new List<CalendarEntry>();
        foreach (string link in links)
            all.AddRange(Parse(await Net.Text(link, TimeSpan.FromMinutes(15)).ConfigureAwait(false), from, to));
        var now = DateTime.Now;
        return [.. all.Where(e => e.End > now || (e.AllDay && e.Start.Date == DateTime.Today)).OrderBy(e => e.Start)];
    }

    /// <summary>Occurrences between the two times, repeating events expanded.</summary>
    public static List<CalendarEntry> Parse(string ics, DateTime from, DateTime to)
    {
        var list = new List<CalendarEntry>();
        Ical.Net.Calendar? calendar;
        try { calendar = Ical.Net.Calendar.Load(ics); }
        catch (Exception e) when (e is not OutOfMemoryException) { return list; }
        if (calendar is null) return list;
        foreach (var occurrence in calendar.GetOccurrences(new CalDateTime(from), new CalDateTime(to)))
        {
            if (occurrence.Source is not CalendarEvent ev) continue;
            var start = occurrence.Period.StartTime.AsSystemLocal;
            var end = occurrence.Period.EndTime?.AsSystemLocal ?? start.AddHours(1);
            string text = $"{ev.Location} {ev.Description} {ev.Url}";
            string? join = MeetingLink().Match(text) is { Success: true } m ? m.Value : null;
            list.Add(new(string.IsNullOrWhiteSpace(ev.Summary) ? "" : ev.Summary.Trim(), start, end, ev.IsAllDay,
                string.IsNullOrWhiteSpace(ev.Location) ? null : ev.Location.Trim(), join));
        }
        return list;
    }

    public static void Open(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https") return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}

/// <summary>1.x's "alarm" (enabled, time "HH:mm", repeatDaily, label): a notification at the time.</summary>
public sealed class AlarmWidget : Widget
{
    private DateOnly? _rangOn;

    private bool Enabled => Context.Settings.GetBool("enabled", false);
    private TimeSpan? Time => TimeSpan.TryParseExact(Context.Settings.GetString("time") ?? "07:30", ["h\\:mm", "hh\\:mm"], CultureInfo.InvariantCulture, out var t) ? t : null;

    /// <summary>The next ring after <paramref name="now"/>, or null when off.</summary>
    public static DateTime? Next(bool enabled, TimeSpan? time, DateTime now)
    {
        if (!enabled || time is not { } t) return null;
        var today = now.Date + t;
        return today > now ? today : today.AddDays(1);
    }

    public override void Start()
    {
        Render();
        Context.Every(TimeSpan.FromSeconds(5), Check, followsPower: false);
    }

    private void Check()
    {
        if (!Enabled || Time is not { } t) return;
        var now = DateTime.Now;
        var today = DateOnly.FromDateTime(now);
        // Within the minute it is set for, once a day.
        if (_rangOn == today || now.TimeOfDay < t || now.TimeOfDay >= t + TimeSpan.FromMinutes(1)) { Render(); return; }
        _rangOn = today;
        string label = Context.Settings.GetString("label") is { Length: > 0 } l ? l : T("Alarm", "Alarm");
        Context.Notify("⏰ " + label, now.ToString("t", CultureInfo.CurrentCulture));
        if (!Context.Settings.GetBool("repeatDaily", false))
        {
            Context.Settings["enabled"] = false;
            Context.SaveSettings();
        }
        Render();
    }

    public override void OnAction(string action)
    {
        if (action == "toggle") Context.Settings["enabled"] = !Enabled;
        else if (action == "repeat") Context.Settings["repeatDaily"] = !Context.Settings.GetBool("repeatDaily", false);
        else return;
        Context.SaveSettings();
        Render();
    }

    public override void OnInput(string action, string text)
    {
        if (action == "time" && TimeSpan.TryParseExact(text.Trim().Replace('.', ':'), ["h\\:mm", "hh\\:mm"], CultureInfo.InvariantCulture, out var t) && t < TimeSpan.FromDays(1))
        {
            Context.Settings["time"] = t.ToString("hh\\:mm", CultureInfo.InvariantCulture);
            Context.Settings["enabled"] = true;
        }
        else if (action == "label") Context.Settings["label"] = text.Trim().Length > 40 ? text.Trim()[..40] : text.Trim();
        else return;
        Context.SaveSettings();
        Render();
    }

    private void Render()
    {
        var next = Next(Enabled, Time, DateTime.Now);
        string time = Time is { } t ? DateTime.Today.Add(t).ToString("t", CultureInfo.CurrentCulture) : "--:--";
        string left = next is { } n ? Ui.Span(n - DateTime.Now, Context.Globals.Code) : T("Off", "Kapalı");
        var view = Context.Globals.Compact
            ? View.Button(View.OpenPanel, View.Column(0, View.Glyph(0xE823, 16, Enabled ? "accent" : "dim"), View.Text(time, "caption", Enabled ? "default" : "dim")))
            : View.Row(8, View.Button("toggle", View.Glyph(0xE823, 16, Enabled ? "accent" : "dim")),
                View.Button(View.OpenPanel, View.Lines(View.Text(time, "body", Enabled ? "default" : "dim"), View.Text(left, "caption", "dim"))));
        var panel = Ui.Panel(8,
            Ui.Header(T("Alarm", "Alarm"), Enabled ? T("Rings in ", "Çalmasına ") + left : T("Off", "Kapalı")),
            View.Text(time, "display", Enabled ? "accent" : "dim"),
            View.Input("time", "", T("Time, e.g. 07:30", "Saat, ör. 07:30")),
            View.Input("label", "", T("Label", "Etiket")),
            Ui.Chips([Ui.Chip("toggle", Enabled ? T("On", "Açık") : T("Off", "Kapalı"), Enabled), Ui.Chip("repeat", T("Every day", "Her gün"), Context.Settings.GetBool("repeatDaily", false))]));
        Context.Show(view, Context.Globals.Compact ? 48 : 96, panel);
    }
}

/// <summary>
/// 1.x's "reminders": the reminders in data\reminders.json (shared by every Reminders widget, as 1.x keeps them). The
/// panel adds one in a chosen time; a due one becomes a notification and leaves the list.
/// </summary>
public sealed class RemindersWidget : Widget
{
    private static readonly Lock Fired = new();
    private static readonly HashSet<string> FiredIds = [];
    private int _minutes = 30;

    public sealed record Reminder(string Id, string Text, DateTime Due);

    public static List<Reminder> Read(JsonObject data) =>
        [.. (data["items"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(o => (Id: Ui.Str(o, "id"), Text: Ui.Str(o, "text"), Due: DateTime.TryParse(Ui.Str(o, "due"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : (DateTime?)null))
            .Where(r => r.Id is { Length: > 0 } && r.Text is { Length: > 0 } && r.Due is not null)
            .Select(r => new Reminder(r.Id!, r.Text!, r.Due!.Value))
            .OrderBy(r => r.Due)];

    private static JsonObject Write(IEnumerable<Reminder> items) => new()
    {
        ["items"] = new JsonArray([.. items.OrderBy(r => r.Due).Select(r => (JsonNode)new JsonObject
        {
            ["id"] = r.Id,
            ["text"] = r.Text,
            ["due"] = r.Due.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
        })]),
    };

    private List<Reminder> Items => Read(Context.LoadData("reminders"));

    public override void Start()
    {
        // Reminders that passed while DockHub was closed come up at once.
        Check();
        Context.Every(TimeSpan.FromSeconds(10), Check, followsPower: false);
    }

    private void Check()
    {
        var items = Items;
        var due = items.Where(r => r.Due <= DateTime.Now).ToList();
        if (due.Count == 0) { Render(); return; }
        foreach (var r in due)
        {
            // Several Reminders widgets read the same list: one notification each.
            lock (Fired) if (!FiredIds.Add(r.Id)) continue;
            Context.Notify("🔔 " + r.Text, DateTime.Now - r.Due > TimeSpan.FromMinutes(5) ? T("Missed: ", "Kaçırıldı: ") + r.Due.ToString("g", CultureInfo.CurrentCulture) : "");
        }
        Context.SaveData(Write(items.Except(due)), "reminders");
        Render();
    }

    /// <summary>"Call mom 18:30" is at 18:30 (tomorrow when that has passed); other text is in the chosen minutes.</summary>
    public static (string Text, DateTime Due) Parse(string text, int minutes, DateTime now)
    {
        text = text.Trim();
        var m = Regex.Match(text, @"\s(\d{1,2})[:.](\d{2})$");
        if (m.Success && int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) is int h and < 24 && int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) is int min and < 60)
        {
            var at = now.Date.AddHours(h).AddMinutes(min);
            return (text[..m.Index].Trim(), at > now ? at : at.AddDays(1));
        }
        return (text, now.AddMinutes(minutes));
    }

    public override void OnInput(string action, string text)
    {
        // The assistant's: an id of its own (so it can be taken back) and an exact local time.
        if (action.StartsWith("add-at:", StringComparison.Ordinal))
        {
            int bar = text.IndexOf('|');
            if (bar < 0 || !DateTime.TryParseExact(text[..bar], "yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) return;
            string about = text[(bar + 1)..].Trim();
            if (about.Length == 0) return;
            Context.SaveData(Write(Items.Append(new Reminder(action[7..], about.Length > 120 ? about[..120] : about, at))), "reminders");
            Render();
            return;
        }
        if (action != "add" || text.Trim().Length == 0) return;
        var (what, due) = Parse(text.Length > 120 ? text[..120] : text, _minutes, DateTime.Now);
        if (what.Length == 0) return;
        Context.SaveData(Write(Items.Append(new Reminder(Ui.NewId(), what, due))), "reminders");
        Render();
    }

    public override void OnAction(string action)
    {
        if (action.StartsWith("in:", StringComparison.Ordinal) && int.TryParse(action[3..], CultureInfo.InvariantCulture, out int m)) _minutes = m;
        else if (action.StartsWith("remove:", StringComparison.Ordinal)) Context.SaveData(Write(Items.Where(r => r.Id != action[7..])), "reminders");
        Render();
    }

    private string When(DateTime due)
    {
        var now = DateTime.Now;
        if (due.Date == now.Date) return due.ToString("t", CultureInfo.CurrentCulture);
        if (due.Date == now.Date.AddDays(1)) return T("Tomorrow ", "Yarın ") + due.ToString("t", CultureInfo.CurrentCulture);
        return due.ToString("ddd t", CultureInfo.CurrentCulture);
    }

    private void Render()
    {
        var items = Items;
        var next = items.FirstOrDefault();
        JsonObject view;
        double width;
        if (Context.Variant == "count" || Context.Globals.Compact)
        {
            view = View.Button(View.OpenPanel, View.Column(0, View.Glyph(0xEA8F, 16, items.Count > 0 ? "accent" : "dim"), View.Text(items.Count.ToString(CultureInfo.InvariantCulture), "caption")));
            width = 48;
        }
        else if (Context.Variant == "next")
        {
            view = View.Button(View.OpenPanel, View.Row(6, View.Glyph(0xEA8F, 14, "accent"), View.Lines(
                View.Text(next is null ? T("No reminders", "Hatırlatıcı yok") : Ui.Short(next.Text, 20), "body", next is null ? "dim" : "default"),
                next is null ? null : View.Text(When(next.Due), "caption", "dim"))));
            width = 150;
        }
        else
        {
            view = View.Button(View.OpenPanel, View.Column(0, [.. items.Take(2).Select(r => View.Row(6, View.Text(When(r.Due), "caption", "accent"), View.Text(Ui.Short(r.Text, 16), "caption"))),
                items.Count == 0 ? View.Text(T("No reminders", "Hatırlatıcı yok"), "caption", "dim") : null]));
            width = 160;
        }
        var rows = items.Take(10).Select(r => View.Row(8, View.Text(When(r.Due), "caption", "accent"), View.Text(Ui.Short(r.Text, 34), "body"), View.Button("remove:" + r.Id, View.Glyph(0xE711, 10, "dim"))));
        var panel = Ui.Panel(8, new JsonObject?[] { Ui.Header(T("Reminders", "Hatırlatıcılar"), items.Count == 0 ? T("Nothing to remember", "Hatırlanacak bir şey yok") : null) }
            .Concat(rows)
            .Append(View.Input("add", "", T("Remind me… (or end with 18:30)", "Hatırlat… (ya da sonuna 18:30 yazın)")))
            .Append(Ui.Chips(new[] { 15, 30, 60, 180 }.Select(m => Ui.Chip("in:" + m, m < 60 ? T($"in {m} min", $"{m} dk sonra") : T($"in {m / 60} h", $"{m / 60} sa sonra"), m == _minutes)))));
        Context.Show(view, width, panel);
    }
}

/// <summary>1.x's "calendar" (feeds: iCal links, one per line): the next events, the week in the panel.</summary>
public sealed class CalendarWidget : Widget
{
    private List<CalendarEntry> _events = [];
    private string? _error;

    public override void Start()
    {
        Render();
        Refresh();
        Context.Every(TimeSpan.FromMinutes(15), Refresh);
        Context.Every(TimeSpan.FromMinutes(1), Render);
    }

    private void Refresh()
    {
        var links = Calendars.Links(Context.Settings.GetString("feeds"));
        if (links.Count == 0)
        {
            _error = T("Add a calendar link (iCal) below", "Aşağıya bir takvim bağlantısı (iCal) ekleyin");
            Render();
            return;
        }
        Context.Run(() => Calendars.Upcoming(links, 7), events =>
        {
            _events = events;
            _error = null;
            Render();
        }, e =>
        {
            _error = T("The calendar couldn't be read", "Takvim okunamadı");
            Context.Log("calendar: " + e.Message);
            Render();
        });
    }

    public override void OnInput(string action, string text)
    {
        if (action != "feed" || Calendars.Links(text.Trim()) is not [string link]) return;
        var links = Calendars.Links(Context.Settings.GetString("feeds"));
        links.Add(link);
        Context.Settings["feeds"] = string.Join("\n", links.Distinct(StringComparer.OrdinalIgnoreCase).TakeLast(6));
        Context.SaveSettings();
        Refresh();
    }

    public override void OnAction(string action)
    {
        if (action.StartsWith("join:", StringComparison.Ordinal) && int.TryParse(action[5..], CultureInfo.InvariantCulture, out int i) && i >= 0 && i < _events.Count && _events[i].JoinUrl is { } url)
            Calendars.Open(url);
        else if (action == "clear")
        {
            Context.Settings["feeds"] = "";
            Context.SaveSettings();
            _events = [];
            Refresh();
        }
    }

    private string Day(DateTime d) => d.Date == DateTime.Today ? T("Today", "Bugün") : d.Date == DateTime.Today.AddDays(1) ? T("Tomorrow", "Yarın") : d.ToString("dddd d MMM", CultureInfo.CurrentCulture);

    private string Title(CalendarEntry e) => e.Title.Length > 0 ? e.Title : T("(No title)", "(Başlıksız)");

    private void Render()
    {
        var next = _events.FirstOrDefault(e => !e.AllDay && e.End > DateTime.Now) ?? _events.FirstOrDefault();
        JsonObject view;
        double width;
        var today = DateTime.Today;
        if (Context.Variant == "compact" || Context.Globals.Compact)
        {
            view = View.Button(View.OpenPanel, View.Column(0, View.Text(today.ToString("ddd", CultureInfo.CurrentCulture).ToUpper(CultureInfo.CurrentCulture), "caption", "accent"), View.Text(today.Day.ToString(CultureInfo.InvariantCulture), "title")));
            width = 48;
        }
        else
        {
            view = View.Button(View.OpenPanel, View.Row(8,
                View.Lines(View.Text(today.ToString("ddd", CultureInfo.CurrentCulture).ToUpper(CultureInfo.CurrentCulture), "caption", "accent"), View.Text(today.Day.ToString(CultureInfo.InvariantCulture), "title")),
                View.Lines(View.Text(next is null ? _error is null ? T("Nothing coming", "Yakında bir şey yok") : T("Calendar", "Takvim") : Ui.Short(Title(next), 22), "body", next is null ? "dim" : "default"),
                    View.Text(next is null ? _error ?? "" : next.AllDay ? Day(next.Start) : (next.Start.Date == today ? "" : Day(next.Start) + " ") + next.Start.ToString("t", CultureInfo.CurrentCulture), "caption", "dim"))));
            width = 190;
        }
        var lines = new List<JsonObject?> { Ui.Header(T("Calendar", "Takvim"), _error) };
        foreach (var group in _events.Take(14).GroupBy(e => e.Start.Date))
        {
            lines.Add(View.Text(Day(group.Key), "caption", "accent"));
            foreach (var e in group)
            {
                int index = _events.IndexOf(e);
                var row = View.Row(8, View.Text(e.AllDay ? T("All day", "Tüm gün") : e.Start.ToString("t", CultureInfo.CurrentCulture), "caption", "dim"), View.Text(Ui.Short(Title(e), 34), "body"),
                    e.JoinUrl is null ? null : View.Glyph(0xE714, 12, "accent"));
                lines.Add(e.JoinUrl is null ? row : View.Button("join:" + index, row));
            }
        }
        lines.Add(View.Input("feed", "", T("Paste an iCal link (Google, Outlook)", "Bir iCal bağlantısı yapıştırın (Google, Outlook)")));
        if (Calendars.Links(Context.Settings.GetString("feeds")).Count > 0) lines.Add(Ui.Chip("clear", T("Remove the links", "Bağlantıları kaldır"), false));
        Context.Show(view, width, Ui.Panel(8, lines));
    }
}

/// <summary>
/// 1.x's "meetings" (feeds, useCalendarFeeds): today's meetings from the Calendar widget's links and its own, the
/// time left in the one now or until the next, and its link to join.
/// </summary>
public sealed class MeetingsWidget : Widget
{
    private List<CalendarEntry> _events = [];
    private string? _error;

    private List<string> Links()
    {
        var links = Calendars.Links(Context.Settings.GetString("feeds"));
        if (Context.Settings.GetBool("useCalendarFeeds", true) && Context.SettingsOf("calendar") is { } calendar)
            links.AddRange(Calendars.Links(calendar.GetString("feeds")));
        return [.. links.Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    public override void Start()
    {
        Render();
        Refresh();
        Context.Every(TimeSpan.FromMinutes(10), Refresh);
        Context.Every(TimeSpan.FromSeconds(30), Render);
    }

    private void Refresh()
    {
        var links = Links();
        if (links.Count == 0)
        {
            _error = T("Add a calendar link, or a Calendar widget", "Bir takvim bağlantısı ya da Takvim widget'ı ekleyin");
            Render();
            return;
        }
        Context.Run(() => Calendars.Upcoming(links, 1), events =>
        {
            _events = [.. events.Where(e => !e.AllDay)];
            _error = null;
            Render();
        }, _ =>
        {
            _error = T("The calendar couldn't be read", "Takvim okunamadı");
            Render();
        });
    }

    public override void OnAction(string action)
    {
        if (action == "join" && Now(DateTime.Now) is { JoinUrl: { } url }) Calendars.Open(url);
        else if (action == "join-next" && _events.FirstOrDefault(e => e.Start > DateTime.Now) is { JoinUrl: { } next }) Calendars.Open(next);
    }

    public override void OnInput(string action, string text)
    {
        if (action != "feed" || Calendars.Links(text.Trim()) is not [string link]) return;
        Context.Settings["feeds"] = string.Join("\n", Calendars.Links(Context.Settings.GetString("feeds")).Append(link).Distinct(StringComparer.OrdinalIgnoreCase));
        Context.SaveSettings();
        Refresh();
    }

    private CalendarEntry? Now(DateTime now) => _events.FirstOrDefault(e => e.Start <= now && e.End > now);

    private void Render()
    {
        var now = DateTime.Now;
        var current = Now(now);
        var next = _events.FirstOrDefault(e => e.Start > now && e.Start.Date == now.Date);
        string title = current is not null ? Ui.Short(current.Title, 18) : next is not null ? Ui.Short(next.Title, 18) : _error is null ? T("No more meetings", "Toplantı kalmadı") : T("Meetings", "Toplantılar");
        string caption = current is not null ? T($"{Ui.Span(current.End - now, Context.Globals.Code)} left", $"{Ui.Span(current.End - now, Context.Globals.Code)} kaldı")
            : next is not null ? T($"in {Ui.Span(next.Start - now, Context.Globals.Code)}", $"{Ui.Span(next.Start - now, Context.Globals.Code)} sonra") : _error ?? "";
        double share = current is not null ? (now - current.Start) / (current.End - current.Start) : 0;
        string tone = current is not null ? "accent" : next is not null && next.Start - now < TimeSpan.FromMinutes(5) ? "warn" : "dim";
        bool canJoin = (current ?? next)?.JoinUrl is not null;
        JsonObject view;
        double width;
        if (Context.Globals.Compact)
        {
            view = View.Button(View.OpenPanel, View.Ring(share, 30, tone, View.Glyph(0xE8F1, 12, tone)));
            width = 44;
        }
        else if (Context.Variant == "timeline")
        {
            view = View.Button(View.OpenPanel, View.Column(2, View.Row(6, View.Text(title, "caption"), View.Text(caption, "caption", tone)), View.Bar(share, tone)));
            width = 180;
        }
        else
        {
            view = View.Row(8, View.Button(View.OpenPanel, View.Ring(share, 30, tone, View.Glyph(0xE8F1, 12, tone))),
                View.Button(View.OpenPanel, View.Lines(View.Text(title, "body"), View.Text(caption, "caption", tone))),
                canJoin ? View.Button(current is not null ? "join" : "join-next", View.Glyph(0xE714, 14, "accent")) : null);
            width = canJoin ? 190 : 160;
        }
        var rows = _events.Where(e => e.Start.Date == now.Date || e.Start < now.Date.AddDays(1)).Take(10).Select(e => View.Row(8,
            View.Text(e.Start.ToString("t", CultureInfo.CurrentCulture) + "–" + e.End.ToString("t", CultureInfo.CurrentCulture), "caption", e == current ? "accent" : e.End < now ? "dim" : "default"),
            View.Text(Ui.Short(e.Title, 30), "body", e.End < now ? "dim" : "default")));
        var panel = Ui.Panel(8, new JsonObject?[] { Ui.Header(T("Today's meetings", "Bugünün toplantıları"), _error) }
            .Concat(rows)
            .Append(canJoin ? Ui.Chip(current is not null ? "join" : "join-next", T("Join", "Katıl"), true) : null)
            .Append(View.Input("feed", "", T("Paste an iCal link", "Bir iCal bağlantısı yapıştırın"))));
        Context.Show(view, width, panel);
    }
}
