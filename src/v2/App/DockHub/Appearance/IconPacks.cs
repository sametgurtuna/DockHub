using System.IO.Compression;
using System.Runtime.InteropServices.WindowsRuntime;
using DockHub.Core.Appearance;
using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;
using DockHub.Platform;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;

namespace DockHub.Appearance;

/// <summary>
/// 1.x's icon packs: a folder of pictures named after apps, or a .dockicons file unpacked under data\iconpacks. Pinned
/// apps whose name matches use the pack's picture, the others keep their own. Nothing is read while no pack is chosen.
/// </summary>
internal static class IconPacks
{
    private static readonly string[] Extensions = { ".png", ".ico", ".jpg", ".jpeg", ".bmp" };
    private const int MaxEntries = 4000;
    private const long MaxBytes = 100L * 1024 * 1024;

    private static string _folder = "";
    private static string[] _files = Array.Empty<string>();
    private static IconPack.Manifest? _manifest;
    private static readonly Dictionary<string, Task<ImageSource?>> Images = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many pictures the pack in use has.</summary>
    public static int Count => _files.Count(IsPicture);

    private static bool IsPicture(string file) => Extensions.Any(e => file.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>Reads the pack in the settings (at start and when it changes).</summary>
    public static void Use(string folder)
    {
        _folder = folder;
        _files = Array.Empty<string>();
        _manifest = null;
        Images.Clear();
        if (folder.Length == 0) return;
        try
        {
            if (!Directory.Exists(folder))
            {
                Log.Warn("icon pack: the folder is missing");
                return;
            }
            _files = Directory.GetFiles(folder).Select(f => Path.GetFileName(f)).ToArray();
            _manifest = ManifestOf(folder);
            Log.Info($"icon pack: {Count} pictures");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn("icon pack: " + e.Message);
        }
    }

    private static IconPack.Manifest? ManifestOf(string folder)
    {
        string file = Path.Combine(folder, IconPack.ManifestName);
        return File.Exists(file) ? IconPack.ParseManifest(File.ReadAllText(file)) : null;
    }

    /// <summary>The pack's own name (icons.json), else its folder's.</summary>
    public static string Name(string folder) =>
        folder == _folder && _manifest?.Name is { Length: > 0 } name ? name : Path.GetFileName(folder.TrimEnd('\\', '/'));

    /// <summary>The icon of a pinned app: the pack's picture, or else the app's own.</summary>
    public static async Task<ImageSource?> IconAsync(DockItemNode node, int pixels) =>
        (For(node, pixels) is { } packed ? await packed : null) ?? await Dock.Icons.GetAsync(node.Path ?? "", pixels);

    private static Task<ImageSource?>? For(DockItemNode node, int pixels)
    {
        if (_files.Length == 0 || string.IsNullOrWhiteSpace(node.Path)) return null;
        string? target = node.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? AppResolver.ReadShortcut(node.Path)?.Target : null;
        var keys = new[] { target is null ? null : Path.GetFileName(target), Path.GetFileName(node.Path), node.Name };
        if (IconPack.Resolve(_files, _manifest, keys, Extensions) is not { } file) return null;
        string key = pixels + "|" + file;
        if (!Images.TryGetValue(key, out var task)) Images[key] = task = LoadAsync(Path.Combine(_folder, file), pixels);
        return task;
    }

    private static async Task<ImageSource?> LoadAsync(string path, int pixels)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var decoder = await BitmapDecoder.CreateAsync(stream.AsRandomAccessStream());
            // An .ico holds several sizes: the smallest that is still big enough, else the biggest.
            BitmapFrame? best = null;
            for (uint i = 0; i < decoder.FrameCount; i++)
            {
                var frame = await decoder.GetFrameAsync(i);
                if (best is null || (frame.PixelWidth >= pixels ? best.PixelWidth < pixels || frame.PixelWidth < best.PixelWidth : frame.PixelWidth > best.PixelWidth)) best = frame;
            }
            if (best is null) return null;
            double scale = Math.Min(1, (double)pixels / Math.Max(best.PixelWidth, best.PixelHeight));
            var transform = new BitmapTransform
            {
                ScaledWidth = (uint)Math.Max(1, Math.Round(best.PixelWidth * scale)),
                ScaledHeight = (uint)Math.Max(1, Math.Round(best.PixelHeight * scale)),
                InterpolationMode = BitmapInterpolationMode.Fant,
            };
            var data = await best.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            var bitmap = new WriteableBitmap((int)transform.ScaledWidth, (int)transform.ScaledHeight);
            using (var target = bitmap.PixelBuffer.AsStream()) target.Write(data.DetachPixelData());
            bitmap.Invalidate();
            return bitmap;
        }
        catch (Exception e)
        {
            // A picture Windows can't read: the app keeps its own icon.
            Log.Warn($"icon pack: {Path.GetFileName(path)}: {e.Message.Split('\n')[0].Trim()}");
            return null;
        }
    }

    /// <summary>
    /// Unpacks a .dockicons file (a zip) and returns its folder. Only pictures and icons.json are taken, nothing goes
    /// outside the folder, and a pack is at most 100 MB, counted as it is unpacked.
    /// </summary>
    /// <exception cref="InvalidDataException">With an English text for the user.</exception>
    public static string Import(string file, string dataFolder)
    {
        using var zip = ZipFile.OpenRead(file);
        if (zip.Entries.Count > MaxEntries) throw new InvalidDataException("The icon pack has too many files.");
        if (zip.Entries.Sum(e => e.Length) > MaxBytes) throw new InvalidDataException("The icon pack is too big.");
        string name = Path.GetFileNameWithoutExtension(file);
        if (zip.Entries.FirstOrDefault(e => e.FullName.Equals(IconPack.ManifestName, StringComparison.OrdinalIgnoreCase)) is { Length: < 1024 * 1024 } entry)
        {
            using var reader = new StreamReader(entry.Open());
            if (IconPack.ParseManifest(reader.ReadToEnd()).Name is { Length: > 0 } own) name = own;
        }
        string packs = Path.Combine(dataFolder, "iconpacks");
        string folder = Path.Combine(packs, IconPack.FolderName(name));
        for (int i = 2; Directory.Exists(folder); i++) folder = Path.Combine(packs, IconPack.FolderName($"{name} {i}"));
        Directory.CreateDirectory(folder);
        bool done = false;
        try
        {
            int pictures = 0;
            long room = MaxBytes;
            foreach (var item in zip.Entries)
            {
                // Pictures sit at the top; a pack zipped with its folder keeps them one level down.
                if (IconPack.SafeEntryPath(item.FullName) is not { } relative) continue;
                string target = Path.GetFileName(relative);
                bool picture = IsPicture(target);
                if (!picture && !target.Equals(IconPack.ManifestName, StringComparison.OrdinalIgnoreCase)) continue;
                string path = Path.Combine(folder, target);
                if (File.Exists(path)) continue;
                using (var from = item.Open())
                using (var to = File.Create(path))
                {
                    var buffer = new byte[81920];
                    for (int read; (read = from.Read(buffer)) > 0;)
                    {
                        // What the zip says about its sizes may not be so.
                        if ((room -= read) < 0) throw new InvalidDataException("The icon pack is too big.");
                        to.Write(buffer, 0, read);
                    }
                }
                if (picture) pictures++;
            }
            if (pictures == 0) throw new InvalidDataException("No pictures were found in the icon pack.");
            done = true;
            return folder;
        }
        finally
        {
            if (!done) Directory.Delete(folder, recursive: true);
        }
    }
}
