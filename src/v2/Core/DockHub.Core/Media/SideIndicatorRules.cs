namespace DockHub.Core.Media;

/// <summary>What the side indicator shows: nothing, the thin line under the pointer, the level column, or the mixer.</summary>
public enum IndicatorMode
{
    Hidden,
    Line,
    Indicator,
    Mixer,
}

/// <summary>
/// The rules of 1.x's side indicator (volume, brightness and the microphone at the right edge of the screen, with the
/// mixer beside it), apart from the window so they can be tested. Sizes are in DIP, at the right edge.
/// </summary>
public static class SideIndicatorRules
{
    public const double ColumnWidth = 48, ColumnHeight = 204;
    public const double MixerWidth = 392, MinMixerHeight = 204, MaxMixerHeight = 470;
    public const double RowHeight = 46, HeaderHeight = 44;
    /// <summary>The window: large while the mixer is open, small otherwise (so it costs little to draw).</summary>
    public const double LargeWidth = 424, LargeHeight = 500, SmallWidth = 64, SmallHeight = 236;
    public const double LineHeight = 120;

    public static readonly PillSize Hidden = new(0, LineHeight, 0);
    public static readonly PillSize Line = new(5, LineHeight, 2.5);
    public static readonly PillSize Indicator = new(ColumnWidth, ColumnHeight, ColumnWidth / 2);

    /// <summary>How long a change stays on screen once the pointer is not on it.</summary>
    public static readonly TimeSpan ShowFor = TimeSpan.FromSeconds(2.5);

    /// <summary>How long the pointer rests on the line before the volume shows.</summary>
    public static readonly TimeSpan Dwell = TimeSpan.FromMilliseconds(220);

    /// <summary>The wheel's steps on the column: the volume's and the brightness's.</summary>
    public const double VolumeStep = 0.02, BrightnessStep = 0.05;

    public static PillSize SizeOf(IndicatorMode mode, double mixerHeight) => mode switch
    {
        IndicatorMode.Line => Line,
        IndicatorMode.Indicator => Indicator,
        IndicatorMode.Mixer => new PillSize(MixerWidth, mixerHeight, 26),
        _ => Hidden,
    };

    /// <summary>The mixer is as tall as its apps (one row when there are none), within its bounds.</summary>
    public static double MixerHeight(int apps) => Math.Clamp(HeaderHeight + 6 + 10 + Math.Max(1, apps) * RowHeight + 4, MinMixerHeight, MaxMixerHeight);

    /// <summary>The level at a point of the bar, 0 at the bottom and 1 at the top, in hundredths.</summary>
    public static double LevelAt(double y, double height) => height <= 0 ? 0 : Math.Round(Math.Clamp(1 - y / height, 0, 1), 2);

    /// <summary>A level meter's next value: it rises at once and falls back slowly; very small is nothing.</summary>
    public static double Meter(double shown, float peak, bool muted)
    {
        double target = muted ? 0 : Math.Sqrt(Math.Clamp(peak, 0, 1));
        double next = shown + (target - shown) * (target > shown ? 0.6 : 0.18);
        return next < 0.003 ? 0 : next;
    }

    /// <summary>
    /// Core Audio's id inside WinRT's device interface path (the mixer's output list comes from WinRT, the choice of the
    /// default goes to Core Audio): <c>\\?\SWD#MMDEVAPI#{0.0.0.00000000}.{guid}#{e6327cad-...}</c> holds
    /// <c>{0.0.0.00000000}.{guid}</c>. Anything else is returned as it is.
    /// </summary>
    public static string EndpointId(string id)
    {
        const string marker = "MMDEVAPI#";
        int start = id.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return id;
        start += marker.Length;
        int end = id.IndexOf('#', start);
        return end < 0 ? id[start..] : id[start..end];
    }

    /// <summary>
    /// The mixer's order, fixed while it is open: apps with sound right now first, then the other open ones, the system
    /// sounds last, by name within each.
    /// </summary>
    public static IReadOnlyList<T> MixerOrder<T>(IEnumerable<T> apps, Func<T, (float Peak, bool Active, bool System, string Name)> describe) => apps
        .Select(app => (App: app, Info: describe(app)))
        .OrderByDescending(a => a.Info.Peak > 0.002f)
        .ThenByDescending(a => a.Info.Active)
        .ThenBy(a => a.Info.System)
        .ThenBy(a => a.Info.Name, StringComparer.CurrentCultureIgnoreCase)
        .Select(a => a.App)
        .ToList();
}
