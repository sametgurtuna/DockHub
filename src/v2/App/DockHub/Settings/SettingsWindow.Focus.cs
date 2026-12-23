using System.Globalization;
using DockHub.Automations;
using DockHub.Core.Automations;
using DockHub.Core.Design;
using DockHub.Core.Focus;
using DockHub.Focus;
using DockHub.UI.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DockHub.Settings;

/// <summary>1.x's Settings › Focus and screen time, with the focus statistics on the page itself.</summary>
internal sealed partial class SettingsWindow
{
    private int _focusLength = 25;
    private bool _clearAsked;

    private void FocusPage(StackPanel p)
    {
        WatchRoutines();
        var focus = _host.Focus;
        p.Children.Add(Header(Strings.L("Focus and screen time")));

        var now = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (!focus.Manual)
            now.Children.Add(Choice(_focusLength, new[] { 25, 50, 90, -1 }.Select(n => (n, AutomationText.FocusChoice(n))).ToArray(), n => _focusLength = n, 190));
        now.Children.Add(focus.Manual ? Button(Strings.L("End focus"), focus.End)
            : _kit.Pill(Strings.L("Start focus"), () => focus.Begin(_focusLength > 0 ? TimeSpan.FromMinutes(_focusLength) : null), accent: true));
        p.Children.Add(Row(Strings.L("Focus now"), focus.Until is { } until ? Strings.L("Focusing until {0}.", until.ToString("t"))
            : focus.Active ? Strings.L("Focusing.") : Strings.L("Also from the control center, the Start menu's search, a shortcut or an automation."), now));
        if (focus.LastPaused is { } paused)
            p.Children.Add(Row(Strings.L("Paused for focus"), paused, Button(Strings.L("Allow for 5 minutes"), () => focus.Allow(paused))));
        p.Children.Add(Row(Strings.L("Focus with the focus timer"), Strings.L("Every focus session of a Focus timer widget turns focus mode on until its break."),
            Toggle(Shared.FocusModeWithTimer, on => Shared.FocusModeWithTimer = on)));
        p.Children.Add(Row(Strings.L("Pause these apps"),
            Strings.L("Executable names, separated by commas, for example discord, steam. Their windows are minimized when they come to the front."),
            TextField(FocusRules.JoinList(Shared.FocusBlockedApps), v => Shared.FocusBlockedApps = FocusRules.ParseList(v).Select(AppRules.NormalizeApp).Distinct().ToArray())));
        p.Children.Add(Row(Strings.L("Pause these sites"),
            Strings.L("Words of the site's name as browsers show it in the tab title, for example YouTube, Reddit, Instagram. A browser showing one is minimized."),
            TextField(FocusRules.JoinList(Shared.FocusBlockedSites), v => Shared.FocusBlockedSites = FocusRules.ParseList(v).ToArray())));
        p.Children.Add(Row(Strings.L("Hold notifications"),
            Strings.L("What the notch would show (other apps' notifications, device notices) waits until focus ends, then the notch lists it. Alarms and reminders still ring. Windows' own notifications follow Do Not Disturb."),
            Toggle(!Shared.FocusKeepNotifications, on => Shared.FocusKeepNotifications = !on)));
        p.Children.Add(Row(Strings.L("Hide the dock while focusing"), Strings.L("The dock waits at its edge, like auto-hide, and comes back when focus ends."),
            Toggle(Shared.FocusHideDock, on => Shared.FocusHideDock = on)));

        p.Children.Add(_kit.Heading(Strings.L("Focus sound")));
        var sounds = focus.Sounds;
        var play = Button(sounds.Playing == FocusSound.None ? Strings.L("Play") : Strings.L("Stop"), sounds.Toggle);
        var pick = Choice(Shared.FocusSound, FocusSounds.All.Prepend(FocusSound.None).Select(s => (s, FocusSounds.Name(s))).ToArray(), v => Shared.FocusSound = v, 170);
        p.Children.Add(Row(Strings.L("Focus sound"), Strings.L("White noise, rain, a café or a forest, made by DockHub as it plays, so it never repeats."),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { pick, play } }));
        p.Children.Add(Row(Strings.L("Volume"), null, Slider(Shared.FocusSoundVolume, 5, 100, 5, v => $"{v:0}%", v => Shared.FocusSoundVolume = (int)v)));
        p.Children.Add(Row(Strings.L("Play with every focus"), Strings.L("The chosen sound fades in when focus starts and out when it ends. It waits while music plays."),
            Toggle(!Shared.FocusSoundManual, on => Shared.FocusSoundManual = !on)));

        p.Children.Add(_kit.Heading(Strings.L("Focus statistics")));
        Statistics(p, focus.Stats.Sessions);

