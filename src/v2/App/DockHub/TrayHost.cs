using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using DockHub.Core.Diagnostics;
using DockHub.Core.Tray;
using DockHub.Platform;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace DockHub;

/// <summary>
/// The notification area's icons for the dock: runs while DockHub replaces the taskbar and 1.x's "showTray" is on.
/// Which ones are always shown is 1.x's "pinnedTrayIcons"; an icon seen for the first time starts as Windows has it.
/// </summary>
internal sealed class TrayHost(AppHost host)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (int Stamp, ImageSource? Image)> _images = [];
    private SystemTray? _tray;
    private IReadOnlyList<TrayIconInfo> _coming = [];
    private bool _queued;
    private HashSet<string>? _promoted;

    public IReadOnlyList<TrayIconInfo> All { get; private set; } = [];
    public IReadOnlyList<TrayIconInfo> Shown { get; private set; } = [];
    public IReadOnlyList<TrayIconInfo> Rest { get; private set; } = [];

    /// <summary>The set of icons changed (the settings list them).</summary>
    public event Action? Changed;

    public bool Running => _tray?.Running == true;

    /// <summary>Starts or stops as the settings say.</summary>
    public void Sync()
    {
        bool want = host.ReplacesTaskbar && host.Shared.ShowTray;
        if (want == _tray is not null) return;
        if (want)
        {
            _tray = new SystemTray(OnIcons);
            _tray.Start();
            return;
        }
        Stop();
        Take([]);
    }

    /// <summary>Any thread, more than once is fine.</summary>
    public void Stop()
    {
        var tray = _tray;
        _tray = null;
        tray?.Dispose();
    }

    private void OnIcons(IReadOnlyList<TrayIconInfo> icons)
    {
        lock (_gate)
        {
            // Icons that move (a sync, a download) change many times a second: only the last picture is drawn.
            _coming = icons;
            if (_queued) return;
            _queued = true;
        }
        host.Ui.TryEnqueue(() =>
        {
            IReadOnlyList<TrayIconInfo> latest;
            lock (_gate)
            {
                _queued = false;
                latest = _coming;
            }
            if (_tray is not null) Take(latest);
        });
    }

    private void Take(IReadOnlyList<TrayIconInfo> icons)
    {
        bool same = icons.Select(i => i.Key).SequenceEqual(All.Select(i => i.Key));
        All = icons;
        foreach (var icon in icons)
        {
            if (_images.TryGetValue(icon.Key, out var known) && known.Stamp == icon.IconStamp) continue;
            _images[icon.Key] = (icon.IconStamp, ImageFrom(icon.Pixels));
        }
        foreach (string gone in _images.Keys.Except(icons.Select(i => i.Key)).ToArray()) _images.Remove(gone);
        if (!same) LearnNew(icons);
        Split();
        foreach (var dock in host.Docks) dock.OnTrayChanged(same);
        if (!same) Changed?.Invoke();
    }

    private void Split()
    {
        var pinned = host.Shared.PinnedTrayIcons.ToHashSet(StringComparer.OrdinalIgnoreCase);
        Shown = All.Where(i => pinned.Contains(i.Key)).ToArray();
        Rest = All.Where(i => !pinned.Contains(i.Key)).ToArray();
    }

    /// <summary>An icon seen for the first time is always shown if Windows showed it outside its overflow, as in 1.x.</summary>
    private void LearnNew(IReadOnlyList<TrayIconInfo> icons)
    {
        var known = host.Shared.KnownTrayIcons.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fresh = icons.Where(i => !known.Contains(i.Key)).ToArray();
        if (fresh.Length == 0) return;
        _promoted ??= SystemTray.PromotedPaths();
        var pinned = host.Shared.PinnedTrayIcons;
        host.Shared.SetTrayIcons(
            pinned.Concat(fresh.Where(i => i.Path.Length > 0 && _promoted.Contains(i.Path)).Select(i => i.Key)).Distinct(StringComparer.OrdinalIgnoreCase),
            host.Shared.KnownTrayIcons.Concat(fresh.Select(i => i.Key)));
    }

    public bool IsPinned(string key) => host.Shared.PinnedTrayIcons.Contains(key, StringComparer.OrdinalIgnoreCase);

    public void Pin(string key, bool on)
    {
        var pinned = host.Shared.PinnedTrayIcons.Where(k => !k.Equals(key, StringComparison.OrdinalIgnoreCase));
        host.Shared.SetTrayIcons(on ? pinned.Append(key) : pinned, host.Shared.KnownTrayIcons);
        Split();
        foreach (var dock in host.Docks) dock.OnTrayChanged(sameIcons: false);
    }

    public ImageSource? ImageOf(string key) => _images.TryGetValue(key, out var v) ? v.Image : null;

    public string? NameOf(string key)
    {
        var icon = All.FirstOrDefault(i => i.Key == key);
        if (icon is null) return null;
        if (!string.IsNullOrWhiteSpace(icon.Tip)) return icon.Tip.Split('\n')[0].Trim();
        try { return FileVersionInfo.GetVersionInfo(icon.Path).FileDescription is { Length: > 0 } text ? text : Path.GetFileNameWithoutExtension(icon.Path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return Path.GetFileNameWithoutExtension(icon.Path); }
    }

    public void SetPlace(string key, RectInt32 r) =>
        _tray?.SetPlace(key, new Win32.RECT { Left = r.X, Top = r.Y, Right = r.X + r.Width, Bottom = r.Y + r.Height });

    public void Click(string key, TrayButton button)
    {
        if (Win32.GetCursorPos(out var at)) _tray?.Click(key, button, at.X, at.Y);
    }

    private static ImageSource? ImageFrom(IconPixels? pixels)
    {
        if (pixels is null) return null;
        try
        {
            var bitmap = new WriteableBitmap(pixels.Width, pixels.Height);
            using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels.Bgra);
            bitmap.Invalidate();
            return bitmap;
        }
        catch (Exception e)
        {
            Log.Warn("tray picture: " + e.Message);
            return null;
        }
    }
}
