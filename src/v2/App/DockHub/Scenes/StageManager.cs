using DockHub.Core.Apps;
using DockHub.Core.Design;
using DockHub.Core.Diagnostics;
using DockHub.Core.Scenes;
using DockHub.Dock;
using DockHub.Platform;
using DockHub.UI.Design;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace DockHub.Scenes;

/// <summary>
/// 1.x's stage manager: the app in front stays on the screen, the others on that display are minimized into a strip on
/// the left edge; a click brings one back. Nothing happens while a full-screen app runs, and windows on other displays
/// and virtual desktops are left alone (the tracker doesn't list those). Stopping, or leaving DockHub, restores every
/// window it sent away.
/// </summary>
internal sealed class StageManager
{
    private readonly AppHost _host;
    private readonly List<string> _strip = [];
    private readonly Dictionary<nint, string> _parked = [];
    private readonly DispatcherQueueTimer _check;
    private StageStrip? _window;
    private string? _stage;
    private nint _monitor;

    public StageManager(AppHost host)
    {
        _host = host;
        _check = host.Ui.CreateTimer();
        _check.Interval = TimeSpan.FromMilliseconds(600);
        _check.IsRepeating = false;
        _check.Tick += (_, _) => Prune();
    }

    public bool Running { get; private set; }

    /// <summary>The windows sent away, and the strip's cards (measurement).</summary>
    public int Parked => _parked.Count;

    public int Cards => _window is { Shown: true } w ? w.Count : 0;

    public RectInt32 StripRect => _window?.Rect ?? default;

    public void Sync()
    {
        if (_host.Shared.StageManager) Start();
        else Stop();
    }

    private void Start()
    {
        if (Running) return;
        Running = true;
        _host.Dock.RunningChanged += OnChanged;
        Log.Info("stage manager on");
        OnChanged();
    }

    public void Stop()
    {
        if (!Running) return;
        Running = false;
        _host.Dock.RunningChanged -= OnChanged;
        _check.Stop();
        Restore();
        _strip.Clear();
        _stage = null;
        _window?.Close();
        _window = null;
        Log.Info("stage manager off");
    }

    /// <summary>Everything back where it was, without taking the focus. Safe from any thread (a crash, sign-out).</summary>
    public void Restore()
    {
        foreach (nint hwnd in _parked.Keys.ToArray())
            if (WindowPlacer.IsMinimized(hwnd)) WindowPlacer.RestoreQuietly(hwnd);
        _parked.Clear();
    }

    private void OnChanged()
    {
        if (!Running) return;
        var apps = _host.Dock.RunningApps;
        // DockHub's own windows and the desktop put no app in front: the stage stays as it is.
        if (_host.Dock.FullscreenApp || apps.FirstOrDefault(a => a.Active) is not { } front)
        {
            Prune();
            return;
        }
        nint active = front.Windows.First(w => w.Active).Handle;
        nint monitor = Displays.MonitorOf(active);
        bool changed = front.Key != _stage || monitor != _monitor;
        if (!changed)
        {
            Prune();
            return;
        }
        _stage = front.Key;
        _monitor = monitor;

        // Back on stage: the app's other windows that were sent away come back with it.
        StageOrder.Take(_strip, front.Key);
        foreach (var (hwnd, _) in _parked.Where(p => p.Value == front.Key).ToArray())
        {
            _parked.Remove(hwnd);
            if (hwnd != active && WindowPlacer.IsMinimized(hwnd)) WindowPlacer.RestoreQuietly(hwnd);
        }

        foreach (var other in apps)
        {
            if (other.Key == front.Key) continue;
            bool any = false;
            foreach (var window in other.Windows)
            {
                if (WindowPlacer.IsMinimized(window.Handle) || Displays.MonitorOf(window.Handle) != monitor) continue;
                WindowPlacer.MinimizeQuietly(window.Handle);
                _parked[window.Handle] = other.Key;
                any = true;
            }
            if (any) StageOrder.Park(_strip, other.Key);
        }
        // Windows that would not minimize (an administrator's) are let go after a moment.
        _check.Stop();
        _check.Start();
        Render();
    }

