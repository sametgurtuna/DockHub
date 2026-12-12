using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Services;

namespace CustomDock.Dock;

/// <summary>
/// Focus statistics: this week against the weekly goal, the streak of days in a row, today, the last 8 weeks and the
/// hours of the day you focus at. Opened from Settings › Focus, the control center and a celebration in the notch.
/// </summary>
public sealed class FocusStatsWindow : Window
{
    private static readonly int[] GoalHours = { 1, 2, 3, 4, 5, 6, 8, 10, 12, 15, 20, 25, 30, 40 };
    private static FocusStatsWindow? s_open;

    private readonly Brush _textPrimary, _textSecondary, _surface, _border, _accent, _green, _grid;
    private readonly StackPanel _body = new() { Margin = new Thickness(26, 6, 26, 8) };
    private readonly Canvas _weeksChart = new() { Height = 130, ClipToBounds = true };
    private readonly Canvas _hoursChart = new() { Height = 90, ClipToBounds = true };
    private List<(DateTime Start, double Minutes)> _weeks = new();
    private double[] _hours = new double[24];

    public static void Open()
    {
        if (s_open is not null)
        {
            s_open.Activate();
            return;
        }
        s_open = new FocusStatsWindow();
        s_open.Closed += (_, _) => s_open = null;
        s_open.Show();
        s_open.Activate();
    }

