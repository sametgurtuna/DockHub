using DockHub.Core.Design;
using DockHub.Core.Diagnostics;
using DockHub.Core.Motion;
using DockHub.Core.Settings;
using DockHub.Platform;
using DockHub.UI.Motion;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using AppBar = DockHub.Platform.AppBar;

namespace DockHub.Dock;

/// <summary>
/// The dock: a borderless, always-on-top WinUI 3 window that isn't in the taskbar or Alt+Tab, never takes focus,
/// reserves its screen edge like the taskbar and puts glass behind its bar. It stands on any edge; everything is
/// placed relative to the middle of the window's side on that edge (DockGeometry), so the window can grow (room for
/// magnified icons) without anything on screen moving.
/// </summary>
internal sealed partial class DockWindow
{
    private readonly AppHost _host;
    private readonly DispatcherQueue _ui;
    private readonly Canvas _root = new();
    private readonly Canvas _tintHost = new() { IsHitTestVisible = false };
    private readonly Border _hitArea = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly AppBar _appBar = new();
    private readonly FrameLoop _loop;
    private OverlappedPresenter? _presenter;
    private Win32.SubclassProc? _subclass;
    private uint _taskbarCreated;
    private bool _noActivate = true;
    private bool _stripDirty = true;
    private int _stripPixels;
    private bool _fullscreenHidden;
    private TaskCompletionSource? _firstFrame = new();
    private DisplayArea? _display;
    private string? _displayDevice;
    private nint _monitor;

    /// <param name="display">For a dock on another display (1.x's "Show on all displays"): that display's device name.</param>
    public DockWindow(AppHost host, DockRole role = DockRole.Main, string? display = null)
    {
        _host = host;
        SecondaryDevice = role == DockRole.Main ? display : null;
        _surface = new DockSurface(host.Shared, role);
        _ui = DispatcherQueue.GetForCurrentThread();
        _loop = new FrameLoop(Step);
        Strings.Apply(Shared.Language);
        Window = new Window { Title = IsBar ? "DockHub top bar" : IsSecondary ? "DockHub " + SecondaryDevice : "DockHub" };
        _root.Children.Add(_tintHost);
        _root.Children.Add(_hitArea);
        _root.SizeChanged += (_, _) => ApplyFrame();
        Window.Content = _root;
        HookPointer();
        HookLiquid();
        HookAutoHide();
        HookLabel();
        HookDrag();
        HookKeyboard();
    }

    public Window Window { get; }
    public nint Hwnd { get; private set; }
    public double DpiScale { get; private set; } = 1;
    public RectInt32 WindowRect { get; private set; }
    public TimeSpan? FirstFrame { get; private set; }
    public Task FirstFrameShown => _firstFrame?.Task ?? Task.CompletedTask;
    public FrameStats Frames => _loop.Stats;
    public bool Reserving => _appBar.Registered;

    /// <summary>The strip this window holds at its edge, in physical pixels; null while it holds none.</summary>
    public Box? ReservedStrip => _appBar.Registered
        ? new Box(_appBar.Rect.Left, _appBar.Rect.Top, _appBar.Rect.Right - _appBar.Rect.Left, _appBar.Rect.Bottom - _appBar.Rect.Top)
        : null;
    public Win32.RECT ReservedRect => _appBar.Rect;

    /// <summary>The dock, or 1.x's top bar: the same window with its own settings and items.</summary>
    public DockRole Role => _surface.Role;
    public bool IsBar => _surface.IsBar;

    /// <summary>A dock on another display than the main one: its device name; null for the main dock and the bar.</summary>
    public string? SecondaryDevice { get; }

    public bool IsSecondary => SecondaryDevice is not null;

    /// <summary>The edge this window stands on.</summary>
    public DockEdge EdgeOf => Edge;

    private readonly DockSurface _surface;
    private SharedConfig Shared => _host.Shared;
    private DockEdge Edge => _surface.Edge;
    private bool Vertical => DockGeometry.IsVertical(Edge);
    private DockMetrics Metrics => DockMetrics.For(_surface.Size, _surface.Layout, Shared.EdgeMargin, _surface.Magnification);

    /// <summary>The dock reserves its edge unless it hides itself.</summary>
    private bool WantsReserve => !_surface.AutoHide;

