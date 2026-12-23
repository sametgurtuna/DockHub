using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Protocol;
using DockHub.Core.Settings;

namespace DockHub.Widgets.BuiltIn;

/// <summary>How much of the day, week, month or year has gone (1.x's "time-progress", its mode in settings).</summary>
public sealed class TimeProgressWidget : Widget
{
    private static readonly string[] Modes = ["Day", "Week", "Month", "Year"];

    private string Mode => Context.Settings.GetString("mode") is { } m && Modes.Contains(m) ? m : "Day";

    public override void Start()
    {
        Render();
        Context.Every(TimeSpan.FromMinutes(1), Render);
    }

    public override void OnAction(string action)
    {
        if (!action.StartsWith("mode:", StringComparison.Ordinal) || !Modes.Contains(action[5..])) return;
        Context.Settings["mode"] = action[5..];
        Context.SaveSettings();
        Render();
    }

    /// <summary>The share gone and what is left of the span.</summary>
    public static (double Share, TimeSpan Left) Progress(string mode, DateTime now)
    {
        DateTime start = mode switch
        {
            "Week" => now.Date.AddDays(-(((int)now.DayOfWeek + 6) % 7)),
            "Month" => new DateTime(now.Year, now.Month, 1),
            "Year" => new DateTime(now.Year, 1, 1),
            _ => now.Date,
        };
        DateTime end = mode switch
        {
            "Week" => start.AddDays(7),
            "Month" => start.AddMonths(1),
            "Year" => start.AddYears(1),
            _ => start.AddDays(1),
        };
        return ((now - start) / (end - start), end - now);
    }

    private string Name(string mode) => mode switch
    {
        "Week" => T("Week", "Hafta"),
        "Month" => T("Month", "Ay"),
        "Year" => T("Year", "Yıl"),
        _ => T("Day", "Gün"),
    };

    private void Render()
    {
        var now = DateTime.Now;
        var (share, _) = Progress(Mode, now);
        var view = Context.Variant == "ring" || Context.Globals.Compact
            ? View.Button(View.OpenPanel, View.Ring(share, 36, "accent", View.Text(Ui.Percent(share), "caption")))
            : View.Button(View.OpenPanel, View.Column(3, View.Row(6, View.Text(Name(Mode), "caption", "dim"), View.Text(Ui.Percent(share), "caption")), View.Bar(share)));
        var rows = Modes.Select(mode =>
        {
            var (s, left) = Progress(mode, now);
            return View.Button("mode:" + mode, Ui.Panel(3,
                View.Row(8, View.Text(Name(mode), "body", mode == Mode ? "accent" : "default"), View.Text(Ui.Percent(s), "body"),
                    View.Text(T($"{Ui.Span(left, Context.Globals.Code)} left", $"{Ui.Span(left, "tr")} kaldı"), "caption", "dim")),
                View.Bar(s, mode == Mode ? "accent" : "dim")));
        });
        var panel = Ui.Panel(8, new[] { Ui.Header(T("Time progress", "Zaman ilerlemesi"), T("Pick what the widget shows", "Widget'ın göstereceğini seçin")) }.Concat(rows));
        Context.Show(view, Context.Variant == "ring" || Context.Globals.Compact ? 48 : 96, panel);
    }
}

/// <summary>How long Windows has been running, and since when.</summary>
public sealed class UptimeWidget : Widget
{
    public override void Start()
    {
        Render();
        Context.Every(TimeSpan.FromMinutes(1), Render);
    }