    private FocusStatsWindow()
    {
        Title = L.T("Focus statistics");
        Width = 640;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = Application.Current.TryFindResource("UiFont") as FontFamily ?? new FontFamily("Segoe UI Variable Text, Segoe UI");

        Brush Find(string key, Color fallback) => Application.Current.TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);
        Background = Find("WindowBackgroundBrush", Color.FromRgb(30, 30, 34));
        _textPrimary = Find("TextPrimaryBrush", Colors.White);
        _textSecondary = Find("TextSecondaryBrush", Color.FromRgb(170, 170, 175));
        _surface = Find("SurfaceBrush", Color.FromRgb(42, 42, 48));
        _border = Find("SurfaceBorderBrush", Color.FromRgb(65, 65, 75));
        _accent = Find("AccentBlueBrush", Color.FromRgb(0, 120, 215));
        _green = Find("AccentGreenBrush", Color.FromRgb(48, 209, 88));
        _grid = Find("SeparatorBrush", Color.FromArgb(60, 128, 128, 128));
        var iconFont = Application.Current.TryFindResource("IconFont") as FontFamily ?? new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        var root = new StackPanel();
        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(26, 22, 26, 10) };
        header.Children.Add(new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Background = _accent, Margin = new Thickness(0, 0, 14, 0),
            Child = new TextBlock
            {
                Text = "", FontFamily = iconFont, FontSize = 18, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        });
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = L.T("Focus statistics"), FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = _textPrimary });
        titles.Children.Add(new TextBlock { Text = L.T("Focus mode and focus timer sessions, kept on this PC only."), FontSize = 12.5, Foreground = _textSecondary });
        header.Children.Add(titles);
        root.Children.Add(header);
        root.Children.Add(_body);

        var close = new Button
        {
            Content = L.T("Close"), MinWidth = 90, Height = 32, Margin = new Thickness(26, 4, 26, 20), HorizontalAlignment = HorizontalAlignment.Right,
            IsCancel = true, IsDefault = true, Cursor = Cursors.Hand,
        };
        Ui.SetCornerRadius(close, new CornerRadius(6));
        close.Click += (_, _) => Close();
        root.Children.Add(close);
        Content = root;

        _weeksChart.SizeChanged += (_, _) => DrawWeeks();
        _hoursChart.SizeChanged += (_, _) => DrawHours();
        FocusStats.Changed += OnChanged;
        AppServices.Config.PropertyChanged += OnConfigChanged;
        Closed += (_, _) =>
        {
            FocusStats.Changed -= OnChanged;
            AppServices.Config.PropertyChanged -= OnConfigChanged;
        };
        Render();
    }

    private void OnChanged() => Dispatcher.BeginInvoke(Render);

    private void OnConfigChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppConfig.FocusWeeklyGoal)) Dispatcher.BeginInvoke(Render);
    }

    private void Render()
    {
        _body.Children.Clear();
        var now = DateTime.Now;
        var sessions = FocusStats.Sessions;
        double goal = AppServices.Config.FocusGoalMinutes;
        double week = FocusStatsMath.WeekMinutes(sessions, now, FocusStats.FirstDay);
        int streak = FocusStatsMath.Streak(sessions, now);
        int longest = Math.Max(streak, FocusStatsMath.LongestStreak(sessions));
        double today = FocusStatsMath.ByDay(sessions).GetValueOrDefault(now.Date);

        var stats = new Grid();
        for (int i = 0; i < 3; i++) stats.ColumnDefinitions.Add(new ColumnDefinition());
        AddStat(stats, 0, L.T("This week"), Format(week), L.T("Goal: {0}", Format(goal)));
        AddStat(stats, 1, L.T("Streak"), streak == 1 ? L.T("1 day") : L.T("{0} days", streak), L.T("Longest: {0}", longest == 1 ? L.T("1 day") : L.T("{0} days", longest)));
        AddStat(stats, 2, L.T("Today"), Format(today), today >= FocusStatsMath.StreakMinutes ? L.T("The streak goes on") : L.T("{0} more for the streak", Format(FocusStatsMath.StreakMinutes - today)));
        _body.Children.Add(stats);

        // Progress to the weekly goal.
        double share = goal > 0 ? Math.Clamp(week / goal, 0, 1) : 0;
        var bar = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        bar.Children.Add(new Border { Height = 8, CornerRadius = new CornerRadius(4), Background = _surface });
        var fill = new Border { Height = 8, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, Background = share >= 1 ? _green : _accent };
        bar.Children.Add(fill);
        bar.SizeChanged += (_, _) => fill.Width = Math.Max(share > 0 ? 8 : 0, bar.ActualWidth * share);
        _body.Children.Add(bar);

        // The goal itself.
        var goalRow = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var goalText = Caption(share >= 1 ? L.T("Goal reached this week.") : L.T("{0} to go this week.", Format(goal - week)));
        goalText.VerticalAlignment = VerticalAlignment.Center;
        var picker = new ComboBox { MinWidth = 120, VerticalAlignment = VerticalAlignment.Center };
        int current = (int)Math.Round(goal / 60.0);
        foreach (int hours in GoalHours.Union(new[] { Math.Max(1, current) }).Order())
            picker.Items.Add(new ComboBoxItem { Content = L.T("{0} h a week", hours), Tag = hours, IsSelected = hours == current });
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedItem is ComboBoxItem { Tag: int hours }) AppServices.Config.FocusWeeklyGoal = hours * 60;
        };
        var goalLabel = new TextBlock { Text = L.T("Weekly goal"), Foreground = _textPrimary, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        DockPanel.SetDock(picker, System.Windows.Controls.Dock.Right);
        DockPanel.SetDock(goalLabel, System.Windows.Controls.Dock.Right);
        goalRow.Children.Add(picker);
        goalRow.Children.Add(goalLabel);
        goalRow.Children.Add(goalText);
        _body.Children.Add(goalRow);

        _weeks = FocusStatsMath.Weeks(sessions, now, FocusStats.FirstDay);
        _hours = FocusStatsMath.Hours(sessions.Where(s => s.Start >= now.AddDays(-30)));
        _body.Children.Add(Heading(L.T("The last 8 weeks")));
        _body.Children.Add(ChartCard(_weeksChart));
        _body.Children.Add(Heading(L.T("When you focus (last 30 days)")));
        if (_hours.Sum() < 1)
            _body.Children.Add(Caption(L.T("Start a focus from the control center, the quick launcher or the focus timer widget, and it shows up here.")));
        else
            _body.Children.Add(ChartCard(_hoursChart));
        DrawWeeks();
        DrawHours();
    }

    private void DrawWeeks()
    {
        _weeksChart.Children.Clear();
        double width = _weeksChart.ActualWidth, height = _weeksChart.ActualHeight;
        if (width <= 0 || height <= 0 || _weeks.Count == 0) return;
        const double labels = 16, top = 14;
        double goal = AppServices.Config.FocusGoalMinutes;
        double max = Math.Max(goal * 1.15, _weeks.Max(w => w.Minutes) * 1.05);
        double plot = height - labels - top;
        double Y(double minutes) => top + plot * (1 - minutes / max);
        double slot = width / _weeks.Count, barWidth = Math.Min(38, slot * 0.6);

        double goalY = Y(goal);
        _weeksChart.Children.Add(new Line { X1 = 0, X2 = width, Y1 = goalY, Y2 = goalY, Stroke = _green, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 3 } });
        var goalLabel = new TextBlock { Text = L.T("Goal"), FontSize = 10, Foreground = _green };
        Canvas.SetLeft(goalLabel, 2);
        Canvas.SetTop(goalLabel, Math.Max(0, goalY - 14));
        _weeksChart.Children.Add(goalLabel);

        for (int i = 0; i < _weeks.Count; i++)
        {
            var (start, minutes) = _weeks[i];
            double x = slot * i + (slot - barWidth) / 2;
            double y = Y(minutes);
            var bar = new Rectangle
            {
                Width = barWidth, Height = Math.Max(minutes > 0 ? 3 : 1, height - labels - y), RadiusX = 4, RadiusY = 4,
                Fill = minutes >= goal ? _green : _accent, Opacity = i == _weeks.Count - 1 ? 1 : 0.75,
                ToolTip = $"{start.ToString("d MMM", CultureInfo.CurrentCulture)}: {Format(minutes)}",
            };
            Canvas.SetLeft(bar, x);
            Canvas.SetTop(bar, height - labels - bar.Height);
            _weeksChart.Children.Add(bar);
            var label = new TextBlock
            {
                Text = i == _weeks.Count - 1 ? L.T("This week") : start.ToString("d MMM", CultureInfo.CurrentCulture),
                FontSize = 10, Foreground = _textSecondary, Width = slot, TextAlignment = TextAlignment.Center,
            };
            Canvas.SetLeft(label, slot * i);
            Canvas.SetTop(label, height - 13);
            _weeksChart.Children.Add(label);
        }
    }

    private void DrawHours()
    {
        _hoursChart.Children.Clear();
        double width = _hoursChart.ActualWidth, height = _hoursChart.ActualHeight;
        if (width <= 0 || height <= 0) return;
        double max = Math.Max(1, _hours.Max());
        const double labels = 14;
        double slot = width / 24;
        for (int hour = 0; hour < 24; hour++)
        {
            double h = (height - labels - 2) * _hours[hour] / max;
            var bar = new Rectangle
            {
                Width = Math.Max(2, slot - 3), Height = Math.Max(_hours[hour] > 0 ? 2 : 1, h), RadiusX = 2, RadiusY = 2, Fill = _accent,
                Opacity = _hours[hour] > 0 ? 0.85 : 0.25,
                ToolTip = $"{hour:00}:00: {Format(_hours[hour])}",
            };
            Canvas.SetLeft(bar, slot * hour + 1.5);
            Canvas.SetTop(bar, height - labels - bar.Height);
            _hoursChart.Children.Add(bar);
            if (hour % 6 == 0)
            {
                var label = new TextBlock { Text = $"{hour:00}:00", FontSize = 10, Foreground = _textSecondary };
                Canvas.SetLeft(label, slot * hour);
                Canvas.SetTop(label, height - 12);
                _hoursChart.Children.Add(label);
            }
        }
    }

    private static string Format(double minutes)
    {
        var (h, m) = FocusStatsMath.Split(minutes);
        return FocusStats.Duration(h, m);
    }

    private void AddStat(Grid grid, int column, string caption, string value, string detail)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = caption, FontSize = 11.5, Foreground = _textSecondary });
        panel.Children.Add(new TextBlock { Text = value, FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = _textPrimary, Margin = new Thickness(0, 2, 0, 2) });
        panel.Children.Add(new TextBlock { Text = detail, FontSize = 11.5, Foreground = _textSecondary, TextWrapping = TextWrapping.Wrap });
        var cell = new Border
        {
            Padding = new Thickness(14, 10, 14, 12), Margin = new Thickness(0, 0, column < 2 ? 8 : 0, 0), CornerRadius = new CornerRadius(10),
            Background = _surface, BorderBrush = _border, BorderThickness = new Thickness(1), Child = panel,
        };
        Grid.SetColumn(cell, column);
        grid.Children.Add(cell);
    }

    private Border ChartCard(Canvas chart) => new()
    {
        Padding = new Thickness(12, 10, 12, 8), CornerRadius = new CornerRadius(10), Background = _surface,
        BorderBrush = _border, BorderThickness = new Thickness(1), Child = chart,
    };

    private TextBlock Heading(string text) => new()
    {
        Text = text, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = _textPrimary, Margin = new Thickness(0, 18, 0, 8),
    };

    private TextBlock Caption(string text) => new()
    {
        Text = text, FontSize = 11.5, Foreground = _textSecondary, TextWrapping = TextWrapping.Wrap,
    };
}
