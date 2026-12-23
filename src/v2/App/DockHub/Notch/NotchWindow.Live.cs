using DockHub.Core.Media;
using Microsoft.UI.Dispatching;

namespace DockHub.Notch;

/// <summary>
/// Live activities of HTML widgets (1.x's): while music shows, a change of one is shown for a moment, as a notice; with no
/// music the last one stays, with its clock. A click puts it away until it starts again.
/// </summary>
internal sealed partial class NotchWindow
{
    private static readonly TimeSpan AlertFor = TimeSpan.FromSeconds(5);
    private bool _lasting;
    private string? _putAway;
    private DispatcherQueueTimer? _liveTimer;

    private bool HandBusy => _menuOpen || _volumeDragging || _seeking;

    private static Activity Drawn(ActivityBoard.Live live, DateTimeOffset now) =>
        new(live.Request.Glyph() ?? "\uE7C4", live.Request.Title ?? live.Request.Source ?? "DockHub", live.Detail(now), live.Level(now));

    /// <summary>An activity started, changed or ended (null: one of them ended).</summary>
    public void OnLive(ActivityRequest? request)
    {
        if (_closed) return;
        if (request?.Action == ActivityRequest.Kind.Start && request.Id == _putAway) _putAway = null;
        var now = DateTimeOffset.Now;
        if (request is { Action: ActivityRequest.Kind.Start or ActivityRequest.Kind.Update } && request.Id != _putAway
            && MediaShows(now) && !HandBusy && _host.WebWidgets.Live is { } live && live.Request.Id == request.Id)
            ShowActivity(Drawn(live, now), force: true);
        Decide();
    }

    public void ShowAlert(ActivityRequest request)
    {
        string title = request.Title ?? request.Source ?? "DockHub", detail = request.Detail ?? "";
        // Focus mode: it waits, and is listed when focus ends.
        if (_host.FocusIfStarted is { HoldsNotifications: true } focus)
        {
            focus.Hold(detail.Length > 0 ? $"{title}: {detail}" : title);
            return;
        }
        if (!HandBusy) ShowActivity(new Activity(request.Glyph() ?? "\uE7E7", title, detail, request.Progress / 100), force: true, time: AlertFor);
    }

    /// <summary>Puts the lasting activity up, brings it up to date, or takes it down for the music.</summary>
    private void TendLive(DateTimeOffset now)
    {
        // Nothing made it yet: no widget, no work.
        if (_liveTimer is null && _host.WebWidgets.Live is null) return;
        var live = _host.Shared.NotchNoAppActivities || MediaShows(now) ? null : _host.WebWidgets.Live;
        if (live?.Request.Id == _putAway) live = null;
        if (live is null)
        {
            _liveTimer?.Stop();
            if (_lasting)
            {
                _activity = null;
                _lasting = false;
                Retarget();
            }
            return;
        }
        if (_liveTimer is null)
        {
            _liveTimer = _host.Ui.CreateTimer();
            _liveTimer.Tick += (_, _) => Decide();
        }
        _liveTimer.Interval = TimeSpan.FromSeconds(live.EndsAt is not null || live.StartedAt is not null ? 1 : 30);
        _liveTimer.Start();
        // A notice on top stays for its moment.
        if (_activity is not null && !_lasting) return;
        var drawn = Drawn(live, now);
        if (!_lasting || _activity != drawn) ShowActivity(drawn, force: true, lasting: true);
    }
}
