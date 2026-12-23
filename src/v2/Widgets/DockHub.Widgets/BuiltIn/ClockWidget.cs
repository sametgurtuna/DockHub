using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Protocol;
using DockHub.Core.Settings;

namespace DockHub.Widgets.BuiltIn;

/// <summary>The clock: time and date. A click opens 1.x's panel: the time with its seconds, the day and the time zone; a button there shows
/// or hides the seconds on the dock (kept in its settings, as in 1.x).</summary>
public sealed class ClockWidget : Widget
{
    /// <summary>A clock is checked every second whatever the power state; it is only sent when its text changes.</summary>
    public override void Start()
    {
        Render();
        Context.Every(TimeSpan.FromSeconds(1), Render, followsPower: false);
    }

    public override void OnAction(string action)
    {
        if (action != "seconds") return;
        Context.Settings["seconds"] = !Seconds;
        Context.SaveSettings();
        Render();
    }

    private bool _open;

    public override void OnPanel(bool open)
    {
        _open = open;
        Render();
    }

    private bool Seconds => Context.Settings.GetBool("seconds", false);

    private void Render()
    {
        var now = DateTime.Now;
        string time = Format(now, Seconds, Context.Globals.TimeFormat, CultureInfo.CurrentCulture);
        string date = now.ToString("ddd d MMM", CultureInfo.CurrentCulture);
        bool compact = Context.Globals.Compact;
        string dial = now.ToString(Seconds ? "HH:mm:ss" : "HH:mm", CultureInfo.InvariantCulture);
        JsonObject body = Context.Variant switch
        {
            // On a side edge: hours over minutes, as 1.x shows it there.
            "digital" when compact => View.Column(0,
                View.Text(Hours(now, Context.Globals.TimeFormat, CultureInfo.CurrentCulture), "title"),
                View.Text(now.ToString("mm", CultureInfo.CurrentCulture), "title", "dim")),
            "calendar" when compact => View.Column(0, View.Text(now.ToString("ddd", CultureInfo.CurrentCulture), "caption", "red"), View.Text(now.Day.ToString(CultureInfo.CurrentCulture), "title")),
            "calendar" => View.Row(12,
                View.Column(0, View.Text(now.ToString("ddd", CultureInfo.CurrentCulture).ToUpper(CultureInfo.CurrentCulture), "caption", "red"), View.Text(now.Day.ToString(CultureInfo.CurrentCulture), "title")),
                View.Lines(View.Text(now.ToString("dddd", CultureInfo.CurrentCulture), "body"), View.Text(now.ToString("MMMM yyyy", CultureInfo.CurrentCulture), "caption", "dim"))),
            "analog" when compact => View.Clock(dial, 40),
            "analog" or "" => View.Row(10, View.Clock(dial), View.Lines(View.Text(time, "title"), View.Text(date, "caption", "dim"))),
            _ => View.Column(0, View.Text(time, "title"), View.Text(date, "caption", "dim")),
        };
        double width = Context.Variant switch
        {
            _ when compact => 44,
            "analog" or "" => 118,
            "calendar" => 128,
            _ => Math.Max(84, 18 + time.Length * 9.5),
        };
        Context.Show(View.Button(View.OpenPanel, body), width, Panel(now));
    }

    /// <summary>The seconds run only while the panel is open, so a closed one sends nothing every second.</summary>
    private JsonObject Panel(DateTime now) => View.Column(12,
        View.Text(T("Clock", "Saat"), "caption", "dim"),
        View.Text(Format(now, _open || Seconds, Context.Globals.TimeFormat, CultureInfo.CurrentCulture), "huge"),
        View.Text(now.ToString("dddd, d MMMM yyyy", CultureInfo.CurrentCulture), "body"),
        View.Text(Zone(TimeZoneInfo.Local, now), "caption", "dim"),
        View.Button("seconds", View.Row(6, View.Glyph(Seconds ? Ui.Checked : Ui.Box, 13, Seconds ? "accent" : "dim"), View.Text(T("Show seconds", "Saniyeleri göster"), "caption"))));

    /// <summary>The time zone's first city and its distance from Greenwich ("Istanbul · GMT+03:00").</summary>
    public static string Zone(TimeZoneInfo zone, DateTime now)
    {
        var offset = zone.GetUtcOffset(now);
        string gmt = $"GMT{(offset >= TimeSpan.Zero ? "+" : "-")}{Math.Abs(offset.Hours):D2}:{Math.Abs(offset.Minutes):D2}";
        string name = zone.DisplayName;
        int end = name.IndexOf(')');
        string city = end >= 0 ? name[(end + 1)..].Split(',')[0].Trim() : "";
        return city.Length > 0 ? $"{city} · {gmt}" : gmt;
    }

    /// <summary>The hour alone, in the format's 12 or 24 hours.</summary>
    public static string Hours(DateTime time, string format, CultureInfo culture)
    {
        bool twelve = format == "TwelveHour" || (format != "TwentyFourHour" && culture.DateTimeFormat.ShortTimePattern.Contains('h'));
        return time.ToString(twelve ? "%h" : "HH", culture);
    }

    /// <summary>"System" follows Windows' own format; the other two are fixed (1.x's TimeFormat values).</summary>
    public static string Format(DateTime time, bool seconds, string format, CultureInfo culture, bool hourOnly = false)
    {
        if (hourOnly)
        {
            bool twelve = format == "TwelveHour" || (format != "TwentyFourHour" && culture.DateTimeFormat.ShortTimePattern.Contains('h'));
            return time.ToString(twelve ? "h:mm" : "HH:mm", culture);
        }
        return format switch
        {
            "TwentyFourHour" => time.ToString(seconds ? "HH:mm:ss" : "HH:mm", culture),
            "TwelveHour" => time.ToString(seconds ? "h:mm:ss tt" : "h:mm tt", culture),
            _ => time.ToString(seconds ? culture.DateTimeFormat.LongTimePattern : culture.DateTimeFormat.ShortTimePattern, culture),
        };
    }
}
