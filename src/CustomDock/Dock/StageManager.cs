using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Native;
using CustomDock.Shell;
using ManagedShell.WindowsTasks;
using static CustomDock.Native.NativeMethods;

namespace CustomDock.Dock;

/// <summary>
/// Stage manager, like the one on a Mac: the app in front stays on the screen, the others are minimized into a strip
/// on the left edge with live previews; a click on one brings it back on stage. Off unless turned on, and while off it
/// never touches a window. Nothing happens while a full-screen app or game runs, windows on other displays and virtual
/// desktops are left alone, and windows that refuse to minimize (such as ones running as administrator) simply stay.
/// Turning it off, or quitting DockHub, restores every window it minimized.
/// </summary>
public static class StageManager
{
    private const int SW_SHOWNOACTIVATE = 4;
    private const int SW_SHOWMINNOACTIVE = 7;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    private static readonly List<string> s_strip = new();
    private static readonly Dictionary<IntPtr, string> s_parked = new();
    private static WinEventProc? s_proc;
    private static IntPtr s_hook;
    private static string? s_stageKey;
    private static IntPtr s_stageMonitor;
    private static StageStripWindow? s_window;
    private static DispatcherTimer? s_checkTimer;
    private static bool s_running;

    public static bool IsRunning => s_running;

    /// <summary>Follows the setting.</summary>
    public static void Sync()
    {
        if (AppServices.Config.StageManager) Start();
        else Stop();
    }

    /// <summary>The shortcut: turns stage manager on or off.</summary>
    public static void Toggle() => AppServices.Config.StageManager = !AppServices.Config.StageManager;

    private static RunningAppsService? Apps => AppServices.Shell?.RunningApps;

