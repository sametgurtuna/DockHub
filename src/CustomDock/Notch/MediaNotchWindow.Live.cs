using System.Windows;
using System.Windows.Controls;
using CustomDock.Core;
using CustomDock.Services;

namespace CustomDock.Notch;

/// <summary>
/// Live activities in the notch: a running timer (focus, countdown, stopwatch) keeps the pill out with its time, and
/// alarms, reminders and finished timers show for a moment with their buttons. With music playing the timer shares the
/// collapsed pill with the cover; without, the pill is the timer, and hovering it shows the timer's details.
/// </summary>
public sealed partial class MediaNotchWindow
{
    private Grid _livePanel = null!;
    private TextBlock _liveIcon = null!;
    private TextBlock _liveTime = null!;
    private TextBlock _collapsedLive = null!;
    private bool _liveTickSubscribed;

    /// <summary>The timer the notch shows now, if any.</summary>
    private static LiveTimer? ShownTimer => AppServices.Config.MediaNotchNoLive ? null : LiveActivities.Current;

    /// <summary>The pill is the timer: one runs and the media part does not want the notch.</summary>
    private bool LiveOnly => !MediaWanted && ShownTimer is not null;

    // ------------------------------------------------------------------ View

    private Grid BuildLivePanel()
    {
        _liveIcon = IconText("", 13, _accentBrush);
        _liveIcon.HorizontalAlignment = HorizontalAlignment.Left;
        _liveTime = Text(13, _textBrush, FontWeights.SemiBold);
        _liveTime.HorizontalAlignment = HorizontalAlignment.Right;
        _liveTime.VerticalAlignment = VerticalAlignment.Center;
        var panel = new Grid { Margin = new Thickness(14, 0, 14, 0) };
        panel.Children.Add(_liveIcon);
        panel.Children.Add(_liveTime);
        return panel;
    }

    /// <summary>The timer's time in the collapsed media pill, between the cover and the level bars.</summary>
    private TextBlock BuildCollapsedLive()
    {
        _collapsedLive = Text(11.5, _textBrush, FontWeights.SemiBold);
        _collapsedLive.HorizontalAlignment = HorizontalAlignment.Center;
        _collapsedLive.VerticalAlignment = VerticalAlignment.Center;
        _collapsedLive.Visibility = Visibility.Collapsed;
        return _collapsedLive;
    }

    /// <summary>Writes the running timer into whichever view shows it.</summary>
    private void RenderLive()
    {
        var live = ShownTimer;
        var now = DateTime.Now;
        _collapsedLive.Visibility = live is null ? Visibility.Collapsed : Visibility.Visible;
        if (live is null) return;
        string time = live.Text(now);
        _collapsedLive.Text = time;
        _liveIcon.Text = live.Glyph;
        _liveTime.Text = time;
        if (_activity is null && LiveOnly && _state != NotchState.Collapsed)
        {
            string detail = live.Detail is { Length: > 0 } given ? (live.EndsAt is not null || live.StartedAt is not null ? $"{time} · {given}" : given)
                : live.EndsAt is { } end ? L.T("{0} left · ends at {1}", time, end.ToString("t"))
                : live.StartedAt is { } start ? L.T("{0} · started at {1}", time, start.ToString("t"))
                : time;
            RenderActivity(new Activity(live.Glyph, live.Title, detail, live.Progress(now), Actions: live.Actions));
        }
    }

    /// <summary>The time moves once a second, only while a view on screen shows it.</summary>
    private void UpdateLiveTick()
    {
        bool on = _shown && !_hiding && !_closing && _activity is null && ShownTimer is not null && _state != NotchState.Expanded;
        if (on == _liveTickSubscribed) return;
        _liveTickSubscribed = on;
        if (on) AppServices.Clock.SecondTick += OnLiveTick;
        else AppServices.Clock.SecondTick -= OnLiveTick;
    }

    private void OnLiveTick(object? sender, DateTime now) => RenderLive();

    // ------------------------------------------------------------------ Sources

    private void StartLive()
    {
        LiveActivities.TimersChanged += OnTimersChanged;
        LiveActivities.AlertRaised += OnLiveAlert;
    }

    private void StopLive()
    {
        LiveActivities.TimersChanged -= OnTimersChanged;
        LiveActivities.AlertRaised -= OnLiveAlert;
        if (_liveTickSubscribed) AppServices.Clock.SecondTick -= OnLiveTick;
        _liveTickSubscribed = false;
    }

    private void OnTimersChanged()
    {
        if (_closing) return;
        RenderLive();
        UpdateVisibility();
    }

    private void OnLiveAlert(LiveAlert alert)
    {
        if (_closing || AppServices.Config.MediaNotchNoLive) return;
        ShowActivity(new Activity(alert.Glyph, alert.Title, alert.Detail, null, alert.Duration, alert.Actions, alert.Celebrate), force: true);
    }
}
