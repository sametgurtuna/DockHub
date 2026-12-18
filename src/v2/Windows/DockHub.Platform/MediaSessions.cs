using System.Runtime.InteropServices.WindowsRuntime;
using DockHub.Core.Diagnostics;
using DockHub.Core.Media;
using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using SessionManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;

namespace DockHub.Platform;

/// <summary>
/// What plays, from Windows' media controls (SMTC): the player chosen in the notch while it is there, otherwise the
/// session Windows calls current, otherwise one that plays, otherwise the first (<see cref="MediaPlayers.Pick"/>). Events arrive on WinRT's threads and are handed to <c>post</c> (the UI thread), where
/// <see cref="Current"/> is read and <see cref="Changed"/> raised. A port of 1.x's MediaService, without its WPF parts.
/// </summary>
public sealed class MediaSessions(Action<Action> post)
{
    private SessionManager? _manager;
    private Session? _session;
    private Task? _start;
    private int _version;
    private string _coverKey = "";
    private byte[]? _cover;
    private string? _chosen;

    public MediaInfo Current { get; private set; } = MediaInfo.None;

    /// <summary>Why reading failed, if it did (measurement).</summary>
    public string? Problem { get; private set; }

    /// <summary>How many sessions Windows reports (measurement).</summary>
    public int SessionCount { get; private set; }

    public event Action? Changed;

    public Task StartAsync() => _start ??= InitAsync();

    private async Task InitAsync()
    {
        try
        {
            _manager = await SessionManager.RequestAsync();
            _manager.CurrentSessionChanged += (_, _) => post(Select);
            _manager.SessionsChanged += (_, _) => post(Select);
            post(Select);
        }
        catch (Exception e)
        {
            Problem = e.Message.Split('\n')[0].Trim();
            Log.Warn("media sessions: " + Problem);
        }
    }

    private void Select()
    {
        if (_manager is null) return;
        Session? session = null;
        try
        {
            var all = _manager.GetSessions();
            SessionCount = all.Count;
            var current = _manager.GetCurrentSession();
            var list = all.Select(s => (s.SourceAppUserModelId ?? "", IsPlaying(s))).ToList();
            int windows = current is null ? -1 : all.ToList().FindIndex(s => s.SourceAppUserModelId == current.SourceAppUserModelId);
            int pick = MediaPlayers.Pick(list, windows, _chosen);
            // A chosen player that closed is forgotten: Windows' choice again.
            if (_chosen is not null && (pick < 0 || !string.Equals(list[pick].Item1, _chosen, StringComparison.OrdinalIgnoreCase))) _chosen = null;
            session = pick >= 0 ? all[pick] : null;
        }
        catch (Exception e)
        {
            Log.Warn("media sessions: " + e.Message);
        }
        if (!ReferenceEquals(session, _session))
        {
            if (_session is not null)
            {
                _session.MediaPropertiesChanged -= OnMediaChanged;
                _session.PlaybackInfoChanged -= OnPlaybackChanged;
                _session.TimelinePropertiesChanged -= OnTimelineChanged;
            }
            _session = session;
            if (_session is not null)
            {
                _session.MediaPropertiesChanged += OnMediaChanged;
                _session.PlaybackInfoChanged += OnPlaybackChanged;
                _session.TimelinePropertiesChanged += OnTimelineChanged;
            }
        }
        _ = RefreshAsync();
    }

    private void OnMediaChanged(Session sender, MediaPropertiesChangedEventArgs args) => post(() => _ = RefreshAsync());

    private void OnPlaybackChanged(Session sender, PlaybackInfoChangedEventArgs args) => post(() => _ = RefreshAsync());

    private void OnTimelineChanged(Session sender, TimelinePropertiesChangedEventArgs args) => post(() => _ = RefreshAsync());

