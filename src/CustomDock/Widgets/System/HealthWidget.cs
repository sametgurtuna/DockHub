using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Dock;
using CustomDock.Services;

namespace CustomDock.Widgets;

/// <summary>
/// System health (1.6): the processor, memory, the system drive, the battery's wear and the time since a restart in one
/// ring (100 is fine), with what to look at in the panel. Everything is measured on this PC.
/// </summary>
public sealed class HealthWidget : WidgetBase
{
    public const string Icon = "M12,20.5 C12,20.5 3.5,15 3.5,9 A4.5,4.5 0 0 1 12,6.8 A4.5,4.5 0 0 1 20.5,9 C20.5,15 12,20.5 12,20.5 Z M6,12 H9 L10.5,9.5 L13,14.5 L14.5,12 H18";

    private static readonly TimeSpan CpuWindow = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan BatteryRefresh = TimeSpan.FromHours(6);

    private readonly List<(DateTime At, double Value)> _cpu = new();
    private readonly StackPanel _ringLayout;
    private readonly RingGauge _ring;
    private readonly TextBlock _ringValue;
    private readonly TextBlock _ringCaption;
    private readonly Grid _iconLayout;
    private readonly RingGauge _iconRing;
    private readonly TextBlock _iconValue;
    private readonly Popup _popup;
    private readonly StackPanel _panel;
    private SystemStats _stats;
    private double? _battery;
    private DateTime _batteryAt = DateTime.MinValue;
    private bool _readingBattery;

