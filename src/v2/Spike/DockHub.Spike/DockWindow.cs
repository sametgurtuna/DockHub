using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace DockHub.Spike;

/// <summary>
/// The spike's dock: a borderless, always-on-top WinUI 3 window that isn't in the taskbar or Alt+Tab, doesn't take
/// focus when clicked, reserves space at the bottom of the screen and puts glass behind its bar in one of four ways.
///
/// Everything is drawn on a fixed-size stage anchored to the bottom center of the window, so growing the window
/// (room for magnified icons) never moves what is already on screen.
/// </summary>
internal sealed partial class DockWindow
{
    // Layout in device-independent pixels.
    private const double IconSize = 48, Gap = 6, Pad = 10, BarHeight = 64, BottomMargin = 8;
    private const double StageWidth = 2400, StageHeight = 240, SideMargin = 44;

    private readonly Options _options;
    private readonly DispatcherQueue _ui;
    private readonly Canvas _root;
    private readonly Canvas _stage;
    private readonly Canvas _tintHost;
    private readonly Border _hitArea;
    private readonly AppBar _appBar = new();
    private OverlappedPresenter? _presenter;
    private Native.SubclassProc? _subclass;
    private ShapedGlassBackdrop? _shaped;
    private AlwaysOnAcrylicBackdrop? _acrylic;
    private ShapeVisual? _tintVisual;
    private CompositionRoundedRectangleGeometry? _tintGeometry;
    private CompositionSpriteShape? _tintShape;
    private bool _noActivate = true;
    private double _scale = 1;
    private RectInt32 _windowRect;
    private TaskCompletionSource? _firstFrame = new();
    private bool _stripDirty = true;
    private int _stripHeight;

    public Window Window { get; }
    public nint Hwnd { get; private set; }
    public WidgetHostClient Widgets { get; }
    public GlassMode Mode { get; private set; }
    public bool Reserve { get; private set; }
    public double Scale => _scale;
    public RectInt32 WindowRect => _windowRect;
    public TimeSpan? FirstFrame { get; private set; }
    public Task FirstFrameShown => _firstFrame?.Task ?? Task.CompletedTask;

    /// <summary>Glass and the dock's own layout differ by mode: whole-window glass has no room above the bar.</summary>
    private bool SeeThrough => Mode is GlassMode.Shaped or GlassMode.Color;
    private double MaxScale => SeeThrough ? 1.7 : 1.18;
    private double Headroom => SeeThrough ? IconSize * 0.7 + 12 : 0;
    private double Corner => SeeThrough ? 20 : 8;
    private double BarBottomInStage => StageHeight - (SeeThrough ? BottomMargin : 0);

    public DockWindow(Options options)
    {
        _options = options;
        _ui = DispatcherQueue.GetForCurrentThread();
        Mode = options.Glass;
        Reserve = options.Reserve;

        Window = new Window { Title = "DockHub 2.0 spike" };
        _stage = new Canvas { Width = StageWidth, Height = StageHeight };
        _tintHost = new Canvas { Width = StageWidth, Height = StageHeight, IsHitTestVisible = false };
        _hitArea = new Border { Background = new SolidColorBrush(Colors.Transparent) };
        _stage.Children.Add(_tintHost);
        _stage.Children.Add(_hitArea);
        _root = new Canvas();
        _root.Children.Add(_stage);
        _root.SizeChanged += (_, e) => PlaceStage(e.NewSize.Width, e.NewSize.Height);
        Window.Content = _root;

        Widgets = new WidgetHostClient(_ui);
        Widgets.WidgetUpdated += OnWidgetUpdated;
        Widgets.StateChanged += OnWidgetStateChanged;

        HookPointer();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => _appBar.Remove();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { Log.Write("crash: " + e.ExceptionObject); _appBar.Remove(); };
    }

    public void Show()
    {
        Hwnd = Win32Interop.GetWindowFromWindowId(Window.AppWindow.Id);
        _scale = Native.GetDpiForWindow(Hwnd) / 96.0;

        _presenter = OverlappedPresenter.Create();
        _presenter.IsAlwaysOnTop = true;
        _presenter.IsResizable = false;
        _presenter.IsMaximizable = false;
        _presenter.IsMinimizable = false;
        _presenter.SetBorderAndTitleBar(false, false);
        Window.AppWindow.SetPresenter(_presenter);
        Window.AppWindow.IsShownInSwitchers = false;
        Native.AddExStyle(Hwnd, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE, Native.WS_EX_APPWINDOW);
        _subclass = WndProc;
        Native.SetWindowSubclass(Hwnd, _subclass, 1, 0);
        Native.MakeFrameless(Hwnd);
        HideBorder();
        int hostBackdrop = 1;
        Native.DwmSetWindowAttribute(Hwnd, Native.DWMWA_USE_HOSTBACKDROPBRUSH, ref hostBackdrop, sizeof(int));

        CreateTint();
        LoadItems();
        if (Reserve) _appBar.Register(Hwnd);
        SetGlass(Mode);

        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnFirstRendering;
        Window.AppWindow.Show(false); // shown without taking focus
        _ui.TryEnqueue(DispatcherQueuePriority.Low, () => Widgets.Start());

        // If nothing was drawn after a second and a half, the window may need a real activation to start rendering.
        var check = _ui.CreateTimer();
        check.Interval = TimeSpan.FromMilliseconds(1500);
        check.IsRepeating = false;
        check.Tick += (_, _) =>
        {
            if (FirstFrame is null)
            {
                Log.Write("no frame after AppWindow.Show(false): activating");
                Window.Activate();
            }
        };
        check.Start();
    }