    private void Render()
    {
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        var since = DateTime.Now - up;
        string shortText = up.TotalDays >= 1 ? $"{(int)up.TotalDays}{T("d", "g")} {up.Hours}{T("h", "sa")}" : $"{(int)up.TotalHours}{T("h", "sa")} {up.Minutes}{T("m", "dk")}";
        var view = Context.Globals.Compact
            ? View.Button(View.OpenPanel, View.Column(0, View.Glyph(Ui.ClockIcon, 14, "accent"), View.Text(shortText.Split(' ')[0], "caption")))
            : Context.Variant == "details"
                ? View.Button(View.OpenPanel, View.Column(0, View.Text(shortText, "title"), View.Text(T("Uptime", "Açık kalma"), "caption", "dim")))
                : View.Button(View.OpenPanel, View.Row(6, View.Glyph(Ui.ClockIcon, 14, "accent"), View.Text(shortText, "body")));
        var panel = Ui.Panel(8,
            Ui.Header(T("Uptime", "Açık kalma süresi")),
            View.Text(shortText, "display"),
            View.Text(T($"Up for {Ui.Span(up, Context.Globals.Code)}", $"{Ui.Span(up, "tr")} süredir açık"), "body"),
            View.Text(T("Since ", "Açılış: ") + since.ToString("g", CultureInfo.CurrentCulture), "caption", "dim"),
            up.TotalDays >= 7 ? View.Text(T("A restart now and then keeps Windows quick.", "Arada bir yeniden başlatmak Windows'u hızlı tutar."), "caption", "warn") : null);
        Context.Show(view, Context.Globals.Compact ? 44 : Context.Variant == "details" ? 84 : 92, panel);
    }
}

/// <summary>
/// Clocks in other cities (1.x's "world-clock": cities [{ label, timeZoneId }] and use24Hour in settings). The panel
/// adds a city by name and removes one.
/// </summary>
public sealed class WorldClockWidget : Widget
{
    /// <summary>1.x's list of cities to add by name.</summary>
    public static readonly (string Label, string Zone)[] Popular =
    [
        ("Istanbul", "Turkey Standard Time"), ("London", "GMT Standard Time"), ("Berlin", "W. Europe Standard Time"),
        ("Paris", "Romance Standard Time"), ("Amsterdam", "W. Europe Standard Time"), ("Moscow", "Russian Standard Time"),
        ("Baku", "Azerbaijan Standard Time"), ("Dubai", "Arabian Standard Time"), ("New Delhi", "India Standard Time"),
        ("Singapore", "Singapore Standard Time"), ("Beijing", "China Standard Time"), ("Tokyo", "Tokyo Standard Time"),
        ("Seoul", "Korea Standard Time"), ("Sydney", "AUS Eastern Standard Time"), ("São Paulo", "E. South America Standard Time"),
        ("New York", "Eastern Standard Time"), ("Toronto", "Eastern Standard Time"), ("Chicago", "Central Standard Time"),
        ("San Francisco", "Pacific Standard Time"), ("Los Angeles", "Pacific Standard Time"), ("Honolulu", "Hawaiian Standard Time"),
        ("Ankara", "Turkey Standard Time"), ("Madrid", "Romance Standard Time"), ("Rome", "W. Europe Standard Time"),
        ("Cairo", "Egypt Standard Time"), ("Hong Kong", "China Standard Time"), ("Mexico City", "Central Standard Time (Mexico)"),
        ("UTC", "UTC"),
    ];

    private static readonly (string Label, string Zone)[] Defaults = [("London", "GMT Standard Time"), ("New York", "Eastern Standard Time"), ("Tokyo", "Tokyo Standard Time")];

    public override void Start()
    {
        Render();
        Context.Every(TimeSpan.FromSeconds(15), Render);
    }

    private List<(string Label, string Zone)> Cities()
    {
        if (Context.Settings["cities"] is not JsonArray list) return [.. Defaults];
        return [.. list.OfType<JsonObject>().Select(c => (Ui.Str(c, "label") ?? "", Ui.Str(c, "timeZoneId") ?? "UTC")).Where(c => c.Item1.Length > 0)];
    }

    private void Save(List<(string Label, string Zone)> cities)
    {
        Context.Settings["cities"] = new JsonArray([.. cities.Select(c => (JsonNode)new JsonObject { ["label"] = c.Label, ["timeZoneId"] = c.Zone })]);
        Context.SaveSettings();
    }

    public override void OnAction(string action)
    {
        if (action == "24h")
        {
            Context.Settings["use24Hour"] = !Context.Settings.GetBool("use24Hour", true);
            Context.SaveSettings();
        }
        else if (action.StartsWith("remove:", StringComparison.Ordinal) && int.TryParse(action[7..], CultureInfo.InvariantCulture, out int i))
        {
            var cities = Cities();
            if (i >= 0 && i < cities.Count)
            {
                cities.RemoveAt(i);
                Save(cities);
            }
        }
        Render();
    }

    public override void OnInput(string action, string text)
    {
        if (action != "add" || Find(text.Trim()) is not { } city) return;
        var cities = Cities();
        if (cities.Count >= 8) cities.RemoveAt(0);
        cities.Add(city);
        Save(cities);
        Render();
    }

