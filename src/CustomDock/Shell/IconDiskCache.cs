using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CustomDock.Core;

namespace CustomDock.Shell;

/// <summary>
/// The dock's pinned app icons, kept on disk so the dock shows the real icons in its first frame after sign-in, when
/// asking Windows for them takes a while (the shell is still starting). The dock shows the saved copy at once, loads
/// the icon from Windows when it is idle, and saves it again only if it changed (an app update).
/// </summary>
public static class IconDiskCache
{
    /// <summary>More saved icons than this: the ones not used for longest go.</summary>
    private const int MaxFiles = 400;

    private static readonly string Dir = Path.Combine(AppPaths.CacheDir, "icons");
    private static bool s_trimmed;

    /// <summary>The file name for an item's icon at a size (a hash of its path, arguments and the size).</summary>
    internal static string KeyFor(string path, string? arguments, int sizePx)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{path.ToUpperInvariant()}|{arguments}|{sizePx}"));
        return Convert.ToHexString(bytes, 0, 12).ToLowerInvariant() + ".png";
    }

    public static ImageSource? Load(DockItem item, int sizePx)
    {
        if (item.Path is not { Length: > 0 } path) return null;
        string file = Path.Combine(Dir, KeyFor(path, item.Arguments, sizePx));
        try
        {
            if (!File.Exists(file)) return null;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.UriSource = new Uri(file);
            image.EndInit();
            image.Freeze();
            File.SetLastAccessTimeUtc(file, DateTime.UtcNow);
            return image;
        }
        catch (Exception ex)
        {
            Log.Debug($"Saved icon could not be read ({ex.Message}): {path}");
            TryDelete(file);
            return null;
        }
    }

    /// <summary>Saves the icon Windows gave (in the background), if it differs from the saved one.</summary>
    public static void Save(DockItem item, int sizePx, ImageSource icon)
    {
        if (item.Path is not { Length: > 0 } path || icon is not BitmapSource bitmap) return;
        if (!bitmap.IsFrozen)
        {
            if (!bitmap.CanFreeze) return;
            bitmap = bitmap.Clone();
            bitmap.Freeze();
        }
        string file = Path.Combine(Dir, KeyFor(path, item.Arguments, sizePx));
        _ = Task.Run(() =>
        {
            try
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = new MemoryStream();
                encoder.Save(stream);
                var bytes = stream.ToArray();
                if (File.Exists(file) && File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes))
                {
                    File.SetLastAccessTimeUtc(file, DateTime.UtcNow);
                    return;
                }
                Directory.CreateDirectory(Dir);
                string temp = file + ".tmp";
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, file, overwrite: true);
                TrimOnce();
            }
            catch (Exception ex)
            {
                Log.Debug($"Icon could not be saved ({ex.Message}): {path}");
            }
        });
    }

    private static void TrimOnce()
    {
        if (s_trimmed) return;
        s_trimmed = true;
        var files = new DirectoryInfo(Dir).GetFiles("*.png");
        if (files.Length <= MaxFiles) return;
        foreach (var old in files.OrderByDescending(f => f.LastAccessTimeUtc).Skip(MaxFiles))
            TryDelete(old.FullName);
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch
        {
            // In use or already gone: the next save replaces it.
        }
    }
}