    private async Task RefreshAsync()
    {
        int version = ++_version;
        var session = _session;
        if (session is null)
        {
            Publish(MediaInfo.None);
            return;
        }
        try
        {
            var props = await session.TryGetMediaPropertiesAsync();
            if (version != _version) return;
            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();
            var controls = playback?.Controls;

            string key = $"{session.SourceAppUserModelId}|{props?.Title}|{props?.Artist}|{props?.AlbumTitle}";
            if (key != _coverKey || _cover is null)
            {
                // Some players send the cover a moment after the title: asked again on the next change.
                bool sameSong = key == _coverKey;
                _coverKey = key;
                if (!sameSong) _cover = null;
                if (props?.Thumbnail is { } reference) _cover = await ReadCoverAsync(reference) ?? _cover;
                if (version != _version) return;
            }

            var duration = timeline is null ? TimeSpan.Zero : timeline.EndTime - timeline.StartTime;
            Publish(new MediaInfo
            {
                HasSession = true,
                Title = props?.Title ?? "",
                Artist = string.IsNullOrWhiteSpace(props?.Artist) ? props?.AlbumArtist ?? "" : props.Artist,
                Album = props?.AlbumTitle ?? "",
                AppId = session.SourceAppUserModelId ?? "",
                Playing = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                CanPlayPause = controls is not null && (controls.IsPlayPauseToggleEnabled || controls.IsPlayEnabled || controls.IsPauseEnabled),
                CanNext = controls?.IsNextEnabled ?? false,
                CanPrevious = controls?.IsPreviousEnabled ?? false,
                Position = timeline?.Position ?? TimeSpan.Zero,
                Duration = duration < TimeSpan.Zero ? TimeSpan.Zero : duration,
                PositionAt = timeline?.LastUpdatedTime ?? default,
                Cover = _cover,
            });
        }
        catch (Exception e)
        {
            Log.Warn("media: " + e.Message);
        }
    }

    private void Publish(MediaInfo info)
    {
        if (info == Current) return;
        Current = info;
        Changed?.Invoke();
    }

    private static async Task<byte[]?> ReadCoverAsync(Windows.Storage.Streams.IRandomAccessStreamReference reference)
    {
        try
        {
            using var stream = await reference.OpenReadAsync();
            if (stream.Size == 0 || stream.Size > 16 * 1024 * 1024) return null;
            var buffer = new Windows.Storage.Streams.Buffer((uint)stream.Size);
            var read = await stream.ReadAsync(buffer, (uint)stream.Size, Windows.Storage.Streams.InputStreamOptions.None);
            return read.Length > 0 ? read.ToArray() : null;
        }
        catch (Exception e)
        {
            Log.Warn("media cover: " + e.Message);
            return null;
        }
    }

    private static bool IsPlaying(Session session)
    {
        try
        {
            return session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>The players Windows knows now, the followed one marked (the notch's list, when there are several).</summary>
    public IReadOnlyList<MediaPlayer> Players()
    {
        var players = new List<MediaPlayer>();
        if (_manager is null) return players;
        try
        {
            foreach (var session in _manager.GetSessions())
            {
                string id = session.SourceAppUserModelId ?? "";
                if (id.Length == 0) continue;
                bool current = string.Equals(id, _session?.SourceAppUserModelId, StringComparison.OrdinalIgnoreCase);
                players.Add(new MediaPlayer(id, MediaInfo.FriendlyAppName(id), IsPlaying(session), current));
            }
        }
        catch (Exception e)
        {
            Log.Warn("media players: " + e.Message);
        }
        return players;
    }

    /// <summary>Follows one player until it closes (1.x's player list).</summary>
    public void Choose(string id)
    {
        _chosen = id;
        Select();
    }

    /// <summary>Moves the song to a point, when the player allows it.</summary>
    public Task<bool> SeekAsync(TimeSpan position) => Command(s => s.TryChangePlaybackPositionAsync(position.Ticks).AsTask());

    public Task<bool> PlayPauseAsync() => Command(s => s.TryTogglePlayPauseAsync().AsTask());

    public Task<bool> NextAsync() => Command(s => s.TrySkipNextAsync().AsTask());

    public Task<bool> PreviousAsync() => Command(s => s.TrySkipPreviousAsync().AsTask());

    private async Task<bool> Command(Func<Session, Task<bool>> command)
    {
        if (_session is not { } session) return false;
        try
        {
            return await command(session);
        }
        catch (Exception e)
        {
            Log.Warn("media command: " + e.Message);
            return false;
        }
    }
}
