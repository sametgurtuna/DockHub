using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Protocol;
using DockHub.Core.Settings;

namespace DockHub.Widgets.BuiltIn;

/// <summary>The clock: time and date. Pressing it shows or hides the seconds (kept in its settings, as in 1.x).</summary>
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

    private bool Seconds => Context.Settings.GetBool("seconds", false);

    private void Render()
    {
        var now = DateTime.Now;
        string time = Format(now, Seconds, Context.Globals.TimeFormat, CultureInfo.CurrentCulture);
        string date = now.ToString("ddd d MMM", CultureInfo.CurrentCulture);
        bool compact = Context.Globals.Compact;
        JsonObject body = Context.Variant switch
        {
            // On a side edge: hours over minutes, as 1.x shows it there.
            "digital" or "" when compact => View.Column(0,
                View.Text(Hours(now, Context.Globals.TimeFormat, CultureInfo.CurrentCulture), "title"),
                View.Text(now.ToString("mm", CultureInfo.CurrentCulture), "title", "dim")),
            // The minute hand as a ring around the time: the dock's own look for "analog".
            "analog" => View.Ring(now.Minute / 60.0 + now.Second / 3600.0, 40, "accent", View.Text(Format(now, false, Context.Globals.TimeFormat, CultureInfo.CurrentCulture, hourOnly: true), "caption")),
            "calendar" => View.Column(0, View.Text(now.Day.ToString(CultureInfo.CurrentCulture), "title", "accent"), View.Text(now.ToString("ddd", CultureInfo.CurrentCulture), "caption", "dim")),
            _ => View.Column(0, View.Text(time, "title"), View.Text(date, "caption", "dim")),
        };
        double width = Context.Variant switch
        {
            _ when compact => 44,
            "analog" => 56,
            "calendar" => 56,
            _ => Math.Max(84, 18 + time.Length * 9.5),
        };
        Context.Show(View.Button("seconds", body), width);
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