    /// <summary>Lets go of windows that closed or came back by other means, and of apps that quit.</summary>
    private void Prune()
    {
        // A window sent away a moment ago may still be on its way.
        if (!Running || _check.IsRunning) return;
        foreach (nint hwnd in _parked.Keys.ToArray())
            if (!WindowPlacer.IsMinimized(hwnd)) _parked.Remove(hwnd);
        StageOrder.Prune(_strip, key => _parked.ContainsValue(key));
        Render();
    }

    private void Render()
    {
        var apps = _host.Dock.RunningApps;
        var cards = new List<(RunningApp App, nint Window)>();
        foreach (string key in StageOrder.Shown(_strip, StageStrip.Room))
            if (apps.FirstOrDefault(a => a.Key == key) is { } app && _parked.FirstOrDefault(p => p.Value == key).Key is var window and not 0)
                cards.Add((app, window));
        if (cards.Count == 0)
        {
            _window?.Hide();
            return;
        }
        _window ??= new StageStrip(_host, Bring);
        _window.Show(cards, _monitor);
    }

    /// <summary>A card was clicked: that app comes back on stage (the rest follows the change in front).</summary>
    public void Bring(string key)
    {
        if (_parked.FirstOrDefault(p => p.Value == key).Key is var window and not 0) WindowTracker.Activate(window);
    }

    /// <summary>Brings back the first app of the strip (measurement).</summary>
    public bool BringFirst()
    {
        if (_strip.Count == 0) return false;
        Bring(_strip[0]);
        return true;
    }
}

/// <summary>
/// The strip: a picture (or the icon, where Windows keeps no picture of a minimized window), and a name for each app
/// sent away. When the window on stage covers it, it waits until the pointer reaches the edge.
/// </summary>
internal sealed class StageStrip
{
    public const int Room = 5;
    private const double CardWidth = 150, PictureHeight = 84, CardHeight = PictureHeight + 24, Pad = 8, Gap = 8;

    private readonly AppHost _host;
    private readonly Action<string> _bring;
    private readonly Window _window = new();
    private readonly Canvas _root = new();
    private readonly nint _hwnd;
    private readonly Win32.SubclassProc _subclass;
    private readonly List<Thumbnail> _pictures = [];
    private readonly DispatcherQueueTimer _watch;
    private string _drawn = "";
    private RectInt32 _work;
    private bool _revealed;

    public StageStrip(AppHost host, Action<string> bring)
    {
        _host = host;
        _bring = bring;
        _window.Content = _root;
        _hwnd = Win32Interop.GetWindowFromWindowId(_window.AppWindow.Id);
        var presenter = OverlappedPresenter.Create();
        presenter.IsAlwaysOnTop = true;
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.SetBorderAndTitleBar(false, false);
        _window.AppWindow.SetPresenter(presenter);
        _window.AppWindow.HideFromSwitchers();
        _window.AppWindow.Title = "DockHub stage";
        WindowStyles.MakeToolWindow(_hwnd);
        _subclass = WndProc;
        Win32.SetWindowSubclass(_hwnd, _subclass, 1, 0);
        WindowStyles.MakeFrameless(_hwnd);
        WindowStyles.SetCorners(_hwnd, rounded: true);
        _watch = host.Ui.CreateTimer();
        _watch.Interval = TimeSpan.FromMilliseconds(200);
        _watch.Tick += (_, _) => UpdateReveal();
    }

    public bool Shown { get; private set; }

    public int Count { get; private set; }

    public RectInt32 Rect { get; private set; }