    private static void Start()
    {
        if (s_running || Apps is not { } apps) return;
        s_running = true;
        s_proc ??= SafeCallbacks.Guard((_, _, hwnd, _, _, _, _) => Application.Current?.Dispatcher.BeginInvoke(() => OnForeground(hwnd)), "Stage manager");
        s_hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND_EVENT, EVENT_SYSTEM_FOREGROUND_EVENT, IntPtr.Zero, s_proc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        apps.GroupsChanged += OnAppsChanged;
        apps.WindowsChanged += OnAppsChanged;
        s_checkTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(600) };
        s_checkTimer.Tick += (_, _) =>
        {
            s_checkTimer!.Stop();
            Prune();
        };
        Log.Info("Stage manager on");
        OnForeground(GetForegroundWindow());
    }

    /// <summary>Restores every window it sent away and stops (on quit, or when the setting goes off).</summary>
    public static void Stop()
    {
        if (!s_running) return;
        s_running = false;
        if (s_hook != IntPtr.Zero)
        {
            UnhookWinEvent(s_hook);
            s_hook = IntPtr.Zero;
        }
        if (Apps is { } apps)
        {
            apps.GroupsChanged -= OnAppsChanged;
            apps.WindowsChanged -= OnAppsChanged;
        }
        s_checkTimer?.Stop();
        s_checkTimer = null;
        // Everything goes back where it was, without taking the focus from the window in front.
        foreach (var hwnd in s_parked.Keys.ToList())
            if (IsIconic(hwnd)) ShowWindowAsync(hwnd, SW_SHOWNOACTIVATE);
        s_parked.Clear();
        s_strip.Clear();
        s_stageKey = null;
        s_window?.Close();
        s_window = null;
        Log.Info("Stage manager off");
    }

    private static void OnAppsChanged() => Prune();

    private static AppGroup? GroupOf(IntPtr hwnd)
    {
        if (Apps is not { } apps) return null;
        foreach (var group in apps.Groups)
            if (group.Windows.Any(w => w.Handle == hwnd)) return group;
        return null;
    }

    private static bool FullScreenAppRunning()
    {
        try { return AppServices.Shell?.Manager.FullScreenHelper.FullScreenApps.Count > 0; }
        catch { return false; }
    }

    private static void OnForeground(IntPtr hwnd)
    {
        if (!s_running || hwnd == IntPtr.Zero) return;
        var root = GetAncestor(hwnd, GA_ROOT);
        if (root != IntPtr.Zero) hwnd = root;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == (uint)Environment.ProcessId || FullScreenAppRunning()) return;
        if (GroupOf(hwnd) is not { } group) return;

        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        bool changed = group.Key != s_stageKey || monitor != s_stageMonitor;
        s_stageKey = group.Key;
        s_stageMonitor = monitor;

        // Back on stage: the app's other windows that were sent away come back with it.
        if (StageOrder.Take(s_strip, group.Key) || changed)
        {
            foreach (var (parked, key) in s_parked.ToList())
            {
                if (key != group.Key) continue;
                s_parked.Remove(parked);
                if (parked != hwnd && IsIconic(parked)) ShowWindowAsync(parked, SW_SHOWNOACTIVATE);
            }
        }

        // Every other app with a window open on this display goes to the strip.
        foreach (var other in Apps!.Groups.ToList())
        {
            if (other.Key == group.Key) continue;
            bool any = false;
            foreach (var window in other.Windows.ToList())
            {
                var handle = window.Handle;
                if (handle == IntPtr.Zero || IsIconic(handle) || !IsWindowVisible(handle)) continue;
                if (MonitorFromWindow(handle, MONITOR_DEFAULTTONEAREST) != monitor) continue;
                if (AppServices.VirtualDesktops.IsOnOtherDesktop(handle)) continue;
                ShowWindowAsync(handle, SW_SHOWMINNOACTIVE);
                s_parked[handle] = other.Key;
                any = true;
            }
            if (any) StageOrder.Park(s_strip, other.Key);
        }

        // Windows that would not minimize (another user's or an administrator's) are let go after a moment.
        s_checkTimer?.Stop();
        s_checkTimer?.Start();
        Render();
    }

    /// <summary>Lets go of windows that closed or came back by other means, and apps that quit.</summary>
    private static void Prune()
    {
        if (!s_running) return;
        foreach (var (hwnd, _) in s_parked.ToList())
            if (!IsWindow(hwnd) || !IsIconic(hwnd)) s_parked.Remove(hwnd);
        StageOrder.Prune(s_strip, key => s_parked.ContainsValue(key));
        Render();
    }

    private static void Render()
    {
        if (!s_running) return;
        var shown = StageOrder.Shown(s_strip, StageStripWindow.Room);
        var cards = new List<(string Key, AppGroup Group, IntPtr Window)>();
        foreach (var key in shown)
        {
            if (Apps?.Find(key) is not { } group) continue;
            var window = s_parked.FirstOrDefault(p => p.Value == key).Key;
            if (window != IntPtr.Zero) cards.Add((key, group, window));
        }
        if (cards.Count == 0)
        {
            s_window?.Hide();
            return;
        }
        s_window ??= new StageStripWindow();
        s_window.Show(cards, s_stageMonitor);
    }

    /// <summary>A card in the strip was clicked: that app comes back on stage (the rest follows the focus change).</summary>
    internal static void Bring(string key)
    {
        var windows = s_parked.Where(p => p.Value == key).Select(p => p.Key).ToList();
        if (windows.Count == 0 || Apps?.Find(key) is not { } group) return;
        var first = group.Windows.FirstOrDefault(w => w.Handle == windows[0]);
        if (first is null) return;
        if (first.IsMinimized) first.Restore();
        first.BringToFront();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);
}

/// <summary>
/// The strip on the left edge: a live preview, icon and name for each app sent away. It stays out of the way of the
/// window on stage: when that window covers the strip, the strip waits off screen until the pointer reaches the edge.
/// </summary>
internal sealed class StageStripWindow : Window
{
    public const int Room = 5;
    private const double CardWidth = 150;
    private const double CardHeight = 96;
    private const double StripWidth = CardWidth + 28;

    private readonly StackPanel _cards = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly List<(FrameworkElement Host, IntPtr Window)> _previews = new();
    private readonly List<IntPtr> _thumbnails = new();
    private readonly DispatcherTimer _watch;
    private IntPtr _hwnd;
    private IntPtr _monitor;
    private bool _revealed = true;

