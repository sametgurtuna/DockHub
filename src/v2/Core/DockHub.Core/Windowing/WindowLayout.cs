namespace DockHub.Core.Windowing;

/// <summary>A rectangle in screen pixels.</summary>
public readonly record struct ScreenBox(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;
    public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;

    public static ScreenBox FromEdges(int left, int top, int right, int bottom) => new(left, top, right - left, bottom - top);

    /// <summary>Roughly the same place (a few pixels apart, as apps round their own sizes).</summary>
    public bool Near(ScreenBox other, int tolerance = 12) =>
        Math.Abs(X - other.X) <= tolerance && Math.Abs(Y - other.Y) <= tolerance &&
        Math.Abs(Right - other.Right) <= tolerance && Math.Abs(Bottom - other.Bottom) <= tolerance;
}

/// <summary>What a window management shortcut does with the window in front.</summary>
public enum SnapAction
{
    Left,
    Right,
    Maximize,
    Center,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
    ToggleMaximize,
    NextDisplay,
    PreviousDisplay,
}

/// <summary>The zones shown while a window is dragged with Shift held.</summary>
public enum ZoneLayout
{
    Halves,
    Thirds,
    Quarters,
    /// <summary>A wide center with a narrow column on each side (1/4, 1/2, 1/4), for wide screens.</summary>
    Wide,
}

/// <summary>
/// Where windows go: snap targets for 1.x's window shortcuts and its drag zones, ported as they are so a window lands
/// where it did in 1.x. Pure arithmetic on screen pixels.
/// </summary>
public static class WindowLayout
{
    /// <summary>The widths Left and Right step through when pressed again: half, a third, two thirds.</summary>
    public static readonly double[] SideSteps = [1 / 2.0, 1 / 3.0, 2 / 3.0];

    /// <summary>The share of the work area a centered window takes.</summary>
    public const double CenterWidth = 0.6, CenterHeight = 0.75;

    /// <summary>
    /// The place for <paramref name="action"/> in the work area. <paramref name="step"/> counts presses of the same
    /// side shortcut in a row (0 = the first), so Left goes from a half to a third to two thirds and back.
    /// </summary>
    public static ScreenBox Target(SnapAction action, ScreenBox work, int step = 0)
    {
        int halfW = work.Width / 2, halfH = work.Height / 2;
        switch (action)
        {
            case SnapAction.Left:
            case SnapAction.Right:
            {
                int width = (int)Math.Round(work.Width * SideSteps[Math.Abs(step) % SideSteps.Length]);
                int x = action == SnapAction.Left ? work.X : work.Right - width;
                return new ScreenBox(x, work.Y, width, work.Height);
            }
            case SnapAction.TopLeft: return new ScreenBox(work.X, work.Y, halfW, halfH);
            case SnapAction.TopRight: return new ScreenBox(work.Right - (work.Width - halfW), work.Y, work.Width - halfW, halfH);
            case SnapAction.BottomLeft: return new ScreenBox(work.X, work.Y + halfH, halfW, work.Height - halfH);
            case SnapAction.BottomRight: return new ScreenBox(work.X + halfW, work.Y + halfH, work.Width - halfW, work.Height - halfH);
            case SnapAction.Center:
            {
                int w = (int)Math.Round(work.Width * CenterWidth), h = (int)Math.Round(work.Height * CenterHeight);
                return new ScreenBox(work.X + (work.Width - w) / 2, work.Y + (work.Height - h) / 2, w, h);
            }
            default:
                return work;
        }
    }

    /// <summary>
    /// The same place on another screen: position and size keep their share of the work area, so a left half stays
    /// a left half on a screen of another size.
    /// </summary>
    public static ScreenBox MoveToWork(ScreenBox window, ScreenBox from, ScreenBox to)
    {
        if (from.IsEmpty || to.IsEmpty) return window;
        double sx = to.Width / (double)from.Width, sy = to.Height / (double)from.Height;
        int w = Math.Min(to.Width, (int)Math.Round(window.Width * sx));
        int h = Math.Min(to.Height, (int)Math.Round(window.Height * sy));
        int x = to.X + (int)Math.Round((window.X - from.X) * sx);
        int y = to.Y + (int)Math.Round((window.Y - from.Y) * sy);
        x = Math.Clamp(x, to.X, to.Right - w);
        y = Math.Clamp(y, to.Y, to.Bottom - h);
        return new ScreenBox(x, y, w, h);
    }

    /// <summary>
    /// The window rectangle that makes the visible frame fill <paramref name="target"/>. Windows 10 and 11 windows
    /// carry an invisible resize border (and shadow) around the frame you see: <paramref name="window"/> is the window
    /// rectangle and <paramref name="frame"/> the visible frame (DWM's extended frame bounds).
    /// </summary>
    public static ScreenBox CompensateFrame(ScreenBox target, ScreenBox window, ScreenBox frame)
    {
        if (frame.IsEmpty || window.IsEmpty) return target;
        int left = Math.Max(0, frame.X - window.X), top = Math.Max(0, frame.Y - window.Y);
        int right = Math.Max(0, window.Right - frame.Right), bottom = Math.Max(0, window.Bottom - frame.Bottom);
        return ScreenBox.FromEdges(target.X - left, target.Y - top, target.Right + right, target.Bottom + bottom);
    }

    /// <summary>The layout a screen starts with: the wide one for screens past 21:9, otherwise halves.</summary>
    public static ZoneLayout DefaultLayout(ScreenBox screen) =>
        screen.Height > 0 && screen.Width / (double)screen.Height >= 2.2 ? ZoneLayout.Wide : ZoneLayout.Halves;

    /// <summary>The drag zones of a layout, left to right and top to bottom.</summary>
    public static IReadOnlyList<ScreenBox> Zones(ZoneLayout layout, ScreenBox work)
    {
        switch (layout)
        {
            case ZoneLayout.Thirds:
                return Columns(work, 1, 1, 1);
            case ZoneLayout.Quarters:
                return new[]
                {
                    Target(SnapAction.TopLeft, work), Target(SnapAction.TopRight, work),
                    Target(SnapAction.BottomLeft, work), Target(SnapAction.BottomRight, work),
                };
            case ZoneLayout.Wide:
                return Columns(work, 1, 2, 1);
            default:
                return Columns(work, 1, 1);
        }
    }

    /// <summary>The zone under a point, or -1.</summary>
    public static int HitZone(IReadOnlyList<ScreenBox> zones, int x, int y)
    {
        for (int i = 0; i < zones.Count; i++)
            if (zones[i].Contains(x, y)) return i;
        return -1;
    }

    private static ScreenBox[] Columns(ScreenBox work, params int[] weights)
    {
        int total = weights.Sum();
        var boxes = new ScreenBox[weights.Length];
        int x = work.X, used = 0;
        for (int i = 0; i < weights.Length; i++)
        {
            used += weights[i];
            int right = i == weights.Length - 1 ? work.Right : work.X + (int)Math.Round(work.Width * used / (double)total);
            boxes[i] = ScreenBox.FromEdges(x, work.Y, right, work.Bottom);
            x = right;
        }
        return boxes;
    }
}
