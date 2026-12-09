using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Input;
using CustomDock.Core;
using CustomDock.Dock;
using CustomDock.Services;

namespace CustomDock.Widgets;

/// <summary>Stopwatch: click to start/pause, right click → reset.</summary>
public partial class StopwatchWidget : WidgetBase
{
    private readonly Stopwatch _stopwatch = new();

    /// <summary>When the running stretch would have started had it never paused; what the notch counts from.</summary>
    private DateTime _liveStart;

    public StopwatchWidget()
    {
        InitializeComponent();
    }

    protected override void OnAttached() => Render();

    protected override void OnDetached()
    {
        AppServices.Clock.SecondTick -= OnTick;
        LiveActivities.ClearTimer(Item.Id);
    }

    private void OnClick(object sender, MouseButtonEventArgs e) => Toggle();

    private void Toggle()
    {
        if (_stopwatch.IsRunning)
        {
            _stopwatch.Stop();
            AppServices.Clock.SecondTick -= OnTick;
        }
        else
        {
            _liveStart = DateTime.Now - _stopwatch.Elapsed;
            _stopwatch.Start();
            AppServices.Clock.SecondTick += OnTick;
        }
        Render();
    }

    private void Reset()
    {
        _stopwatch.Reset();
        AppServices.Clock.SecondTick -= OnTick;
        Render();
    }

    private void OnTick(object? sender, DateTime e) => Render();

    private void Render()
    {
        var elapsed = _stopwatch.Elapsed;
        TimeText.Text = TimerFormat.Format(elapsed);
        StatusText.Text = L.T(_stopwatch.IsRunning ? "Running" : elapsed > TimeSpan.Zero ? "Paused" : "Ready");
        SetIdle(!_stopwatch.IsRunning && elapsed == TimeSpan.Zero);
        ToolTip = L.T(_stopwatch.IsRunning ? "Click to pause" : "Click to start · Right-click: reset");
        RefreshCompact();
        LiveActivities.Report(Item.Id, _stopwatch.IsRunning && !IsPreview
            ? new LiveTimer(Item.Id, "\uE916", L.T("Stopwatch"), null, _liveStart, TimeSpan.Zero)
            : null);
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        tile.ShowGlyph(Descriptor.Icon, _stopwatch.IsRunning ? "AccentOrangeBrush" : "TextSecondaryBrush");
        tile.Text = TimerFormat.Format(_stopwatch.Elapsed);
    }

    public override bool OnCompactClick()
    {
        Toggle();
        return true;
    }

    public override void AddContextMenuItems(ItemCollection items)
    {
        items.Add(DockMenu.Item(_stopwatch.IsRunning ? "Pause" : "Start", _stopwatch.IsRunning ? "\uE769" : "\uE768", Toggle));
        items.Add(DockMenu.Item("Reset", "\uE72C", Reset, _stopwatch.Elapsed > TimeSpan.Zero));
    }
}

public static class TimerFormat
{
    public static string Format(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}"
            : $"{span.Minutes}:{span.Seconds:00}";
    }

    /// <summary>Rounds up remaining time in countdowns (e.g. 4:59.3 → 5:00).</summary>
    public static string FormatRemaining(TimeSpan span)
        => Format(TimeSpan.FromSeconds(Math.Ceiling(Math.Max(0, span.TotalSeconds))));
}