    public StageStripWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        Width = StripWidth;
        Title = L.T("Stage manager");
        Content = _cards;
        TextScale.Apply(_cards);

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            WindowEffects.MakeToolWindow(_hwnd, noActivate: true);
        };
        _watch = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
        _watch.Tick += (_, _) => UpdateReveal();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) _watch.Start();
            else _watch.Stop();
        };
        Closed += (_, _) =>
        {
            _watch.Stop();
            UnregisterThumbnails();
        };
    }

    public void Show(IReadOnlyList<(string Key, AppGroup Group, IntPtr Window)> cards, IntPtr monitor)
    {
        _monitor = monitor;
        UnregisterThumbnails();
        _cards.Children.Clear();
        _previews.Clear();
        foreach (var (key, group, window) in cards)
            _cards.Children.Add(Card(key, group, window));
        Place();
        if (!IsVisible) Show();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, RegisterThumbnails);
    }

    private FrameworkElement Card(string key, AppGroup group, IntPtr window)
    {
        var preview = new Border
        {
            Width = CardWidth,
            Height = CardHeight,
            CornerRadius = new CornerRadius(10),
        };
        preview.SetResourceReference(Border.BackgroundProperty, "SubtleFillBrush");
        _previews.Add((preview, window));

        var icon = new IconImage { Source = group.Icon, Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock
        {
            Text = group.Title,
            FontSize = 11.5,
            Margin = new Thickness(6, 0, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = CardWidth - 26,
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        var label = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 5, 0, 0), Children = { icon, name } };

        var card = new Border
        {
            Padding = new Thickness(7),
            Margin = new Thickness(6, 4, 6, 4),
            CornerRadius = new CornerRadius(14),
            Child = new StackPanel { Children = { preview, label } },
            Cursor = Cursors.Hand,
            ToolTip = group.Title,
        };
        card.SetResourceReference(Border.BackgroundProperty, "PopupBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "PopupBorderBrush");
        card.BorderThickness = new Thickness(1);
        card.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            StageManager.Bring(key);
        };
        return card;
    }

    private Rect WorkArea()
    {
        var monitor = MonitorHelper.TryGet(_monitor) ?? MonitorHelper.GetPreferred(AppServices.Config.MonitorDevice);
        double scale = monitor.DpiScale;
        var work = monitor.WorkArea;
        return new Rect(work.Left / scale, work.Top / scale, work.Width / scale, work.Height / scale);
    }

    private void Place()
    {
        var work = WorkArea();
        Height = work.Height;
        Top = work.Top;
        Left = _revealed ? work.Left : work.Left - StripWidth;
    }

    /// <summary>Hidden while the window on stage covers it, shown again at the screen edge.</summary>
    private void UpdateReveal()
    {
        var work = WorkArea();
        bool wanted = true;
        if (GetCursorPos(out var cursor) && MonitorHelper.TryGet(_monitor) is { } monitor)
        {
            double scale = monitor.DpiScale;
            double x = cursor.X / scale, y = cursor.Y / scale;
            bool pointerHere = y >= work.Top && y <= work.Bottom && x >= work.Left - 1 && x <= work.Left + (_revealed ? StripWidth : 2);
            if (!pointerHere && ForegroundCovers(work, scale)) wanted = false;
        }
        if (wanted == _revealed) return;
        _revealed = wanted;
        Place();
    }

    private static bool ForegroundCovers(Rect work, double scale)
    {
        var front = GetForegroundWindow();
        if (front == IntPtr.Zero || IsIconic(front) || !GetWindowRect(front, out var r)) return false;
        return r.Left / scale < work.Left + StripWidth && r.Right / scale > work.Left;
    }

    private void RegisterThumbnails()
    {
        if (_hwnd == IntPtr.Zero || PresentationSource.FromVisual(this)?.CompositionTarget is not { } target) return;
        double scale = target.TransformToDevice.M11;
        foreach (var (host, source) in _previews)
        {
            if (DwmRegisterThumbnail(_hwnd, source, out IntPtr thumb) != 0 || thumb == IntPtr.Zero) continue;
            _thumbnails.Add(thumb);
            var origin = host.TranslatePoint(new Point(0, 0), this);
            int x = (int)Math.Round(origin.X * scale) + 4, y = (int)Math.Round(origin.Y * scale) + 4;
            int w = (int)Math.Round(host.ActualWidth * scale) - 8, h = (int)Math.Round(host.ActualHeight * scale) - 8;
            if (DwmQueryThumbnailSourceSize(thumb, out PSIZE size) == 0 && size.x > 0 && size.y > 0)
            {
                double aspect = (double)size.x / size.y;
                int fitW = aspect > (double)w / h ? w : (int)Math.Round(h * aspect);
                int fitH = aspect > (double)w / h ? (int)Math.Round(w / aspect) : h;
                x += (w - fitW) / 2;
                y += (h - fitH) / 2;
                (w, h) = (fitW, fitH);
            }
            var props = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_VISIBLE | DWM_TNP_OPACITY,
                rcDestination = new RECT(x, y, x + w, y + h),
                fVisible = true,
                opacity = 255,
            };
            DwmUpdateThumbnailProperties(thumb, ref props);
        }
    }

    private void UnregisterThumbnails()
    {
        foreach (var thumb in _thumbnails)
        {
            try { DwmUnregisterThumbnail(thumb); }
            catch { }
        }
        _thumbnails.Clear();
    }
}
