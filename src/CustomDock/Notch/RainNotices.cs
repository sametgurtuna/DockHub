using CustomDock.Core;
using CustomDock.Services;

namespace CustomDock.Notch;

/// <summary>
/// A heads-up in the notch when rain is about to start where the weather widget is: Open-Meteo's 15-minute forecast,
/// which the weather widget already fetches, looked at again every minute. One notice per shower.
/// </summary>
internal sealed class RainNoticeSource
{
    /// <summary>After a notice, the next one waits at least this long (a shower that stops and starts again).</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromHours(3);

    private DateTime _lastNotice = DateTime.MinValue;
    private bool _running;

    /// <summary>Raised on the UI thread.</summary>
    public event Action<DeviceNotice>? Notice;

    public void Start()
    {
        if (_running) return;
        _running = true;
        AppServices.Clock.MinuteTick += OnMinute;
        WeatherHub.Instance.DataUpdated += Check;
        Check();
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        AppServices.Clock.MinuteTick -= OnMinute;
        WeatherHub.Instance.DataUpdated -= Check;
    }

    private void OnMinute(object? sender, DateTime now) => Check();

    private void Check()
    {
        if (!_running || AppServices.Config.MediaNotchNoRain) return;
        var now = DateTime.UtcNow;
        if (now - _lastNotice < Quiet) return;
        var weather = WeatherHub.Instance.Latest;
        if (RainForecast.Upcoming(now, weather?.Rain) is not { } start) return;
        _lastNotice = now;
        int minutes = Math.Max(5, (int)Math.Round((start - now).TotalMinutes / 5) * 5);
        string detail = L.T("In about {0} min", minutes);
        if (weather is { LocationName: { Length: > 0 } place } && place != "My Location") detail += " · " + place;
        Notice?.Invoke(new DeviceNotice("", L.T("Rain soon"), detail, null));
    }
}
