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
/// The battery health report, opened from the control center: health (full charge against the design capacity), the
/// two capacities, charge cycles, the charge level over the last 30 days and the capacity over the months.
/// </summary>
public sealed class BatteryReportWindow : Window
{
    private static BatteryReportWindow? s_open;

    private readonly Brush _textPrimary, _textSecondary, _surface, _border, _accent, _green, _grid;
    private readonly StackPanel _body = new() { Margin = new Thickness(26, 6, 26, 8) };
    private readonly Canvas _chart = new() { Height = 150, ClipToBounds = true };
    private readonly Canvas _capacityChart = new() { Height = 70, ClipToBounds = true };
    private IReadOnlyList<BatterySample> _usage = Array.Empty<BatterySample>();
    private IReadOnlyList<CapacityPoint> _history = Array.Empty<CapacityPoint>();

    public static void Open()
    {
        if (s_open is not null)
        {
            s_open.Activate();
            return;
        }
        s_open = new BatteryReportWindow();
        s_open.Closed += (_, _) => s_open = null;
        s_open.Show();
        s_open.Activate();
    }

    private BatteryReportWindow()
    {
        Title = L.T("Battery health");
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
            Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Background = _green, Margin = new Thickness(0, 0, 14, 0),
            Child = new TextBlock
            {
                Text = "", FontFamily = iconFont, FontSize = 18, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        });
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = L.T("Battery health"), FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = _textPrimary });
        _subtitle = new TextBlock { Text = L.T("Reading the battery report…"), FontSize = 12.5, Foreground = _textSecondary };
        titles.Children.Add(_subtitle);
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

        _chart.SizeChanged += (_, _) => DrawChart();
        _capacityChart.SizeChanged += (_, _) => DrawCapacity();
        Loaded += async (_, _) => Show(await BatteryHealthService.ReadAsync());
    }

    private readonly TextBlock _subtitle;

    private void Show(BatteryReport report)
    {
        _body.Children.Clear();
        _subtitle.Text = string.Join(" · ", new[] { report.Manufacturer, report.Name, ChemistryName(report.Chemistry) }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        if (_subtitle.Text.Length == 0) _subtitle.Text = L.T("This PC's battery");

        // Health, capacities and cycles side by side.
        var stats = new UniformGrid(3);
        if (report.HealthPercent is { } health)
        {
            stats.Add(Stat(L.T("Health"), $"{health.ToString("0", CultureInfo.CurrentCulture)}%", L.T(BatteryHealth.Rating(health))));
            stats.Add(Stat(L.T("Full charge"), MWh(report.FullChargeCapacity), L.T("Designed for {0}", MWh(report.DesignCapacity))));
        }
        else
        {
            stats.Add(Stat(L.T("Health"), "–", L.T("This battery doesn't report its capacity")));
            stats.Add(Stat(L.T("Full charge"), MWh(report.FullChargeCapacity), report.DesignCapacity is > 0 ? L.T("Designed for {0}", MWh(report.DesignCapacity)) : ""));
        }
        stats.Add(Stat(L.T("Charge cycles"), report.CycleCount is > 0 ? report.CycleCount.Value.ToString("N0", CultureInfo.CurrentCulture) : "–",
            report.CycleCount is > 0 ? L.T("Times it has been fully used, in total") : L.T("Not reported by this battery")));
        _body.Children.Add(stats.Panel);

        if (report.HealthPercent is { } h)
        {
            var track = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = _surface, Margin = new Thickness(0, 14, 0, 0) };
            var fill = new Border
            {
                Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left,
                Background = h >= 80 ? _green : h >= 60 ? Find("AccentOrangeBrush") : Find("AccentRedBrush"),
            };
            var bar = new Grid();
            bar.Children.Add(track);
            bar.Children.Add(fill);
            bar.SizeChanged += (_, _) => fill.Width = Math.Max(6, bar.ActualWidth * Math.Clamp(h, 0, 100) / 100);
            _body.Children.Add(bar);
        }

        // The charge level over the last 30 days.
        _usage = report.Usage;
        _body.Children.Add(Heading(L.T("Charge over the last 30 days")));
        if (_usage.Count < 2)
        {
            _body.Children.Add(Caption(L.T("DockHub records the charge every ten minutes while it runs. Come back in a while to see the chart.")));
        }
        else
        {
            _body.Children.Add(ChartCard(_chart));
            var legend = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 6, 0, 0) };
            legend.Children.Add(new Rectangle { Width = 14, Height = 3, Fill = _accent, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            legend.Children.Add(Caption(L.T("Charge level")));
            legend.Children.Add(new Rectangle { Width = 14, Height = 6, Fill = _green, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 6, 0) });
            legend.Children.Add(Caption(L.T("Plugged in")));
            _body.Children.Add(legend);
        }

        // Full charge capacity over the months, from Windows' report.
        _history = report.History;
        if (_history.Count >= 2)
        {
            var first = _history[0];
            var last = _history[^1];
            _body.Children.Add(Heading(L.T("Capacity over time")));
            _body.Children.Add(ChartCard(_capacityChart));
            _body.Children.Add(Caption(string.Format(CultureInfo.CurrentCulture, "{0}: {1} · {2}: {3}",
                first.Date.ToString("d", CultureInfo.CurrentCulture), MWh(first.FullChargeCapacity),
                last.Date.ToString("d", CultureInfo.CurrentCulture), MWh(last.FullChargeCapacity))));
        }

        _body.Children.Add(Caption(L.T("From Windows' battery report and DockHub's own records. Nothing leaves this PC.")));
        DrawChart();
        DrawCapacity();
    }

    private void DrawChart()
    {
        _chart.Children.Clear();
        double width = _chart.ActualWidth, height = _chart.ActualHeight;
        if (width <= 0 || height <= 0 || _usage.Count < 2) return;
        const double band = 6, top = 6, bottomPad = 18;
        double plot = height - top - bottomPad - band - 2;
        var end = DateTime.Now;
        var start = end - TimeSpan.FromDays(BatteryHealth.HistoryDays);
        double X(DateTime t) => (t - start).TotalSeconds / (end - start).TotalSeconds * width;
        double Y(int percent) => top + plot * (1 - percent / 100.0);

        foreach (int level in new[] { 0, 50, 100 })
        {
            _chart.Children.Add(new Line { X1 = 0, X2 = width, Y1 = Y(level), Y2 = Y(level), Stroke = _grid, StrokeThickness = 1, StrokeDashArray = level == 50 ? new DoubleCollection { 3, 3 } : null });
            var label = new TextBlock { Text = $"{level}%", FontSize = 10, Foreground = _textSecondary };
            Canvas.SetLeft(label, 2);
            Canvas.SetTop(label, Math.Max(0, Y(level) - (level == 0 ? 14 : 0)));
            _chart.Children.Add(label);
        }

        // Week marks along the bottom.
        for (int days = BatteryHealth.HistoryDays; days >= 0; days -= 7)
        {
            var day = end.Date - TimeSpan.FromDays(days);
            var label = new TextBlock { Text = day.ToString("d MMM", CultureInfo.CurrentCulture), FontSize = 10, Foreground = _textSecondary };
            Canvas.SetLeft(label, Math.Clamp(X(day) - 16, 0, width - 40));
            Canvas.SetTop(label, height - 14);
            _chart.Children.Add(label);
        }

        double bandTop = height - bottomPad - band;
        foreach (var segment in BatteryHealth.Segments(_usage, BatteryHealth.MaxGap))
        {
            var line = new Polyline { Stroke = _accent, StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round };
            for (int i = 0; i < segment.Count; i++)
            {
                var s = segment[i];
                line.Points.Add(new Point(X(s.Time), Y(s.Percent)));
                if (s.Charging && i + 1 < segment.Count)
                {
                    double x = X(s.Time), w = Math.Max(1, X(segment[i + 1].Time) - x);
                    var plugged = new Rectangle { Width = w, Height = band, Fill = _green, Opacity = 0.8 };
                    Canvas.SetLeft(plugged, x);
                    Canvas.SetTop(plugged, bandTop);
                    _chart.Children.Add(plugged);
                }
            }
            if (segment.Count == 1) line.Points.Add(new Point(X(segment[0].Time) + 1.5, Y(segment[0].Percent)));
            _chart.Children.Add(line);
        }
    }

    private void DrawCapacity()
    {
        _capacityChart.Children.Clear();
        double width = _capacityChart.ActualWidth, height = _capacityChart.ActualHeight;
        if (width <= 0 || height <= 0 || _history.Count < 2) return;
        var start = _history[0].Date;
        double span = Math.Max(1, (_history[^1].Date - start).TotalSeconds);
        double low = Math.Min(50, _history.Min(p => 100.0 * p.FullChargeCapacity / p.DesignCapacity) - 5);
        double high = Math.Max(100, _history.Max(p => 100.0 * p.FullChargeCapacity / p.DesignCapacity));
        double Y(double health) => 4 + (height - 8) * (1 - (health - low) / (high - low));
        _capacityChart.Children.Add(new Line { X1 = 0, X2 = width, Y1 = Y(100), Y2 = Y(100), Stroke = _grid, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 3 } });
        var line = new Polyline { Stroke = _green, StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round };
        foreach (var point in _history)
            line.Points.Add(new Point((point.Date - start).TotalSeconds / span * width, Y(100.0 * point.FullChargeCapacity / point.DesignCapacity)));
        _capacityChart.Children.Add(line);
    }

    private Brush Find(string key) => Application.Current.TryFindResource(key) as Brush ?? _accent;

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
        Text = text, FontSize = 11.5, Foreground = _textSecondary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
    };

    private Border Stat(string caption, string value, string detail)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = caption, FontSize = 11.5, Foreground = _textSecondary });
        panel.Children.Add(new TextBlock { Text = value, FontSize = 24, FontWeight = FontWeights.SemiBold, Foreground = _textPrimary, Margin = new Thickness(0, 2, 0, 2) });
        panel.Children.Add(new TextBlock { Text = detail, FontSize = 11.5, Foreground = _textSecondary, TextWrapping = TextWrapping.Wrap });
        return new Border
        {
            Padding = new Thickness(14, 10, 14, 12), Margin = new Thickness(0, 0, 8, 0), CornerRadius = new CornerRadius(10),
            Background = _surface, BorderBrush = _border, BorderThickness = new Thickness(1), Child = panel,
        };
    }

    private static string MWh(long? value) => value is > 0
        ? L.T("{0} mWh", value.Value.ToString("N0", CultureInfo.CurrentCulture))
        : "–";

    private static string? ChemistryName(string? code) => code?.ToUpperInvariant() switch
    {
        null or "" => null,
        "LION" or "LI-I" => L.T("Lithium-ion"),
        "LIP" or "LIPO" => L.T("Lithium polymer"),
        _ => code,
    };

    /// <summary>Equal columns for the three numbers.</summary>
    private sealed class UniformGrid
    {
        public Grid Panel { get; } = new();
        private int _count;

        public UniformGrid(int columns)
        {
            for (int i = 0; i < columns; i++) Panel.ColumnDefinitions.Add(new ColumnDefinition());
        }

        public void Add(Border cell)
        {
            Grid.SetColumn(cell, _count++);
            if (_count == Panel.ColumnDefinitions.Count) cell.Margin = new Thickness(0);
            Panel.Children.Add(cell);
        }
    }
}
