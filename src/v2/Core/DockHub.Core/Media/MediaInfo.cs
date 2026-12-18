namespace DockHub.Core.Media;

/// <summary>
/// What a player tells Windows about the media it plays (one session of Windows' media controls): Spotify, browsers,
/// Media Player, VLC and any other player that reports there. <see cref="None"/> when nothing does.
/// </summary>
public sealed record MediaInfo
{
    public static readonly MediaInfo None = new();

    public bool HasSession { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";

    /// <summary>The player's AppUserModelID as Windows reports it ("Spotify.exe", "Chrome", "...!App").</summary>
    public string AppId { get; init; } = "";

    public bool Playing { get; init; }
    public bool CanPlayPause { get; init; }
    public bool CanNext { get; init; }
    public bool CanPrevious { get; init; }
    public TimeSpan Position { get; init; }
    public TimeSpan Duration { get; init; }

    /// <summary>When the player last reported its position.</summary>
    public DateTimeOffset PositionAt { get; init; }

    /// <summary>The cover as the player gives it (PNG or JPEG bytes), if it gives one.</summary>
    public byte[]? Cover { get; init; }

    /// <summary>Same key, same song: a new key is a new song (the notch shows it for a moment).</summary>
    public string TrackKey => $"{AppId}|{Title}|{Artist}|{Album}";

    public string AppName => FriendlyAppName(AppId);

    /// <summary>The position now: players report it now and then, so it is carried forward while playing.</summary>
    public TimeSpan PositionNow(DateTimeOffset now)
    {
        if (!Playing || PositionAt == default) return Clamp(Position);
        return Clamp(Position + (now - PositionAt));
    }

    /// <summary>How far through the song, 0 to 1 (0 without a length).</summary>
    public double Progress(DateTimeOffset now) => Duration > TimeSpan.Zero ? PositionNow(now) / Duration : 0;

    private TimeSpan Clamp(TimeSpan t)
    {
        if (t < TimeSpan.Zero) return TimeSpan.Zero;
        return Duration > TimeSpan.Zero && t > Duration ? Duration : t;
    }

    /// <summary>"3:07", or "1:02:09" past an hour.</summary>
    public static string Clock(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    /// <summary>A short name for the player, as 1.x shows it.</summary>
    public static string FriendlyAppName(string? aumid)
    {
        if (string.IsNullOrEmpty(aumid)) return "";
        string lower = aumid.ToLowerInvariant();
        if (lower.Contains("spotify")) return "Spotify";
        if (lower.Contains("chrome")) return "Chrome";
        if (lower.Contains("msedge")) return "Edge";
        if (lower.Contains("firefox")) return "Firefox";
        if (lower.Contains("zunemusic") || lower.Contains("media")) return "Media Player";
        if (lower.Contains("applemusic") || lower.Contains("itunes")) return "Apple Music";
        if (lower.Contains("vlc")) return "VLC";
        string name = aumid.Split('!')[0];
        int slash = Math.Max(name.LastIndexOf('\\'), name.LastIndexOf('/'));
        if (slash >= 0) name = name[(slash + 1)..];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return name.Length > 20 ? name[..20] : name;
    }
}
