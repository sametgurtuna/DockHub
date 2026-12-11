using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CustomDock.Core;
using CustomDock.Native;
using Forms = System.Windows.Forms;

namespace CustomDock.Dock;

/// <summary>
/// Real refraction for Liquid Glass (opt-in): about 30 times a second the dock copies the part of the screen under
/// itself, frosts it and bends it at the edges (<see cref="LiquidLens"/>), and shows that as its background instead of
/// the Windows blur. The dock keeps itself out of screen captures meanwhile (it would otherwise see itself), so it
/// does not appear in screenshots while this is on. On battery, or where Windows can't keep the dock out of captures,
/// it stays with the light material.
/// </summary>
public partial class DockWindow
{
    private const int WDA_NONE = 0x0;
    private const int WDA_EXCLUDEFROMCAPTURE = 0x11;
    private static readonly TimeSpan RefractionFrame = TimeSpan.FromMilliseconds(33);

    private DispatcherTimer? _refractionTimer;
    private bool _refracting;
    private bool _refractionRefused;
    private LiquidLens? _lens;
    private WriteableBitmap? _refractionBitmap;
    private byte[] _captured = Array.Empty<byte>();
    private byte[] _bent = Array.Empty<byte>();
    private int _powerCheck;

    private bool RefractionWanted =>
        LiquidOn && _config.LiquidRefraction && !_refractionRefused && !OnBattery();

    private static bool OnBattery()
    {
        try
        {
            return Forms.SystemInformation.PowerStatus.PowerLineStatus == Forms.PowerLineStatus.Offline;
        }
        catch
        {
            return false;
        }
    }

    private void UpdateRefraction()
    {
        if (_hwnd == IntPtr.Zero) return;
        bool wanted = RefractionWanted;
        if (wanted == _refracting) return;
        if (wanted)
        {
            if (!SetWindowDisplayAffinity(_hwnd, WDA_EXCLUDEFROMCAPTURE))
            {
                // Older Windows: the dock would capture itself. Stay with the light material.
                _refractionRefused = true;
                Log.Info("Liquid Glass refraction needs Windows 10 2004 or later; using the light material.");
                return;
            }
            _refracting = true;
            WindowEffects.ApplyDockBackdrop(_hwnd, BackdropKind.Transparent, Colors.Transparent);
            RefractionLayer.Visibility = Visibility.Visible;
            _refractionTimer ??= CreateRefractionTimer();
            _refractionTimer.Start();
            RenderRefraction();
        }
        else
        {
            StopRefraction();
            ApplyBackdrop();
        }
    }

    private void StopRefraction()
    {
        if (!_refracting) return;
        _refracting = false;
        _refractionTimer?.Stop();
        RefractionLayer.Visibility = Visibility.Collapsed;
        RefractionLayer.Source = null;
        _refractionBitmap = null;
        _lens = null;
        _captured = _bent = Array.Empty<byte>();
        if (_hwnd != IntPtr.Zero) SetWindowDisplayAffinity(_hwnd, WDA_NONE);
    }

    private DispatcherTimer CreateRefractionTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = RefractionFrame };
        timer.Tick += (_, _) =>
        {
            // Unplugging the charger turns it off; plugging in again turns it back on (checked about once a second).
            if (++_powerCheck >= 30)
            {
                _powerCheck = 0;
                if (!RefractionWanted)
                {
                    UpdateRefraction();
                    return;
                }
            }
            RenderRefraction();
        };
        return timer;
    }

    private void RenderRefraction()
    {
        if (!_refracting || !IsVisible || !NativeMethods.GetWindowRect(_hwnd, out var rect)) return;
        int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0 || width > 8192 || height > 8192) return;
        // Hidden off the screen edge (auto-hide): nothing to show.
        if (!_shown && _surface.AutoHide) return;

        // Worked out at half the screen's resolution and drawn stretched: the glass is frosted, so nothing is lost, and
        // a frame costs a quarter as much.
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX / 2;
        int w = Math.Max(1, width / 2), h = Math.Max(1, height / 2);
        if (_lens is null || _lens.Width != w || _lens.Height != h)
        {
            bool floating = _surface.Layout == DockLayout.Floating;
            _lens = new LiquidLens(w, h, radius: floating ? 8 * scale : 0, depth: 14 * scale, bend: 9 * scale);
            _captured = new byte[w * h * 4];
            _bent = new byte[w * h * 4];
            _refractionBitmap = new WriteableBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Bgr32, null);
            RefractionLayer.Source = _refractionBitmap;
        }

        if (!CaptureScreen(rect.Left, rect.Top, width, height, w, h, _captured)) return;
        LiquidLens.Frost(_captured, w, h, Math.Max(1, (int)Math.Round(3 * scale)));
        _lens.Render(_captured, _bent);
        _refractionBitmap!.WritePixels(new Int32Rect(0, 0, w, h), _bent, w * 4, 0);
    }

    /// <summary>
    /// Copies a part of the screen (physical pixels) into <paramref name="target"/> as BGRA, rows top down, shrunk to
    /// <paramref name="outWidth"/> by <paramref name="outHeight"/> (averaging, not skipping pixels).
    /// </summary>
    private static bool CaptureScreen(int left, int top, int width, int height, int outWidth, int outHeight, byte[] target)
    {
        IntPtr screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return false;
        IntPtr memory = IntPtr.Zero, bitmap = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            memory = CreateCompatibleDC(screen);
            var info = new BITMAPINFO
            {
                biSize = Marshal.SizeOf<BITMAPINFO>(),
                biWidth = outWidth,
                biHeight = -outHeight, // top down
                biPlanes = 1,
                biBitCount = 32,
            };
            bitmap = CreateDIBSection(screen, ref info, 0, out var bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero) return false;
            old = SelectObject(memory, bitmap);
            SetStretchBltMode(memory, HALFTONE);
            SetBrushOrgEx(memory, 0, 0, IntPtr.Zero);
            if (!StretchBlt(memory, 0, 0, outWidth, outHeight, screen, left, top, width, height, SRCCOPY | CAPTUREBLT)) return false;
            Marshal.Copy(bits, target, 0, outWidth * outHeight * 4);
            return true;
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(memory, old);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (memory != IntPtr.Zero) DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private const int SRCCOPY = 0x00CC0020;
    private const int CAPTUREBLT = 0x40000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public int biSize;
        public int biWidth;
        public int biHeight;
        public short biPlanes;
        public short biBitCount;
        public int biCompression;
        public int biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public int biClrUsed;
        public int biClrImportant;
        public int bmiColors;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, int affinity);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO info, uint usage, out IntPtr bits, IntPtr section, uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr obj);

    private const int HALFTONE = 4;

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StretchBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int sx, int sy, int sw, int sh, int rop);

    [DllImport("gdi32.dll")]
    private static extern int SetStretchBltMode(IntPtr dc, int mode);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr previous);
}
