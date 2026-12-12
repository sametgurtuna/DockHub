using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CustomDock.Core;
using CustomDock.Dock;
using CustomDock.Services;

namespace CustomDock.Settings;

/// <summary>Settings › Focus and screen time.</summary>
public partial class SettingsWindow
{
    private void LoadFocus()
    {
        foreach (var minutes in new[] { 25, 50, 90, -1 })
            FocusLength.Items.Add(new ComboBoxItem { Content = AutomationText.FocusChoice(minutes), Tag = minutes });
        FocusLength.SelectedIndex = 0;
        FocusAppsBox.Text = FocusRules.JoinList(_config.FocusBlockedApps);
        FocusSitesBox.Text = FocusRules.JoinList(_config.FocusBlockedSites);

        FocusMode.Changed += RefreshFocusNow;
        void OnScreenTimeSetting(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(AppConfig.ScreenTime)) RefreshScreenTime();
        }
        _config.PropertyChanged += OnScreenTimeSetting;
        Closed += (_, _) => _config.PropertyChanged -= OnScreenTimeSetting;
        FocusPage.IsVisibleChanged += OnFocusPageVisible;
        Closed += (_, _) => FocusMode.Changed -= RefreshFocusNow;
        RefreshFocusNow();
    }

    private void OnFocusPageVisible(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (FocusPage.IsVisible) RefreshScreenTime();
    }

    private void RefreshFocusNow()
    {
        FocusNowButton.Content = L.T(FocusMode.Manual ? "End focus" : "Start focus");
        FocusLength.IsEnabled = !FocusMode.Manual;
        FocusNowRow.Description = FocusMode.Until is { } until
            ? L.T("Focusing until {0}.", until.ToString("t"))
            : FocusMode.Active ? L.T("Focusing.") : L.T("Also from the control center, the quick launcher, a shortcut or an automation. The notch shows the time left.");
    }

    private void OnFocusNowClick(object sender, RoutedEventArgs e)
    {
        if (FocusMode.Manual)
        {
            FocusMode.End();
            return;
        }
        int minutes = FocusLength.SelectedItem is ComboBoxItem { Tag: int m } ? m : 25;
        FocusMode.Begin(minutes > 0 ? TimeSpan.FromMinutes(minutes) : null);
    }

    private void OnFocusListsLostFocus(object sender, RoutedEventArgs e)
    {
        var apps = FocusRules.ParseList(FocusAppsBox.Text).Select(ProfileRules.NormalizeApp).Distinct().ToList();
        var sites = FocusRules.ParseList(FocusSitesBox.Text);
        if (!apps.SequenceEqual(_config.FocusBlockedApps ?? new())) _config.FocusBlockedApps = apps;
        if (!sites.SequenceEqual(_config.FocusBlockedSites ?? new())) _config.FocusBlockedSites = sites;
        FocusAppsBox.Text = FocusRules.JoinList(_config.FocusBlockedApps);
        FocusSitesBox.Text = FocusRules.JoinList(_config.FocusBlockedSites);
    }

    private void OnScreenTimeClearClick(object sender, RoutedEventArgs e)
    {
        if (ConfirmDialog.Show(L.T("Clear screen time?"), L.T("Everything counted so far on this PC is deleted."), "", this,
                new DialogButton("cancel", L.T("Cancel"), IsCancel: true),
                new DialogButton("clear", L.T("Clear"), DialogButtonKind.Primary)) != "clear")
            return;
        AppServices.ScreenTime.Clear();
        RefreshScreenTime();
    }

    /// <summary>Today's apps and the last seven days, as bars.</summary>
    private void RefreshScreenTime()
    {
        ScreenTimeReport.Children.Clear();
        if (!_config.ScreenTime) return;
        var log = AppServices.ScreenTime.Data;
        var today = DateTime.Today;

        ScreenTimeReport.Children.Add(ReportHeading(L.T("Today: {0}", Duration(log.Total(today))) +
            (log.Focus(today) > 0 ? " · " + L.T("{0} in focus", Duration(log.Focus(today))) : "")));
        var apps = log.Apps(today, today);
        if (apps.Count == 0)
        {
            ScreenTimeReport.Children.Add(Faint(L.T("Nothing yet today. Screen time counts from now on.")));
        }
        else
        {
            int max = apps[0].Seconds;
            foreach (var (app, seconds) in apps.Take(6)) ScreenTimeReport.Children.Add(Bar(log.NameOf(app), seconds, max, Duration(seconds)));
        }

        var week = log.Week(today);
        int weekTotal = week.Sum(d => d.Seconds), weekFocus = week.Sum(d => d.Focus);
        ScreenTimeReport.Children.Add(ReportHeading(L.T("Last 7 days: {0}", Duration(weekTotal)) +
            (weekFocus > 0 ? " · " + L.T("{0} in focus", Duration(weekFocus)) : "")));
        int weekMax = Math.Max(1, week.Max(d => d.Seconds));
        var culture = CultureInfo.CurrentUICulture;
        foreach (var (day, seconds, focus) in week)
        {
            string name = day == today ? L.T("Today") : culture.DateTimeFormat.GetAbbreviatedDayName(day.DayOfWeek);
            ScreenTimeReport.Children.Add(Bar(name, seconds, weekMax, Duration(seconds) + (focus > 0 ? " · " + L.T("{0} in focus", Duration(focus)) : "")));
        }
        var top = log.Apps(today.AddDays(-6), today).Take(3).Select(a => log.NameOf(a.App)).ToList();
        if (top.Count > 0) ScreenTimeReport.Children.Add(Faint(L.T("Most used this week: {0}", string.Join(", ", top))));
    }

    private static string Duration(int seconds)
    {
        if (seconds < 60) return L.T("under a minute");
        int minutes = seconds / 60;
        return minutes < 60 ? L.T("{0} min", minutes) : L.T("{0} h {1} min", minutes / 60, (minutes % 60).ToString("00", CultureInfo.InvariantCulture));
    }

    private static TextBlock ReportHeading(string text)
    {
        var block = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 14, 0, 6) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        return block;
    }

    private static TextBlock Faint(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 4, 0, 4) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
        return block;
    }

    private static FrameworkElement Bar(string label, int value, int max, string text)
    {
        var grid = new Grid { Margin = new Thickness(4, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });

        var name = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var track = new Border { Height = 8, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        track.SetResourceReference(Border.BackgroundProperty, "SubtleFillBrush");
        var fill = new Border { Height = 8, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left };
        fill.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        track.Child = fill;
        double share = max <= 0 ? 0 : Math.Clamp((double)value / max, 0, 1);
        track.SizeChanged += (_, e) => fill.Width = Math.Max(value > 0 ? 4 : 0, e.NewSize.Width * share);
        var amount = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        amount.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");

        Grid.SetColumn(track, 1);
        Grid.SetColumn(amount, 2);
        grid.Children.Add(name);
        grid.Children.Add(track);
        grid.Children.Add(amount);
        return grid;
    }

    private void OnFocusSoundClick(object sender, RoutedEventArgs e) => Dock.FocusSoundPicker.Show(sender as FrameworkElement);

    private void OnFocusStatsClick(object sender, RoutedEventArgs e) => Dock.FocusStatsWindow.Open();
}