    private void OnFirstRendering(object? sender, object e)
    {
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnFirstRendering;
        FirstFrame = Program.SinceProcessStart;
        Log.Write($"first frame {FirstFrame.Value.TotalMilliseconds:0} ms after the process started (Main +{Program.SinceMain.ElapsedMilliseconds} ms)");
        _firstFrame?.TrySetResult();
    }

    public void Exit()
    {
        Widgets.Dispose();
        _appBar.Remove();
        Application.Current.Exit();
    }

    // ---------------------------------------------------------------- Glass

    public void SetGlass(GlassMode mode)
    {
        Mode = mode;
        Native.SetAccent(Hwnd, 0, 0);
        _shaped = null;
        _acrylic = null;
        int corner = SeeThrough ? 1 : 2; // 1: no DWM rounding, 2: rounded
        Native.DwmSetWindowAttribute(Hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        if (mode == GlassMode.Acrylic) Native.ResetSeeThrough(Hwnd);
        switch (mode)
        {
            case GlassMode.Shaped:
                Native.MakeSeeThrough(Hwnd);
                Window.SystemBackdrop = _shaped = new ShapedGlassBackdrop();
                break;
            case GlassMode.Acrylic:
                Window.SystemBackdrop = _acrylic = new AlwaysOnAcrylicBackdrop();
                break;
            case GlassMode.Accent:
                Native.MakeSeeThrough(Hwnd);
                Window.SystemBackdrop = new ClearBackdrop();
                Native.SetAccent(Hwnd, 4, Theme.AccentGradient);
                break;
            case GlassMode.Color:
                Native.MakeSeeThrough(Hwnd);
                Window.SystemBackdrop = new ClearBackdrop();
                break;
        }
        if (_tintShape is not null) _tintShape.FillBrush = TintCompositor.CreateColorBrush(Theme.Tint(mode));
        _grown = false;
        _factor = _factorTarget = 0;
        PlaceWindow();
        ApplyFrame();
        HideBorder();
        Log.Write($"glass: {mode} ({GlassStatus})");
    }

    public string GlassStatus => Mode switch
    {
        GlassMode.Shaped => _shaped?.Status ?? "-",
        GlassMode.Acrylic => _acrylic?.Status ?? "-",
        _ => "ok",
    };

    private Compositor TintCompositor => ElementCompositionPreview.GetElementVisual(_tintHost).Compositor;

    /// <summary>The bar's tint and rim, a composition shape under the icons (in the stage's coordinates).</summary>
    private void CreateTint()
    {
        var c = TintCompositor;
        _tintGeometry = c.CreateRoundedRectangleGeometry();
        _tintShape = c.CreateSpriteShape(_tintGeometry);
        _tintShape.FillBrush = c.CreateColorBrush(Theme.Tint(Mode));
        _tintShape.StrokeBrush = c.CreateColorBrush(Theme.Rim);
        _tintShape.StrokeThickness = 1;
        _tintVisual = c.CreateShapeVisual();
        _tintVisual.Size = new System.Numerics.Vector2((float)StageWidth, (float)StageHeight);
        _tintVisual.Shapes.Add(_tintShape);
        ElementCompositionPreview.SetElementChildVisual(_tintHost, _tintVisual);
    }

    /// <summary>Moves the tint, the hit area and the shaped glass to the bar's current place and width.</summary>
    private void PlaceBar(double width)
    {
        double left = StageWidth / 2 - width / 2, top = BarBottomInStage - BarHeight;
        if (_tintGeometry is not null)
        {
            _tintGeometry.Offset = new System.Numerics.Vector2((float)left + 0.5f, (float)top + 0.5f);
            _tintGeometry.Size = new System.Numerics.Vector2((float)width - 1, (float)BarHeight - 1);
            _tintGeometry.CornerRadius = new System.Numerics.Vector2((float)Corner, (float)Corner);
        }

        double hitTop = top - (_grown ? Headroom : 0);
        Canvas.SetLeft(_hitArea, left);
        Canvas.SetTop(_hitArea, hitTop);
        _hitArea.Width = width;
        _hitArea.Height = BarBottomInStage - hitTop;

        if (_shaped is not null && _windowRect.Width > 0)
        {
            // Stage coordinates to window pixels: the stage is centered and sits on the window's bottom edge.
            double windowW = _windowRect.Width / _scale, windowH = _windowRect.Height / _scale;
            double stageLeft = (windowW - StageWidth) / 2, stageTop = windowH - StageHeight;
            _shaped.SetShape((float)((stageLeft + left) * _scale), (float)((stageTop + top) * _scale),
                             (float)(width * _scale), (float)(BarHeight * _scale), (float)(Corner * _scale),
                             _windowRect.Width, _windowRect.Height);
        }
    }

    // ---------------------------------------------------------------- Placement

    public void SetReserve(bool on)
    {
        Reserve = on;
        if (on) _appBar.Register(Hwnd);
        else _appBar.Remove();
        _stripDirty = true;
        PlaceWindow();
    }

    /// <summary>
    /// Sizes and places the window: centered at the bottom of the primary display (above the reserved strip's bottom),
    /// as wide as the bar plus room for magnification, and taller while the pointer is on it.
    /// </summary>
    private void PlaceWindow()
    {
        if (Hwnd == 0) return;
        _scale = Native.GetDpiForWindow(Hwnd) / 96.0;
        var display = DisplayArea.Primary;
        var outer = display.OuterBounds;
        int bottom;
        if (Reserve && _appBar.Registered)
        {
            // Asked again only when something changed: every SETPOS makes the shell rearrange the desktop.
            int height = (int)Math.Ceiling((BarHeight + BottomMargin) * _scale);
            if (_stripDirty || height != _stripHeight)
            {
                _appBar.SetPosition(outer, height);
                _stripHeight = height;
                _stripDirty = false;
            }
            bottom = _appBar.Rect.Bottom;
        }
        else
        {
            var work = display.WorkArea;
            bottom = work.Y + work.Height;
        }

        double barWidth = Math.Max(TargetBarWidth, double.IsNaN(_barWidth) ? 0 : _barWidth);
        double widthDip, heightDip;
        if (SeeThrough)
        {
            widthDip = barWidth + 2 * SideMargin;
            heightDip = BarHeight + BottomMargin + (_grown ? Headroom : 0);
        }
        else
        {
            widthDip = barWidth + IconSize * (MaxScale - 1) * 2;
            heightDip = BarHeight;
            bottom -= (int)Math.Round(BottomMargin * _scale);
        }

        int w = (int)Math.Ceiling(widthDip * _scale), h = (int)Math.Ceiling(heightDip * _scale);
        var rect = new RectInt32(outer.X + (outer.Width - w) / 2, bottom - h, w, h);
        if (rect.X != _windowRect.X || rect.Y != _windowRect.Y || rect.Width != _windowRect.Width || rect.Height != _windowRect.Height)
        {
            _windowRect = rect;
            Window.AppWindow.MoveAndResize(rect);
        }
        PlaceStage(_windowRect.Width / _scale, _windowRect.Height / _scale);
        PlaceBar(DisplayedBarWidth);
    }

    /// <summary>
    /// The stage is centered on the window and sits on its bottom edge. Set right when the window is resized (and again
    /// when the content's size changes) so what is on screen doesn't move when the window grows.
    /// </summary>
    private void PlaceStage(double windowWidth, double windowHeight)
    {
        if (windowWidth <= 0 || windowHeight <= 0) return;
        _stage.Translation = new System.Numerics.Vector3((float)((windowWidth - StageWidth) / 2), (float)(windowHeight - StageHeight), 0);
    }

    /// <summary>Windows 11 draws a thin border around every window; the dock has none. Asked again after every glass change.</summary>
    private void HideBorder()
    {
        int none = unchecked((int)0xFFFFFFFE);
        Native.DwmSetWindowAttribute(Hwnd, Native.DWMWA_BORDER_COLOR, ref none, sizeof(int));
    }

    // ---------------------------------------------------------------- Window messages

    private nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint data)
    {
        switch (msg)
        {
            case AppBar.CallbackMessage:
                if ((int)wParam == Native.ABN_POSCHANGED)
                {
                    _stripDirty = true;
                    _ui.TryEnqueue(PlaceWindow);
                }
                else if ((int)wParam == Native.ABN_FULLSCREENAPP && _presenter is not null)
                {
                    bool fullscreen = lParam != 0;
                    _ui.TryEnqueue(() => _presenter.IsAlwaysOnTop = !fullscreen);
                }
                return 0;
            // The whole window is client area: nothing is left for a frame.
            case Native.WM_NCCALCSIZE when wParam != 0:
                return 0;
            case Native.WM_MOUSEACTIVATE when _noActivate:
                return Native.MA_NOACTIVATE;
            case Native.WM_ERASEBKGND when Mode != GlassMode.Acrylic:
                if (Native.GetClientRect(hwnd, out var rect))
                {
                    nint black = Native.CreateSolidBrush(0);
                    Native.FillRect(wParam, ref rect, black);
                    Native.DeleteObject(black);
                    return 1;
                }
                break;
            case Native.WM_DWMCOMPOSITIONCHANGED when Mode != GlassMode.Acrylic:
                Native.MakeSeeThrough(hwnd);
                break;
        }
        return Native.DefSubclassProc(hwnd, msg, wParam, lParam);
    }
}