    public void Show()
    {
        Hwnd = Win32Interop.GetWindowFromWindowId(Window.AppWindow.Id);
        DpiScale = Win32.GetDpiForWindow(Hwnd) / 96.0;

        _presenter = OverlappedPresenter.Create();
        _presenter.IsAlwaysOnTop = true;
        _presenter.IsResizable = false;
        _presenter.IsMaximizable = false;
        _presenter.IsMinimizable = false;
        _presenter.SetBorderAndTitleBar(false, false);
        Window.AppWindow.SetPresenter(_presenter);
        Window.AppWindow.HideFromSwitchers();
        WindowStyles.MakeToolWindow(Hwnd);
        _subclass = WndProc;
        Win32.SetWindowSubclass(Hwnd, _subclass, 1, 0);
        RegisterHotkeys();
        WindowStyles.MakeFrameless(Hwnd);
        WindowStyles.AllowHostBackdrop(Hwnd);
        _taskbarCreated = Win32.RegisterWindowMessage("TaskbarCreated");

        CreateTint();
        ApplyTheme();
        SyncItems(snap: true);
        if (WantsReserve) _appBar.Register(Hwnd);
        ApplyGlass();

        CompositionTarget.Rendering += OnFirstRendering;
        Window.AppWindow.Show(false); // shown without taking focus
        if (AutoHides) ScheduleHide(HideAfterStart);

        // If nothing was drawn after a second and a half, the window may need a real activation to start rendering.
        var check = _ui.CreateTimer();
        check.Interval = TimeSpan.FromMilliseconds(1500);
        check.IsRepeating = false;
        check.Tick += (_, _) =>
        {
            if (FirstFrame is not null) return;
            Log.Warn("no frame after AppWindow.Show(false): activating");
            Window.Activate();
        };
        check.Start();
    }

    private void OnFirstRendering(object? sender, object e)
    {
        CompositionTarget.Rendering -= OnFirstRendering;
        FirstFrame = Program.SinceProcessStart;
        Log.Info($"first frame {FirstFrame.Value.TotalMilliseconds:0} ms after the process started (Main +{Program.SinceMain.ElapsedMilliseconds} ms)");
        _firstFrame?.TrySetResult();
        _ui.TryEnqueue(DispatcherQueuePriority.Low, StartTracking);
    }

    /// <summary>The user started DockHub again while it runs: the dock shows itself and the Start button hops.</summary>
    public void Greet()
    {
        if (_fullscreenHidden) SetFullscreen(false);
        Reveal();
        var start = _items.FirstOrDefault(i => i.Kind == ItemKind.Start) ?? _items.FirstOrDefault();
        if (start is not null) Hop(start, 1);
    }

    /// <summary>Frees the screen edge. Any thread.</summary>
    public void ReleaseEdge() => _appBar.Remove();

    public void Close()
    {
        StopTracking();
        _loop.Stop();
        StopRefraction();
        ReleaseEdge();
        if (!IsBar && !IsSecondary) _host.Taskbar.StopWatching();
        StopClock();
        _preview?.Close();
        _hotkeys?.Dispose();
        foreach (var item in _items.Concat(_leaving)) item.Web?.Close();
        _winNumbers?.Dispose();
        Window.Close();
    }

    // ---------------------------------------------------------------- Settings

    public void OnSettingChanged(string setting)
    {
        if (_surface.Concerns(setting) is not { } name) return;
        switch (name)
        {
            case "items":
                SyncItems();
                if (IsBar) TickClock();
                break;
            case "theme" or "themeAccent" or "themeTint":
                ApplyTheme();
                break;
            case "language":
                Strings.Apply(Shared.Language);
                break;
            case "tintOpacity" or "backdrop":
                ApplyTint();
                break;
            case "liquidRefraction":
                UpdateRefraction();
                break;
            case "glass":
                ApplyGlass();
                break;
            case "iconPack" or "widgetStyle" or "alignWidgetWidths":
                ResizeItems();
                break;
            case "showRunningApps" or "combineButtons":
                SyncItems();
                break;
            case "hotkeys" or "winNumberHotkeys":
                RegisterHotkeys();
                break;
            case "taskbarMode":
                UpdateWinNumbers();
                break;
            case "runningIndicator":
                UpdateIndicators();
                break;
            case "edge" or "monitorDevice":
                // A new edge or display: the strip there is asked for afresh.
                _display = null;
                _appBar.Remove();
                if (WantsReserve) _appBar.Register(Hwnd);
                _stripDirty = true;
                ResizeItems();
                ApplyGlass();
                Relayout(snap: true);
                break;
            case "size" or "layout" or "edgeMargin" or "magnification" or "widthMode" or "alignment" or "autoHide":
                if (name == "autoHide")
                {
                    if (WantsReserve) _appBar.Register(Hwnd);
                    else _appBar.Remove();
                    _stripDirty = true;
                    ApplyAutoHide();
                }
                ResizeItems();
                ApplyGlass();
                Relayout(snap: true);
                break;
        }
    }

    public void OnV2Changed() => ApplyGlass();

    // ---------------------------------------------------------------- Placement

