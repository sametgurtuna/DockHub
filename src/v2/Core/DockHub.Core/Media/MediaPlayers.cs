namespace DockHub.Core.Media;

/// <summary>A player Windows' media controls know: its id (AppUserModelID), a short name, and whether it plays.</summary>
public sealed record MediaPlayer(string Id, string Name, bool Playing, bool Current);

/// <summary>Which player the notch follows, and which audio of the computer belongs to it, as in 1.x.</summary>
public static class MediaPlayers
{
    /// <summary>
    /// The session to follow: the player chosen in the notch's list while it is still there; else the one Windows
    /// calls current; else one that plays; else the first. -1 when there is none.
    /// </summary>
    public static int Pick(IReadOnlyList<(string Id, bool Playing)> sessions, int windowsCurrent, string? chosen)
    {
        if (sessions.Count == 0) return -1;
        if (chosen is { Length: > 0 })
            for (int i = 0; i < sessions.Count; i++)
                if (string.Equals(sessions[i].Id, chosen, StringComparison.OrdinalIgnoreCase)) return i;
        if (windowsCurrent >= 0 && windowsCurrent < sessions.Count) return windowsCurrent;
        for (int i = 0; i < sessions.Count; i++)
            if (sessions[i].Playing) return i;
        return 0;
    }

    /// <summary>
    /// An audio session's process is the player's when the player's id names it ("Spotify.exe" and Spotify, "Chrome" and
    /// chrome, "MSEdge" and msedge). Names of two letters or fewer never match.
    /// </summary>
    public static bool AudioBelongsTo(string processName, string appId)
        => processName.Length > 2 && appId.Length > 0 && appId.Contains(processName, StringComparison.OrdinalIgnoreCase);

    /// <summary>The glyph of a volume level: muted or off, low, middle, high (Segoe Fluent Icons).</summary>
    public static string VolumeGlyph(double level, bool muted) =>
        muted || level <= 0 ? "\uE74F" : level < 0.34 ? "\uE993" : level < 0.67 ? "\uE994" : "\uE995";
}
