using System.Windows.Threading;
using CustomDock.Core;
using CustomDock.Shell;

namespace CustomDock.Dock;

public sealed partial class AppButton
{
    /// <summary>
    /// The dock magnifies this button: the icon is drawn at the magnified size so it stays sharp while it grows.
    /// </summary>
    internal void SetIconBoost(double boost) => _icon.Boost = boost;

    // ------------------------------------------------------------------ Pinned icon (with retries)

    /// <summary>
    /// Delays between attempts when a pinned app's icon can't be loaded (shell not ready at sign-in,
    /// file being replaced by an updater). Until then the generic app icon is shown instead of an empty button.
    /// </summary>
    private static readonly int[] IconRetryDelaysMs = { 1000, 3000, 10000, 30000, 120000 };
    private DispatcherTimer? _iconRetryTimer;
    private int _iconRetryAttempt;
    private bool _iconIsFallback;

    /// <summary>Items whose icon came from Windows in this session: the shell's memory cache is quicker than the disk now.</summary>
    private static readonly HashSet<string> s_iconsLoaded = new(StringComparer.OrdinalIgnoreCase);

    private void LoadPinnedIcon()
    {
        if (Item is null) return;
        string key = $"{Item.Path}|{Item.Arguments}|{IconSizing.Pixels}";
        // Right after sign-in Windows is slow to hand out icons: show the copy saved last time and ask it when idle.
        if (!s_iconsLoaded.Contains(key) && IconDiskCache.Load(Item, IconSizing.Pixels) is { } saved)
        {
            _icon.Icon = saved;
            _iconIsFallback = false;
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                if (Item is null || !IsLoaded && Parent is null) return;
                LoadIconFromShell(key);
            });
            return;
        }
        LoadIconFromShell(key);
    }

    private void LoadIconFromShell(string key)
    {
        if (Item is null) return;
        var icon = AppIcons.For(Item, IconSizing.Pixels, out bool fallback);
        _iconRetryAttempt = 0;
        if (fallback)
        {
            // Keep a saved icon rather than the generic one; the retries put the real one in when Windows has it.
            if (_icon.Icon is null || _iconIsFallback) _icon.Icon = icon;
            _iconIsFallback = true;
            ScheduleIconRetry();
            return;
        }
        _icon.Icon = icon;
        _iconIsFallback = false;
        if (s_iconsLoaded.Add(key)) IconDiskCache.Save(Item, IconSizing.Pixels, icon);
    }

    /// <summary>Retries a missing pinned icon now (after resume, display or Explorer changes).</summary>
    public void RefreshIcon()
    {
        if (Item is null || !_iconIsFallback) return;
        _iconRetryAttempt = 0;
        RetryIcon();
    }

    private void ScheduleIconRetry()
    {
        if (_iconRetryAttempt >= IconRetryDelaysMs.Length)
        {
            Log.Debug($"Icon still missing after {IconRetryDelaysMs.Length} retries: {Item?.Path}");
            return;
        }
        _iconRetryTimer ??= CreateIconRetryTimer();
        _iconRetryTimer.Interval = TimeSpan.FromMilliseconds(IconRetryDelaysMs[_iconRetryAttempt++]);
        _iconRetryTimer.Start();
    }

    private DispatcherTimer CreateIconRetryTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background);
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            RetryIcon();
        };
        return timer;
    }

    private void RetryIcon()
    {
        _iconRetryTimer?.Stop();
        if (Item is null) return;
        AppIcons.Invalidate(Item);
        if (AppIcons.TryFor(Item, IconSizing.Pixels) is { } image)
        {
            _icon.Icon = image;
            _iconIsFallback = false;
            if (s_iconsLoaded.Add($"{Item.Path}|{Item.Arguments}|{IconSizing.Pixels}")) IconDiskCache.Save(Item, IconSizing.Pixels, image);
            Log.Debug($"Icon recovered: {Item.Path}");
            return;
        }
        ScheduleIconRetry();
    }
}
