using static DockHub.Platform.Win32;

namespace DockHub.Platform;

/// <summary>What is on screen, for the measurement's screenshots.</summary>
public static class ScreenCapture
{
    /// <summary>The screen's pixels in a rectangle (physical pixels), top-down BGRA.</summary>
    public static byte[] Capture(RECT r)
    {
        nint screen = GetDC(0);
        nint memory = CreateCompatibleDC(screen);
        nint bitmap = CreateCompatibleBitmap(screen, r.Width, r.Height);
        nint old = SelectObject(memory, bitmap);
        const uint SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;
        BitBlt(memory, 0, 0, r.Width, r.Height, screen, r.Left, r.Top, SRCCOPY | CAPTUREBLT);
        SelectObject(memory, old);
        var info = new BITMAPINFOHEADER { biSize = System.Runtime.InteropServices.Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = r.Width, biHeight = -r.Height, biPlanes = 1, biBitCount = 32 };
        var pixels = new byte[r.Width * r.Height * 4];
        GetDIBits(memory, bitmap, 0, (uint)r.Height, pixels, ref info, 0);
        DeleteObject(bitmap);
        DeleteDC(memory);
        ReleaseDC(0, screen);
        return pixels;
    }

    /// <summary>Captures a rectangle into a PNG file.</summary>
    public static void Save(string path, RECT r) => Png.Write(path, Capture(r), r.Width, r.Height);
}
