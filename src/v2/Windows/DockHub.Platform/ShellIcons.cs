using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using DockHub.Core.Diagnostics;
using static DockHub.Platform.Win32;

namespace DockHub.Platform;

/// <summary>A picture in premultiplied BGRA, top-down.</summary>
public sealed record IconPixels(int Width, int Height, byte[] Bgra);

/// <summary>
/// Icons as Explorer shows them, for files, shortcuts, folders and Store apps ("shell:AppsFolder\..."), from the
/// shell's own image factory. Done one at a time on a background STA thread (some shell extensions need one), so
/// the dock never waits for an icon.
/// </summary>
public static class ShellIcons
{
    private static readonly BlockingCollection<(string Path, int Size, TaskCompletionSource<IconPixels?> Done)> Queue = [];
    private static Thread? _thread;

    /// <summary>The icon at about <paramref name="size"/> physical pixels; null when the shell has none.</summary>
    public static Task<IconPixels?> GetAsync(string path, int size)
    {
        var done = new TaskCompletionSource<IconPixels?>(TaskCreationOptions.RunContinuationsAsynchronously);
        EnsureThread();
        Queue.Add((path, size, done));
        return done.Task;
    }

    private static void EnsureThread()
    {
        if (_thread is not null) return;
        lock (Queue)
        {
            if (_thread is not null) return;
            _thread = new Thread(Work) { IsBackground = true, Name = "DockHub.Icons", Priority = ThreadPriority.BelowNormal };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }
    }

    private static void Work()
    {
        foreach (var (path, size, done) in Queue.GetConsumingEnumerable())
        {
            try { done.TrySetResult(Load(path, size)); }
            catch (Exception e)
            {
                Log.Warn($"icon {Path.GetFileName(path)}: {e.GetType().Name}: {e.Message}");
                done.TrySetResult(null);
            }
        }
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SIZE size, int flags, out nint bitmap);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType, bmWidth, bmHeight, bmWidthBytes;
        public short bmPlanes, bmBitsPixel;
        public nint bmBits;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, nint bindContext, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

    [DllImport("gdi32.dll")]
    private static extern int GetObject(nint handle, int size, out BITMAP bitmap);

    private const int SIIGBF_ICONONLY = 0x4, SIIGBF_BIGGERSIZEOK = 0x1;

    private static IconPixels? Load(string path, int size)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(path, 0, ref iid, out var factory) != 0 || factory is null) return null;
        try
        {
            if (factory.GetImage(new SIZE { cx = size, cy = size }, SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK, out nint bitmap) != 0 || bitmap == 0) return null;
            try { return Pixels(bitmap); }
            finally { DeleteObject(bitmap); }
        }
        finally { Marshal.ReleaseComObject(factory); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO { public int fIcon, xHotspot, yHotspot; public nint hbmMask, hbmColor; }

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(nint icon, out ICONINFO info);

    /// <summary>An icon handle's picture (another program's too); null for one that can't be read.</summary>
    public static IconPixels? FromHandle(nint icon)
    {
        if (!GetIconInfo(icon, out var info)) return null;
        try
        {
            return info.hbmColor == 0 ? null : Pixels(info.hbmColor, info.hbmMask);
        }
        finally
        {
            if (info.hbmColor != 0) DeleteObject(info.hbmColor);
            if (info.hbmMask != 0) DeleteObject(info.hbmMask);
        }
    }

    private static byte[]? Bits(nint bitmap, int width, int height)
    {
        var header = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32 };
        var bgra = new byte[width * height * 4];
        nint screen = GetDC(0);
        try { return GetDIBits(screen, bitmap, 0, (uint)height, bgra, ref header, 0) == 0 ? null : bgra; }
        finally { ReleaseDC(0, screen); }
    }

    /// <param name="mask">For a picture without alpha: white where nothing is drawn (0: none, all opaque).</param>
    private static IconPixels? Pixels(nint bitmap, nint mask = 0)
    {
        if (GetObject(bitmap, Marshal.SizeOf<BITMAP>(), out var info) == 0 || info.bmWidth <= 0 || info.bmHeight == 0) return null;
        int width = info.bmWidth, height = Math.Abs(info.bmHeight);
        if (Bits(bitmap, width, height) is not { } bgra) return null;

        // Some icons come without alpha (all zero): those are opaque. Others come straight, not premultiplied.
        bool anyAlpha = false, straight = false;
        for (int i = 0; i < bgra.Length; i += 4)
        {
            byte a = bgra[i + 3];
            if (a != 0) anyAlpha = true;
            if (bgra[i] > a || bgra[i + 1] > a || bgra[i + 2] > a) straight = true;
        }
        var holes = !anyAlpha && mask != 0 ? Bits(mask, width, height) : null;
        for (int i = 0; i < bgra.Length; i += 4)
        {
            if (!anyAlpha)
            {
                if (holes is not null && holes[i] != 0)
                {
                    bgra[i] = bgra[i + 1] = bgra[i + 2] = 0;
                    continue;
                }
                bgra[i + 3] = 255;
                continue;
            }
            if (!straight) continue;
            int alpha = bgra[i + 3];
            bgra[i] = (byte)(bgra[i] * alpha / 255);
            bgra[i + 1] = (byte)(bgra[i + 1] * alpha / 255);
            bgra[i + 2] = (byte)(bgra[i + 2] * alpha / 255);
        }
        return new IconPixels(width, height, bgra);
    }
}