    public HealthWidget()
    {
        Background = Brushes.Transparent;
        (_ring, _ringValue) = MakeRing(30, 9.5);
        _ringCaption = WidgetUi.Text("CaptionText", L.T("Good"));
        _ringCaption.VerticalAlignment = VerticalAlignment.Center;
        _ringCaption.Margin = new Thickness(8, 0, 0, 0);
        _ringLayout = new StackPanel
        {
            Name = "Layout_ring",
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new Grid { Width = 30, Height = 30, Children = { _ring, _ringValue } }, _ringCaption },
        };
        (_iconRing, _iconValue) = MakeRing(28, 9);
        _iconLayout = new Grid { Name = "Layout_icon", Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Center, Children = { _iconRing, _iconValue } };

        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Standard, L.T("System health"), null);
        Content = new Grid { Background = Brushes.Transparent, Children = { _ringLayout, _iconLayout, _popup } };
        Cursor = System.Windows.Input.Cursors.Hand;
        MouseLeftButtonUp += (_, e) =>
        {
            if (DockDragHelper.JustDragged) return;
            e.Handled = true;
            BuildPanel();
            OpenPopup(_popup);
        };
    }

    private static (RingGauge Ring, TextBlock Value) MakeRing(double size, double fontSize)
    {
        var ring = new RingGauge { Thickness = 3.2, Maximum = 100, Width = size, Height = size };
        ring.SetResourceReference(RingGauge.TrackProperty, "SubtleFillBrush");
        var value = new TextBlock { FontSize = fontSize, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        value.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        value.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        return (ring, value);
    }

    protected override void OnAttached()
    {
        if (IsPreview)
        {
            _stats = new SystemStats(18, 62, 9.9, 16, 71, 80, false);
            _battery = 91;
            _cpu.Add((DateTime.Now, 18));
            Render();
            return;
        }
        AppServices.SystemMonitor.Updated += OnUpdated;
        _stats = AppServices.SystemMonitor.Current;
        Render();
    }

    protected override void OnDetached() => AppServices.SystemMonitor.Updated -= OnUpdated;

    protected override void OnVariantChanged()
    {
        ShowLayout(_ringLayout, _iconLayout);
        Render();
    }

    private void OnUpdated(object? sender, SystemStats stats)
    {
        _stats = stats;
        var now = DateTime.Now;
        _cpu.Add((now, stats.CpuPercent));
        _cpu.RemoveAll(s => now - s.At > CpuWindow);
        if (now - _batteryAt > BatteryRefresh) _ = ReadBatteryAsync();
        Render();
    }

    /// <summary>The battery's wear from Windows' battery report; a few seconds of powercfg, so every six hours.</summary>
    private async Task ReadBatteryAsync()
    {
        if (_readingBattery) return;
        _readingBattery = true;
        _batteryAt = DateTime.Now;
        try
        {
            _battery = BatteryHealthService.HasBattery ? (await BatteryHealthService.ReadAsync()).HealthPercent : null;
        }
        catch (Exception ex)
        {
            Log.Warn($"Health: battery report failed: {ex.Message}");
        }
        finally
        {
            _readingBattery = false;
        }
        Render();
    }

    private HealthInput Input => new(
        SystemHealth.Average(_cpu, DateTime.Now, CpuWindow), _stats.RamPercent, _stats.DiskPercent, _battery,
        TimeSpan.FromMilliseconds(Environment.TickCount64).TotalDays);

    public static string LevelName(HealthLevel level) => L.T(level switch
    {
        HealthLevel.Good => "Good",
        HealthLevel.Fair => "Needs a look",
        _ => "Poor",
    });

    public static string LevelBrush(HealthLevel level) => level switch
    {
        HealthLevel.Good => "AccentGreenBrush",
        HealthLevel.Fair => "AccentOrangeBrush",
        _ => "AccentRedBrush",
    };

    public static string IssueText(HealthIssue issue) => issue.Kind switch
    {
        HealthIssueKind.DiskFull => L.T("The system drive is {0}% full. Empty the Recycle Bin or move big files.", issue.Value),
        HealthIssueKind.MemoryFull => L.T("Memory is {0}% used. Closing apps you don't need frees it.", issue.Value),
        HealthIssueKind.BusyProcessor => L.T("The processor has been {0}% busy for a minute.", issue.Value),
        HealthIssueKind.WornBattery => L.T("The battery holds {0}% of its original charge.", issue.Value),
        _ => L.T("On for {0} days. A restart clears things up.", issue.Value),
    };

    private void Render()
    {
        var input = Input;
        int score = SystemHealth.Score(input);
        var level = SystemHealth.Level(score);
        foreach (var ring in new[] { _ring, _iconRing })
        {
            ring.Value = score;
            ring.SetResourceReference(RingGauge.FillProperty, LevelBrush(level));
        }
        _ringValue.Text = _iconValue.Text = score.ToString();
        _ringCaption.Text = LevelName(level);
        var issues = SystemHealth.Issues(input);
        ToolTip = issues.Count == 0 ? $"{L.T("System health")}: {LevelName(level)}" : string.Join("\n", issues.Select(IssueText));
        if (_popup.IsOpen) BuildPanel();
        RefreshCompact();
    }

    private void BuildPanel()
    {
        _panel.Children.Clear();
        var input = Input;
        int score = SystemHealth.Score(input);
        var level = SystemHealth.Level(score);

        var (ring, value) = MakeRing(56, 17);
        ring.Thickness = 5;
        ring.Value = score;
        ring.SetResourceReference(RingGauge.FillProperty, LevelBrush(level));
        value.Text = score.ToString();
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 4, 8) };
        head.Children.Add(new Grid { Width = 56, Height = 56, Children = { ring, value } });
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        words.Children.Add(WidgetUi.Text("TitleText", LevelName(level), 16));
        words.Children.Add(WidgetUi.Text("CaptionText", L.T("Out of 100, from the parts below.")));
        head.Children.Add(words);
        _panel.Children.Add(head);

        _panel.Children.Add(WidgetUi.InfoRow(L.T("Processor"), L.T("{0}% (last minute)", Math.Round(input.CpuPercent))));
        _panel.Children.Add(WidgetUi.InfoRow(L.T("Memory"), $"{Math.Round(input.MemoryPercent)}% · {_stats.RamUsedGb:0.0} / {_stats.RamTotalGb:0.0} GB"));
        _panel.Children.Add(WidgetUi.InfoRow(L.T("System drive"), L.T("{0}% full", Math.Round(input.DiskPercent))));
        if (input.BatteryHealth is { } battery) _panel.Children.Add(WidgetUi.InfoRow(L.T("Battery health"), $"{Math.Round(battery)}%"));
        _panel.Children.Add(WidgetUi.InfoRow(L.T("On for"), L.T("{0} days", Math.Floor(input.UptimeDays))));

        var issues = SystemHealth.Issues(input);
        var header = WidgetUi.Text("CaptionText", issues.Count == 0 ? L.T("Nothing needs a look.") : L.T("Worth a look"));
        header.Margin = new Thickness(4, 12, 4, 4);
        header.FontWeight = FontWeights.SemiBold;
        _panel.Children.Add(header);
        foreach (var issue in issues)
        {
            var row = new DockPanel { Margin = new Thickness(4, 2, 4, 2) };
            var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 5, 8, 0), VerticalAlignment = VerticalAlignment.Top };
            dot.SetResourceReference(Border.BackgroundProperty, LevelBrush(issue.Level));
            row.Children.Add(dot);
            var text = WidgetUi.Text("TitleText", IssueText(issue), 12.5);
            text.FontWeight = FontWeights.Normal;
            text.TextWrapping = TextWrapping.Wrap;
            row.Children.Add(text);
            _panel.Children.Add(row);
        }
        _panel.Children.Add(WidgetUi.Note(L.T("Measured on this PC. Nothing is sent anywhere.")));
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        int score = SystemHealth.Score(Input);
        tile.ShowRing(score, 100, LevelBrush(SystemHealth.Level(score)), "SubtleFillBrush", score.ToString());
        tile.Text = LevelName(SystemHealth.Level(score));
    }
}
