using DockHub.Core.Diagnostics;
using DockHub.Platform;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace DockHub.Pointing;

/// <summary>
/// Windows at times reports a mouse move that didn't happen (seen in the measurement: the same point of whichever window,
/// a few times a second). It drew spikes and kept the dock from hiding. The mouse's real place tells them apart.
/// </summary>
internal static class MousePlace
{
    /// <summary>Moves farther than this at once are looked at, in DIP.</summary>
    private const double Jump = 60;

    /// <summary>How many moves were left out, and what the last one looked like (measurement).</summary>
    public static int Ignored { get; private set; }
    public static string LastIgnored { get; private set; } = "none";

    /// <summary>False for a mouse event while the mouse is outside this rectangle (physical pixels). Touch and pen always count.</summary>
    public static bool IsIn(PointerRoutedEventArgs e, UIElement on, int x, int y, int width, int height)
    {
        var at = e.GetCurrentPoint(on);
        if (at.PointerDeviceType != PointerDeviceType.Mouse || !Win32.GetCursorPos(out var mouse)) return true;
        if (mouse.X >= x && mouse.X < x + width && mouse.Y >= y && mouse.Y < y + height) return true;
        Ignore(e, at, mouse);
        return false;
    }

    /// <summary>False for a mouse event that leaps away from the last place while the mouse itself is still nearer to that.</summary>
    public static bool Follows(PointerRoutedEventArgs e, UIElement on, Point last)
    {
        var at = e.GetCurrentPoint(on);
        if (at.PointerDeviceType != PointerDeviceType.Mouse || Distance(at.Position, last) < Jump) return true;
        if (on.XamlRoot is not { } root || !Win32.GetCursorPos(out var mouse)) return true;
        nint window = Microsoft.UI.Win32Interop.GetWindowFromWindowId(root.ContentIslandEnvironment.AppWindowId);
        if (!Win32.GetWindowRect(window, out var frame)) return true;
        // DockHub's sheets have no frame: their content begins at the window's corner.
        var corner = on.TransformToVisual(null).TransformPoint(new Point(0, 0));
        double scale = root.RasterizationScale;
        var real = new Point((mouse.X - frame.Left) / scale - corner.X, (mouse.Y - frame.Top) / scale - corner.Y);
        if (Distance(real, at.Position) <= Distance(real, last)) return true;
        Ignore(e, at, mouse);
        return false;
    }

    private static double Distance(Point a, Point b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

    private static void Ignore(PointerRoutedEventArgs e, PointerPoint at, Win32.POINT mouse)
    {
        LastIgnored = $"{at.Position.X:0},{at.Position.Y:0} with the mouse at {mouse.X},{mouse.Y}, generated {e.IsGenerated}, pointer {at.PointerId}";
        if (Ignored++ == 0) Log.Info($"left out a mouse move that didn't happen: {LastIgnored}");
    }
}
