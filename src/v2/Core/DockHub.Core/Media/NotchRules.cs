namespace DockHub.Core.Media;

/// <summary>Size of the media notch. Medium first, so the default isn't written (1.x's "mediaNotchSize").</summary>
public enum NotchSize { Medium, Small, Large }

/// <summary>Colors of the media notch: tinted from the album cover (default), always black, or the dock's theme.</summary>
public enum NotchStyle { CoverColor, Black, Theme }

/// <summary>Hidden (in the top edge), collapsed (cover and bars), compact (title on hover), expanded (controls).</summary>
public enum NotchState { Hidden, Collapsed, Compact, Expanded }

/// <summary>The pill's size in DIP: width, height, and the radius of its two lower corners.</summary>
public readonly record struct PillSize(double Width, double Height, double Radius)
{
    public PillSize Scaled(double scale) => new(Width * scale, Height * scale, Radius * scale);
}

/// <summary>The notch's sizes and timings, as 1.x has them.</summary>
public static class NotchRules
{
    /// <summary>It comes out of, and goes back into, a thin line at the top edge.</summary>
    public static readonly PillSize Hidden = new(90, 0, 13);
    public static readonly PillSize Collapsed = new(164, 30, 13);
    public static readonly PillSize Compact = new(300, 50, 20);
    /// <summary>A message with a button.</summary>
    public static readonly PillSize Message = new(352, 50, 20);
    /// <summary>The cover, the words, the progress, the controls and the volume.</summary>
    public static readonly PillSize Expanded = new(360, 204, 28);

    /// <summary>Lyrics under the volume: three lines, the one being sung in the middle.</summary>
    public const double LyricLineHeight = 22;
    public const int LyricRows = 3;
    public static readonly PillSize ExpandedWithLyrics = new(360, Expanded.Height + LyricLineHeight * LyricRows + 10, 28);

    /// <summary>Lines light up a moment early: the eye reads ahead of the voice.</summary>
    public static readonly TimeSpan LyricsLead = TimeSpan.FromMilliseconds(250);

    /// <summary>The window: the largest pill and room for the spring to swing a little past it.</summary>
    public const double WindowWidth = 384, WindowHeight = 296;

    /// <summary>A paused player keeps the notch this long; then it goes until playback starts again.</summary>
    public static readonly TimeSpan PausedLinger = TimeSpan.FromSeconds(30);

    /// <summary>A new song opens the compact view this long.</summary>
    public static readonly TimeSpan PeekFor = TimeSpan.FromSeconds(3);

    public static double Scale(NotchSize size) => size switch
    {
        NotchSize.Small => 0.85,
        NotchSize.Large => 1.15,
        _ => 1.0,
    };

    public static PillSize SizeOf(NotchState state, bool lyrics = false) => state switch
    {
        NotchState.Collapsed => Collapsed,
        NotchState.Compact => Compact,
        NotchState.Expanded => lyrics ? ExpandedWithLyrics : Expanded,
        _ => Hidden,
    };

    /// <summary>The top of the lyric lines so the one being sung (or the first, before it) sits in the middle row.</summary>
    public static double LyricsOffset(int index) => LyricLineHeight * (1 - Math.Max(index, 0));
}

/// <summary>
/// Whether the notch is out, from what the player reports over time: while something plays, and for
/// <see cref="NotchRules.PausedLinger"/> after it pauses; never over a full-screen app. Also tells when a new song
/// starts, for the short peek.
/// </summary>
public sealed class NotchPresence
{
    private DateTimeOffset? _pausedSince;
    private string? _track;

    /// <summary>The last update brought a song that wasn't playing before.</summary>
    public bool NewTrack { get; private set; }

    public void Update(MediaInfo media, DateTimeOffset now)
    {
        NewTrack = false;
        if (!media.HasSession)
        {
            _pausedSince = null;
            _track = null;
            return;
        }
        if (media.Playing)
        {
            _pausedSince = null;
            if (media.TrackKey != _track && media.Title.Length > 0) NewTrack = true;
            _track = media.TrackKey;
        }
        else
        {
            _pausedSince ??= now;
        }
    }

    public bool Shows(MediaInfo media, DateTimeOffset now, bool fullscreen)
    {
        if (fullscreen || !media.HasSession) return false;
        if (media.Playing) return true;
        return _pausedSince is { } since && now - since < NotchRules.PausedLinger;
    }

    /// <summary>How long until a paused player's notch goes (null when nothing is waiting).</summary>
    public TimeSpan? GoesIn(MediaInfo media, DateTimeOffset now)
    {
        if (!media.HasSession || media.Playing || _pausedSince is not { } since) return null;
        var left = since + NotchRules.PausedLinger - now;
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }
}