    /// <summary>
    /// Sizes and places the window on its edge of the primary display: as long as the bar plus room for magnified
    /// icons (or the whole edge at full width), and deeper while the pointer is on it.
    /// </summary>
    private void PlaceWindow()
    {
        if (Hwnd == 0) return;
        DpiScale = Win32.GetDpiForWindow(Hwnd) / 96.0;
        var m = Metrics;
        var display = Display;
        var outer = ToBox(display.OuterBounds);
        double edgeLine;
        if (_appBar.Registered)
        {
            // Asked again only when something changed: every SETPOS makes the shell rearrange the desktop.
            int strip = (int)Math.Ceiling((m.Margin + m.Thickness) * DpiScale);
            if (_stripDirty || strip != _stripPixels)
            {
                var r = new Win32.RECT { Left = (int)outer.X, Top = (int)outer.Y, Right = (int)outer.Right, Bottom = (int)outer.Bottom };
                _appBar.SetPosition(r, Edge, strip);
                _stripPixels = strip;
                _stripDirty = false;
            }
            // The strip's outer side: the screen edge, or the inner side of a taskbar on the same edge.
            var got = _appBar.Rect;
            edgeLine = Edge switch { DockEdge.Top => got.Top, DockEdge.Left => got.Left, DockEdge.Right => got.Right, _ => got.Bottom };
        }
        else
        {
            edgeLine = DockGeometry.EdgeLine(Edge, ToBox(WorkArea));
        }

        // A dock on a side starts below the top bar's strip (and ends above one at the bottom), as on a Mac.
        var span = !IsBar && !IsSecondary && _host.Bar is { ReservedStrip: { } barStrip } bar ? DockGeometry.Beside(outer, Edge, bar.EdgeOf, barStrip) : outer;
        double mainDip = WindowMainLength(DockGeometry.MainLength(Edge, span) / DpiScale);
        // The name's room comes only with the pointer (a hop alone grows the window less).
        _labelRoomPlaced = SeeThrough && _grown && _pointerOver;
        double depthDip = SeeThrough ? m.Margin + m.Thickness + (_grown ? GrowRoom : 0) + (_labelRoomPlaced ? LabelRoom : 0) : m.Thickness;
        double gapDip = SeeThrough ? 0 : m.Margin;
        if (_hidden && !SeeThrough)
        {
            // Glass over the whole window: hidden, the window is just the strip at the screen edge.
            depthDip = TriggerPixels / DpiScale;
            gapDip = 0;
        }
        var box = DockGeometry.Window(Edge, span, edgeLine, Math.Round(gapDip * DpiScale),
            Math.Ceiling(mainDip * DpiScale), Math.Ceiling(depthDip * DpiScale));
        var rect = new RectInt32((int)box.X, (int)box.Y, (int)box.Width, (int)box.Height);
        if (rect.X != WindowRect.X || rect.Y != WindowRect.Y || rect.Width != WindowRect.Width || rect.Height != WindowRect.Height)
        {
            WindowRect = rect;
            Window.AppWindow.MoveAndResize(rect);
        }
    }

    /// <summary>
    /// The display the dock stands on: the one 1.x's setting names, or the primary one when it names none or that
    /// display isn't connected now. Looked up again when displays or the setting change.
    /// </summary>
    public DisplayArea Display
    {
        get
        {
            if (_display is not null) return _display;
            _display = DisplayArea.Primary;
            _displayDevice = null;
            _monitor = Displays.Find(null)?.Monitor ?? 0;
            if ((SecondaryDevice ?? Shared.MonitorDevice) is { } wanted && Displays.Find(wanted) is { Primary: false } found)
            {
                try
                {
                    _display = DisplayArea.GetFromDisplayId(Win32Interop.GetDisplayIdFromMonitor(found.Monitor)) ?? DisplayArea.Primary;
                    _displayDevice = found.Device;
                    _monitor = found.Monitor;
                }
                catch (Exception e)
                {
                    Log.Warn($"display {wanted}: {e.Message}");
                }
            }
            return _display;
        }
    }

    /// <summary>
    /// What other windows may use of that display, read from Windows each time: a DisplayArea kept its first work area
    /// after the bar had taken its strip, and windows opened over the bar.
    /// </summary>
    public RectInt32 WorkArea
    {
        get
        {
            var fallback = Display.WorkArea;
            nint monitor = _monitor;
            foreach (var d in Displays.All())
                if (d.Monitor == monitor) return new RectInt32(d.WorkArea.Left, d.WorkArea.Top, d.WorkArea.Right - d.WorkArea.Left, d.WorkArea.Bottom - d.WorkArea.Top);
            return fallback;
        }
    }

    /// <summary>The monitor handle of the display the dock stands on.</summary>
    public nint Monitor
    {
        get
        {
            _ = Display;
            return _monitor;
        }
    }

