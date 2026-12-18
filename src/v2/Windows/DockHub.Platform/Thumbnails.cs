using System.Runtime.InteropServices;

namespace DockHub.Platform;

/// <summary>
/// A live picture of another window, drawn by DWM into one of ours (the taskbar's previews work the same way). DWM
/// draws it over our content, so it costs us nothing per frame.
/// </summary>
public sealed class Thumbnail : IDisposable
{
    /// <summary>
    /// Shows one window alone, the others faded to glass, as the taskbar does when the pointer rests on a preview
    /// (Aero Peek); <paramref name="from"/> stays on top. Off again with null. DWM has no documented call for this: the
    /// taskbar's own (dwmapi #113) is used, and a failure only means no peek.
    /// </summary>
    public static bool Peek(nint? window, nint from)
    {
        try
        {
            LastPeekResult = DwmpActivateLivePreview(window is null ? 0u : 1u, window ?? 0, from, 3, 0);
            return LastPeekResult == 0;
        }
        catch (Exception e)
        {
            LastPeekResult = e.HResult;
            return false;
        }
    }

    /// <summary>What DWM answered the last peek (0: done), for the log.</summary>
    public static int LastPeekResult { get; private set; }

    [DllImport("dwmapi.dll", EntryPoint = "#113")]
    private static extern int DwmpActivateLivePreview(uint on, nint window, nint topmost, uint kind, nint reserved);

    private nint _handle;

    private Thumbnail(nint handle) => _handle = handle;

    /// <summary>Null when DWM refuses (the window is gone, or is not a top-level window).</summary>
    public static Thumbnail? Of(nint source, nint into) =>
        DwmRegisterThumbnail(into, source, out nint handle) == 0 && handle != 0 ? new Thumbnail(handle) : null;

    /// <summary>The source window's size in pixels; empty when unknown.</summary>
    public (int Width, int Height) SourceSize =>
        _handle != 0 && DwmQueryThumbnailSourceSize(_handle, out var size) == 0 ? (size.X, size.Y) : (0, 0);

    /// <summary>
    /// Draws the picture inside a box (pixels, relative to the window it is drawn into), as large as it fits with its
    /// own proportions and centered. Returns the rectangle it took.
    /// </summary>
    public Win32.RECT Fit(Win32.RECT box)
    {
        var (width, height) = SourceSize;
        var place = box;
        if (width > 0 && height > 0 && box.Width > 0 && box.Height > 0)
        {
            double scale = Math.Min((double)box.Width / width, (double)box.Height / height);
            int w = Math.Max(1, (int)Math.Round(width * scale)), h = Math.Max(1, (int)Math.Round(height * scale));
            place.Left = box.Left + (box.Width - w) / 2;
            place.Top = box.Top + (box.Height - h) / 2;
            place.Right = place.Left + w;
            place.Bottom = place.Top + h;
        }
        var properties = new Properties
        {
            Flags = RectDestination | Visible | Opacity | SourceClientAreaOnly,
            Destination = place,
            Opacity = 255,
            Visible = 1,
            SourceClientAreaOnly = 0,
        };
        if (_handle != 0) DwmUpdateThumbnailProperties(_handle, ref properties);
        return place;
    }

    public void Dispose()
    {
        if (_handle == 0) return;
        DwmUnregisterThumbnail(_handle);
        _handle = 0;
    }

    private const uint RectDestination = 0x1, Opacity = 0x4, Visible = 0x8, SourceClientAreaOnly = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct Properties
    {
        public uint Flags;
        public Win32.RECT Destination;
        public Win32.RECT Source;
        public byte Opacity;
        public int Visible;
        public int SourceClientAreaOnly;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmRegisterThumbnail(nint destination, nint source, out nint thumbnail);

    [DllImport("dwmapi.dll")]
    private static extern int DwmUnregisterThumbnail(nint thumbnail);

    [DllImport("dwmapi.dll")]
    private static extern int DwmUpdateThumbnailProperties(nint thumbnail, ref Properties properties);

    [DllImport("dwmapi.dll")]
    private static extern int DwmQueryThumbnailSourceSize(nint thumbnail, out Win32.POINT size);
}