        p.Children.Add(_kit.Heading(Strings.L("Screen time")));
        p.Children.Add(Row(Strings.L("Screen time"),
            Strings.L("Counts how long each app is in front while you use the PC, and your time in focus. Stays on this PC (screen-time.json), is never synced or sent anywhere, and is kept for 60 days."),
            Toggle(Shared.ScreenTime, on =>
            {
                Shared.ScreenTime = on;
                _host.Ui.TryEnqueue(Build);
            })));
        if (Shared.ScreenTime) ScreenTimeReport(p);
    }

    private void Statistics(StackPanel p, IReadOnlyList<FocusSession> sessions)
    {
        var today = DateTime.Now;
        int goal = Shared.FocusWeeklyGoal;
        double week = FocusStatsMath.WeekMinutes(sessions, today, FocusStats.FirstDay);
        p.Children.Add(Row(Strings.L("Weekly goal"), Strings.L("{0} of {1} this week", FocusStats.Duration(week), FocusStats.Duration(goal)),
            Choice(goal, new[] { 60, 120, 180, 300, 420, 600, 900, 1200 }.Append(goal).Distinct().Order().Select(m => (m, FocusStats.Duration(m))).ToArray(), v =>
            {
                Shared.FocusWeeklyGoal = v;
                _host.Ui.TryEnqueue(Build);
            }, 130)));
        int streak = FocusStatsMath.Streak(sessions, today), longest = FocusStatsMath.LongestStreak(sessions);
        var report = new StackPanel { Spacing = 4 };
        report.Children.Add(_kit.Text(Strings.L("Days in a row: {0} · longest: {1}", streak, longest), strong: true));
        var weeks = FocusStatsMath.Weeks(sessions, today, FocusStats.FirstDay);
        double most = Math.Max(goal, weeks.Max(w => w.Minutes));
        foreach (var (start, minutes) in weeks)
            report.Children.Add(Bar(start.ToString("d MMM", CultureInfo.CurrentUICulture), minutes, most, FocusStats.Duration(minutes)));
        p.Children.Add(_kit.Card(report, Spacing.L));
    }

    /// <summary>Today's apps and the last seven days, as bars.</summary>
    private void ScreenTimeReport(StackPanel p)
    {
        var log = _host.ScreenTime.Data;
        var today = DateTime.Today;
        var report = new StackPanel { Spacing = 4 };
        string InFocus(int seconds) => seconds > 0 ? " · " + Strings.L("{0} in focus", Span(seconds)) : "";
        report.Children.Add(_kit.Text(Strings.L("Today: {0}", Span(log.Total(today))) + InFocus(log.Focus(today)), strong: true));
        var apps = log.Apps(today, today);
        if (apps.Count == 0) report.Children.Add(_kit.Note(Strings.L("Nothing yet today. Screen time counts from now on.")));
        foreach (var (app, seconds) in apps.Take(6)) report.Children.Add(Bar(log.NameOf(app), seconds, apps[0].Seconds, Span(seconds)));

        var week = log.Week(today);
        var heading = _kit.Text(Strings.L("Last 7 days: {0}", Span(week.Sum(d => d.Seconds))) + InFocus(week.Sum(d => d.Focus)), strong: true);
        heading.Margin = new Thickness(0, 10, 0, 0);
        report.Children.Add(heading);
        int most = Math.Max(1, week.Max(d => d.Seconds));
        foreach (var (day, seconds, inFocus) in week)
            report.Children.Add(Bar(day == today ? Strings.L("Today") : day.ToString("ddd", CultureInfo.CurrentUICulture), seconds, most, Span(seconds) + InFocus(inFocus)));
        p.Children.Add(_kit.Card(report, Spacing.L));
        p.Children.Add(Row(Strings.L("Clear screen time?"), Strings.L("Everything counted so far on this PC is deleted."),
            Button(_clearAsked ? Strings.L("Yes, delete it") : Strings.L("Clear"), () =>
            {
                if (_clearAsked) _host.ScreenTime.Clear();
                _clearAsked = !_clearAsked;
                Build();
            })));
    }

    private static string Span(int seconds) => seconds < 60 ? Strings.L("under a minute") : FocusStats.Duration(seconds / 60);

    private Grid Bar(string label, double value, double most, string text)
    {
        var palette = _kit.Palette;
        var grid = new Grid { ColumnSpacing = 12, Height = 22 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        double share = most <= 0 ? 0 : Math.Clamp(value / most, 0, 1);
        // Two star columns share the track: no size has to be measured.
        var track = new Grid { Height = 8, CornerRadius = new CornerRadius(4), Background = Brushes.Of(palette.Track), VerticalAlignment = VerticalAlignment.Center };
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - share, GridUnitType.Star) });
        track.Children.Add(new Border { CornerRadius = new CornerRadius(4), Background = Brushes.Of(palette.Accent) });
        var amount = _kit.Text(text, TypeRamp.Caption, palette.TextDim);
        Grid.SetColumn(track, 1);
        Grid.SetColumn(amount, 2);
        grid.Children.Add(_kit.Text(label));
        grid.Children.Add(track);
        grid.Children.Add(amount);
        return grid;
    }
}