    /// <summary>A city from the list by name, or a time zone by its id or the name Windows gives it.</summary>
    public static (string Label, string Zone)? Find(string text)
    {
        if (text.Length == 0) return null;
        foreach (var city in Popular)
            if (city.Label.Equals(text, StringComparison.OrdinalIgnoreCase)) return city;
        foreach (var city in Popular)
            if (city.Label.StartsWith(text, StringComparison.OrdinalIgnoreCase)) return city;
        if (Zone(text) is not null) return (text, text);
        var zone = TimeZoneInfo.GetSystemTimeZones().FirstOrDefault(z =>
            z.DisplayName.Contains(text, StringComparison.OrdinalIgnoreCase) || z.Id.Contains(text, StringComparison.OrdinalIgnoreCase));
        return zone is null ? null : (Ui.Short(char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..], 24), zone.Id);
    }

    public static TimeZoneInfo? Zone(string id)
        => TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : null;

    private void Render()
    {
        var cities = Cities();
        bool h24 = Context.Settings.GetBool("use24Hour", true);
        var now = DateTime.UtcNow;
        var times = cities.Select(c =>
        {
            var zone = Zone(c.Zone);
            var local = zone is null ? now : TimeZoneInfo.ConvertTimeFromUtc(now, zone);
            return (c.Label, Time: local, Text: local.ToString(h24 ? "HH:mm" : "h:mm tt", CultureInfo.CurrentCulture), Known: zone is not null);
        }).ToList();

        JsonObject view;
        double width;
        if (times.Count == 0)
        {
            view = View.Button(View.OpenPanel, View.Glyph(Ui.Globe, 18, "accent"));
            width = 44;
        }
        else if (Context.Globals.Compact)
        {
            view = View.Button(View.OpenPanel, View.Column(0, View.Text(times[0].Text.Split(' ')[0], "body"), View.Text(Ui.Short(times[0].Label, 6), "caption", "dim")));
            width = 44;
        }
        else if (Context.Variant == "multi")
        {
            var shown = times.Take(3).ToList();
            view = View.Button(View.OpenPanel, View.Row(10, [.. shown.Select(t => View.Column(0, View.Text(t.Text, "body"), View.Text(Ui.Short(t.Label, 10), "caption", "dim")))]));
            width = 16 + shown.Sum(t => Math.Max(44, Math.Max(t.Text.Length, Math.Min(10, t.Label.Length)) * 7.5)) + (shown.Count - 1) * 10;
        }
        else
        {
            view = View.Button(View.OpenPanel, View.Column(0, View.Text(times[0].Text, "title"), View.Text(Ui.Short(times[0].Label, 14), "caption", "dim")));
            width = Math.Max(84, 18 + times[0].Text.Length * 9.5);
        }

        var local = DateTime.Now;
        var rows = times.Select((t, i) =>
        {
            int days = (t.Time.Date - local.Date).Days;
            var offset = t.Time - local;
            string diff = Math.Abs(offset.TotalMinutes) < 1 ? T("Same as here", "Buradaki gibi")
                : (offset > TimeSpan.Zero ? "+" : "−") + Math.Abs(offset.TotalHours).ToString("0.#", CultureInfo.CurrentCulture) + T(" h", " sa");
            if (days != 0) diff += ", " + (days > 0 ? T("tomorrow", "yarın") : T("yesterday", "dün"));
            return View.Row(12,
                Ui.Panel(0, View.Text(t.Label, "body"), View.Text(t.Known ? diff : T("Unknown time zone", "Bilinmeyen saat dilimi"), "caption", t.Known ? "dim" : "warn")),
                View.Text(t.Text, "title"),
                View.Button("remove:" + i, View.Glyph(Ui.Close, 12, "dim")));
        });
        var panel = Ui.Panel(8, new JsonObject?[] { Ui.Header(T("World clock", "Dünya saati")) }
            .Concat(rows)
            .Append(View.Input("add", "", T("Add a city, e.g. Tokyo", "Şehir ekle, ör. Tokyo")))
            .Append(Ui.Action("24h", h24 ? Ui.Checked : Ui.Box, T("24-hour clock", "24 saat"), h24 ? "accent" : "default")));
        Context.Show(view, width, panel);
    }
}