    /// <summary>The display's device name (\\.\DISPLAY2), or null on the primary display.</summary>
    public string? DisplayDevice
    {
        get
        {
            _ = Display;
            return _displayDevice;
        }
    }

    private static Box ToBox(RectInt32 r) => new(r.X, r.Y, r.Width, r.Height);

    /// <summary>The window's size in DIP.</summary>
    private (double Width, double Height) WindowDip => (WindowRect.Width / DpiScale, WindowRect.Height / DpiScale);

    // ---------------------------------------------------------------- Window messages

    private nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint data)
    {
        if (_tracker?.OnMessage(msg, wParam, lParam) == true) return 0;
        switch (msg)
        {
            case AppBar.CallbackMessage:
                if ((int)wParam == Win32.ABN_POSCHANGED)
                {
                    _stripDirty = true;
                    _ui.TryEnqueue(() => Relayout(snap: true));
                }
                else if ((int)wParam == Win32.ABN_FULLSCREENAPP)
                {
                    // DockHub's own sheets (drawing on the screen) cover a display too; the dock stays with them.
                    bool fullscreen = lParam != 0 && !DesktopWatch.IsOwn(Win32.GetForegroundWindow());
                    _ui.TryEnqueue(() =>
                    {
                        FullscreenApp = fullscreen;
                        FullscreenChanged?.Invoke();
                        SetFullscreen(fullscreen);
                    });
                }
                return 0;
            case GlobalHotkeys.WM_HOTKEY:
                int hotkey = (int)wParam;
                _ui.TryEnqueue(() => OnHotkey(hotkey));
                return 0;
            // The whole window is client area: nothing is left for a frame.
            case Win32.WM_NCCALCSIZE when wParam != 0:
                return 0;
            case Win32.WM_MOUSEACTIVATE when _noActivate:
                return Win32.MA_NOACTIVATE;
            case Win32.WM_ERASEBKGND when Glass != GlassKind.Acrylic:
                if (WindowStyles.EraseTransparent(hwnd, wParam)) return 1;
                break;
            case Win32.WM_DWMCOMPOSITIONCHANGED when Glass != GlassKind.Acrylic:
                WindowStyles.MakeSeeThrough(hwnd);
                break;
            case Win32.WM_DISPLAYCHANGE or Win32.WM_DPICHANGED:
                _stripDirty = true;
                if (msg == Win32.WM_DISPLAYCHANGE) _ui.TryEnqueue(() =>
                {
                    _display = null;
                    DisplaysChanged?.Invoke();
                });
                _ui.TryEnqueue(() => { ResizeItems(); Relayout(snap: true); });
                break;
            case Win32.WM_SETTINGCHANGE:
                _ui.TryEnqueue(() =>
                {
                    _systemAnimations = null;
                    // The theme or Windows' accent color may have changed; nothing redraws if neither did.
                    ApplyTheme();
                });
                break;
            case Win32.WM_POWERBROADCAST:
                _ui.TryEnqueue(_host.OnPowerChanged);
                break;
            case WM_QUERYENDSESSION:
                return 1;
            case WM_ENDSESSION when wParam != 0 && !IsSecondary:
                // Windows is shutting down or signing out: there may be no later moment to give things back.
                _host.Exit("Windows is ending the session");
                return 0;
        }
        if (msg == _taskbarCreated && _taskbarCreated != 0 && !SystemTray.JustCalled)
        {
            // Explorer restarted: its new taskbar doesn't know the dock's strip.
            Log.Info("Explorer restarted");
            _ui.TryEnqueue(() =>
            {
                _appBar.Remove();
                if (WantsReserve) _appBar.Register(Hwnd);
                _stripDirty = true;
                Relayout(snap: true);
            });
        }
        return Win32.DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    private const uint WM_QUERYENDSESSION = 0x0011, WM_ENDSESSION = 0x0016;

    /// <summary>Displays were added, removed or rearranged.</summary>
    public event Action? DisplaysChanged;

    /// <summary>A full-screen app (a game, a video) has the screen the dock is on.</summary>
    public bool FullscreenApp { get; private set; }

    public event Action? FullscreenChanged;

    /// <summary>A full-screen app (a game, a video) gets the screen: the dock steps aside while it runs.</summary>
    private void SetFullscreen(bool fullscreen)
    {
        if (_presenter is null) return;
        if (Shared.HideOnFullscreen)
        {
            if (fullscreen == _fullscreenHidden) return;
            _fullscreenHidden = fullscreen;
            if (fullscreen) Window.AppWindow.Hide();
            else Window.AppWindow.Show(false);
        }
        else
        {
            _presenter.IsAlwaysOnTop = !fullscreen;
        }
    }
}
