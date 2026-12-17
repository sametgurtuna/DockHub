using System.Runtime.InteropServices.WindowsRuntime;
using DockHub.Platform;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace DockHub.Dock;

/// <summary>App icons as images, loaded once per path and size (the shell's own icons, on its icon thread).</summary>
internal static class Icons
{
    private static readonly Dictionary<string, Task<ImageSource?>> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Call on the UI thread; the bitmap is made there once the pixels are ready.</summary>
    public static Task<ImageSource?> GetAsync(string path, int pixels)
    {
        // An empty path would name the desktop itself to the shell.
        if (string.IsNullOrWhiteSpace(path)) return Task.FromResult<ImageSource?>(null);
        string key = pixels + "|" + path;
        if (!Cache.TryGetValue(key, out var task))
        {
            task = LoadAsync(path, pixels);
            Cache[key] = task;
        }
        return task;
    }

    private static async Task<ImageSource?> LoadAsync(string path, int pixels)
    {
        var icon = await ShellIcons.GetAsync(Expand(path), pixels);
        if (icon is null) return null;
        var bitmap = new WriteableBitmap(icon.Width, icon.Height);
        using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(icon.Bgra);
        bitmap.Invalidate();
        return bitmap;
    }

    /// <summary>%windir% and the like in paths 1.x stored.</summary>
    private static string Expand(string path) => path.Contains('%') ? Environment.ExpandEnvironmentVariables(path) : path;
}