    public void Show(IReadOnlyList<(RunningApp App, nint Window)> cards, nint monitor)
    {
        var palette = _host.Dock.Palette;
        double scale = Win32.GetDpiForWindow(_hwnd) is var dpi and > 0 ? dpi / 96.0 : 1;
        var display = Displays.All().FirstOrDefault(d => d.Monitor == monitor);
        if (display.Monitor == 0) display = Displays.Find(null) ?? Displays.All()[0];
        var area = display.WorkArea;
        _work = new RectInt32(area.Left, area.Top, area.Width, area.Height);
        int width = (int)Math.Ceiling((CardWidth + 2 * Pad) * scale), height = (int)Math.Ceiling((cards.Count * (CardHeight + Gap) - Gap + 2 * Pad) * scale);
        var rect = new RectInt32(area.Left + (int)(8 * scale), area.Top + Math.Max(0, (area.Height - height) / 2), width, height);
        string drawn = palette.Accent + "|" + palette.Surface + "|" + rect.X + "," + rect.Y + "|" + string.Join(';', cards.Select(c => c.Window));
        if (Shown && drawn == _drawn) return;
        _drawn = drawn;
        Rect = rect;
        Count = cards.Count;
        Clear();
        _root.Background = Brushes.Of(palette.Surface);
        _window.AppWindow.MoveAndResize(rect);
        var kit = new Kit(palette);
        for (int i = 0; i < cards.Count; i++)
        {
            double y = Pad + i * (CardHeight + Gap);
            _root.Children.Add(Card(kit, cards[i].App, y));
            if (Thumbnail.Of(cards[i].Window, _hwnd) is not { } picture) continue;
            // A minimized window may only have its title strip to show: the icon says more.
            if (picture.SourceSize.Height < 80)
            {
                picture.Dispose();
                continue;
            }
            picture.Fit(new Win32.RECT
            {
                Left = (int)((Pad + 4) * scale),
                Top = (int)((y + 4) * scale),
                Right = (int)((Pad + CardWidth - 4) * scale),
                Bottom = (int)((y + PictureHeight - 4) * scale),
            });
            _pictures.Add(picture);
        }
        Shown = true;
        _watch.Start();
        Reveal(Wanted());
    }

    private Border Card(Kit kit, RunningApp app, double y)
    {
        string name = DockWindow.NameOf(app);
        var icon = new Image { Width = 36, Height = 36 };
        if (DockWindow.IconPathOf(app) is { } path) _ = SetIconAsync(icon, path);
        var box = new Border
        {
            Width = CardWidth,
            Height = PictureHeight,
            CornerRadius = new CornerRadius(Radius.Small),
            Background = Brushes.Of(kit.Palette.Track),
            Child = icon,
        };
        var label = kit.Text(name, TypeRamp.Caption);
        label.Width = CardWidth - 4;
        label.TextAlignment = TextAlignment.Center;
        var card = new Border
        {
            Width = CardWidth,
            Height = CardHeight,
            CornerRadius = new CornerRadius(Radius.Small),
            Child = new StackPanel { Spacing = 3, Children = { box, label } },
        };
        kit.Hover(card, () => _bring(app.Key));
        ToolTipService.SetToolTip(card, name);
        Canvas.SetLeft(card, Pad);
        Canvas.SetTop(card, y);
        return card;
    }

    private static async Task SetIconAsync(Image image, string path) => image.Source = await Icons.GetAsync(path, 48);

    private bool Wanted()
    {
        if (!Win32.GetCursorPos(out var at)) return true;
        int reach = _revealed ? Rect.X + Rect.Width - _work.X : 2;
        if (at.Y >= _work.Y && at.Y <= _work.Y + _work.Height && at.X >= _work.X - 1 && at.X <= _work.X + reach) return true;
        nint front = Win32.GetForegroundWindow();
        if (front == 0 || WindowPlacer.IsMinimized(front) || WindowPlacer.IsDesktop(front)) return true;
        var box = WindowPlacer.VisibleFrame(front);
        return box.X >= Rect.X + Rect.Width || box.X + box.Width <= Rect.X || box.Y >= Rect.Y + Rect.Height || box.Y + box.Height <= Rect.Y;
    }

    private void UpdateReveal()
    {
        bool wanted = !_host.Dock.FullscreenApp && Wanted();
        if (wanted != _revealed) Reveal(wanted);
    }

    private void Reveal(bool on)
    {
        _revealed = on;
        if (on) _window.AppWindow.Show(false);
        else _window.AppWindow.Hide();
    }

    private void Clear()
    {
        foreach (var picture in _pictures) picture.Dispose();
        _pictures.Clear();
        _root.Children.Clear();
    }

    public void Hide()
    {
        if (!Shown) return;
        Shown = false;
        _drawn = "";
        _watch.Stop();
        Clear();
        Reveal(false);
    }

    public void Close()
    {
        Hide();
        try
        {
            _window.Close();
        }
        catch (Exception e)
        {
            Log.Warn("stage strip didn't close: " + e.Message);
        }
    }

    private nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint data)
    {
        switch (msg)
        {
            case Win32.WM_NCCALCSIZE when wParam != 0:
                return 0;
            case Win32.WM_MOUSEACTIVATE:
                return Win32.MA_NOACTIVATE;
        }
        return Win32.DefSubclassProc(hwnd, msg, wParam, lParam);
    }
}
