using System.IO.Compression;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CustomDock.Core;
using CustomDock.Native;

namespace CustomDock.Services;

/// <summary>
/// The icon pack in use (Settings › Dock › Icon pack): a folder of pictures named after apps, or an imported .dockicons
/// file unpacked under data\iconpacks. Pinned apps whose name matches use the pack's picture; the rest keep their own.
/// </summary>
public static class IconPackService
{
    /// <summary>The picture types read, best first.</summary>
    private static readonly string[] Extensions = { ".png", ".ico", ".jpg", ".jpeg", ".bmp" };
    private const int MaxEntries = 4000;
    private const long MaxBytes = 100L * 1024 * 1024;

    private static string _folder = "";
    private static string[] _files = Array.Empty<string>();
    private static IconPack.Manifest? _manifest;
    private static readonly Dictionary<(string File, int Size), ImageSource?> s_images = new();
    private static bool _loaded;

    public static string PacksDir => Path.Combine(AppPaths.DataDir, "iconpacks");

    /// <summary>Reads the pack named in the settings again (after it changed).</summary>
    public static void Reload()
    {
        _loaded = true;
        s_images.Clear();
        _folder = AppServices.Config.IconPack;
        _files = Array.Empty<string>();
        _manifest = null;
        if (_folder.Length == 0) return;
        try
        {
            if (!Directory.Exists(_folder))
            {
                Log.Warn($"Icon pack folder is missing: {_folder}");
                return;
            }
            _files = Directory.GetFiles(_folder).Select(Path.GetFileName).OfType<string>().ToArray();
            string manifest = Path.Combine(_folder, IconPack.ManifestName);
            if (File.Exists(manifest)) _manifest = IconPack.ParseManifest(File.ReadAllText(manifest));
            Log.Info($"Icon pack: {Name(_folder)} ({Count} pictures)");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Icon pack could not be read: {ex.Message}");
        }
    }

    /// <summary>How many pictures the pack in use has.</summary>
    public static int Count => _files.Count(f => Extensions.Any(e => f.EndsWith(e, StringComparison.OrdinalIgnoreCase)));

    /// <summary>The pack's own name (from icons.json) or its folder's.</summary>
    public static string Name(string folder)
    {
        try
        {
            string manifest = Path.Combine(folder, IconPack.ManifestName);
            if (File.Exists(manifest) && IconPack.ParseManifest(File.ReadAllText(manifest)).Name is { Length: > 0 } name) return name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return Path.GetFileName(folder.TrimEnd('\\', '/'));
    }

    /// <summary>The pack's picture for a pinned item, or null to use the app's own icon.</summary>
    public static ImageSource? For(DockItem item, int sizePx)
    {
        if (!_loaded) Reload();
        if (_files.Length == 0 || string.IsNullOrWhiteSpace(item.Path)) return null;
        string? target = null;
        if (item.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            try { target = ShellIcons.ReadShortcutInfo(item.Path).Target; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
        }
        var keys = new[] { target is null ? null : Path.GetFileName(target), Path.GetFileName(item.Path), item.Name };
        if (IconPack.Resolve(_files, _manifest, keys, Extensions) is not { } file) return null;
        if (s_images.TryGetValue((file, sizePx), out var cached)) return cached;
        var image = Load(Path.Combine(_folder, file), sizePx);
        s_images[(file, sizePx)] = image;
        return image;
    }

    private static ImageSource? Load(string path, int sizePx)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            // An .ico holds several sizes: the smallest that is still at least as big as the button, else the biggest.
            var frame = decoder.Frames.Where(f => f.PixelWidth >= sizePx).OrderBy(f => f.PixelWidth).FirstOrDefault()
                        ?? decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
            BitmapSource result = frame;
            if (frame.PixelWidth > sizePx * 2)
            {
                double scale = (double)sizePx / frame.PixelWidth;
                result = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
            }
            result.Freeze();
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException)
        {
            Log.Warn($"Icon pack picture could not be read ({Path.GetFileName(path)}): {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Unpacks a .dockicons file under data\iconpacks and returns its folder. Only pictures and icons.json are taken,
    /// nothing outside the folder (entries with ".." are skipped), and a pack can't be bigger than 100 MB.
    /// </summary>
    public static string Import(string file)
    {
        using var zip = ZipFile.OpenRead(file);
        if (zip.Entries.Count > MaxEntries) throw new InvalidDataException(L.T("The icon pack has too many files."));
        if (zip.Entries.Sum(e => e.Length) > MaxBytes) throw new InvalidDataException(L.T("The icon pack is too big."));

        string name = Path.GetFileNameWithoutExtension(file);
        var manifestEntry = zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, IconPack.ManifestName, StringComparison.OrdinalIgnoreCase));
        if (manifestEntry is not null)
        {
            using var reader = new StreamReader(manifestEntry.Open());
            if (IconPack.ParseManifest(reader.ReadToEnd()).Name is { Length: > 0 } own) name = own;
        }
        Directory.CreateDirectory(PacksDir);
        string folder = Path.Combine(PacksDir, IconPack.FolderName(name));
        for (int i = 2; Directory.Exists(folder); i++) folder = Path.Combine(PacksDir, IconPack.FolderName($"{name} {i}"));
        Directory.CreateDirectory(folder);

        int pictures = 0;
        foreach (var entry in zip.Entries)
        {
            // Pictures sit at the top of the pack; a pack zipped with its folder keeps them one level down.
            if (IconPack.SafeEntryPath(entry.FullName) is not { } relative) continue;
            string fileName = Path.GetFileName(relative);
            bool picture = Extensions.Any(e => fileName.EndsWith(e, StringComparison.OrdinalIgnoreCase));
            if (!picture && !string.Equals(fileName, IconPack.ManifestName, StringComparison.OrdinalIgnoreCase)) continue;
            string destination = Path.Combine(folder, fileName);
            if (File.Exists(destination)) continue;
            entry.ExtractToFile(destination);
            if (picture) pictures++;
        }
        if (pictures == 0)
        {
            Directory.Delete(folder, recursive: true);
            throw new InvalidDataException(L.T("No pictures were found in the icon pack."));
        }
        return folder;
    }
}
