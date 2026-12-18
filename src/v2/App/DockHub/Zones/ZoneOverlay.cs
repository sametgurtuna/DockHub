using DockHub.Core.Design;
using DockHub.Core.Windowing;
using DockHub.Platform;
using DockHub.UI.Design;
using DockHub.UI.Glass;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics;

namespace DockHub.Zones;

/// <summary>
/// The drag zones over a display's work area while a window is dragged with Shift held, as 1.x draws them: the work
/// area dimmed a little, every zone a soft panel in the accent color, the one under the pointer brighter. See-through
/// where nothing is drawn, never activated. The pointer belongs to the window being dragged the whole time, so the
/// overlay never gets a click. Made on first use and kept, hidden, for the next drag.
/// </summary>
internal sealed class ZoneOverlay
{
    private const double Inset = 8, Radius = 14;

    private readonly Window _window = new();
    private readonly Canvas _root = new() { IsHitTestVisible = false };
    private readonly nint _hwnd;
    private readonly Win32.SubclassProc _subclass;
    private readonly List<Rectangle> _panels = [];
    private ScreenBox _work;
    private IReadOnlyList<ScreenBox> _zones = [];
    private uint _accent;
    private int _hot = -1;

    public ZoneOverlay()
    {
        _window.Content = _root;
        _window.SystemBackdrop = new ClearBackdrop();
        _hwnd = Win32Interop.GetWindowFromWindowId(_window.AppWindow.Id);
        var presenter = OverlappedPresenter.Create();
        presenter.IsAlwaysOnTop = true;
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.SetBorderAndTitleBar(false, false);
        _window.AppWindow.SetPresenter(presenter);
        _window.AppWindow.IsShownInSwitchers = false;
        _window.AppWindow.Title = "DockHub zones";
        WindowStyles.MakeToolWindow(_hwnd);
        _subclass = WndProc;
        Win32.SetWindowSubclass(_hwnd, _subclass, 1, 0);
        WindowStyles.MakeFrameless(_hwnd);
        WindowStyles.MakeSeeThrough(_hwnd);
        WindowStyles.SetCorners(_hwnd, rounded: false);
        WindowStyles.HideBorder(_hwnd);
    }

    public bool Shown { get; private set; }

    /// <summary>The zone the window goes to if dropped now, if any.</summary>
    public ScreenBox? Chosen => Shown && _hot >= 0 && _hot < _zones.Count ? _zones[_hot] : null;

    /// <summary>Where it is, in physical pixels (measurement).</summary>
    public RectInt32 Rect { get; private set; }

    public void ShowZones(ScreenBox work, IReadOnlyList<ScreenBox> zones, int hot, Palette palette, bool dark)
    {
        bool moved = !Shown || work != _work;
        bool redraw = moved || palette.Accent != _accent || !zones.SequenceEqual(_zones);
        _work = work;
        _zones = zones;
        _accent = palette.Accent;
        if (moved) PlaceOnWork();
        if (redraw) Draw(dark);
        if (redraw || hot != _hot)
        {
            _hot = hot;
            for (int i = 0; i < _panels.Count; i++) Paint(_panels[i], i == hot);
        }
        if (!Shown)
        {
            _window.AppWindow.Show(false);
            Shown = true;
        }
    }

    public void HideZones()
    {
        _hot = -1;
        if (!Shown) return;
        Shown = false;
        _window.AppWindow.Hide();
    }

    public void Close()
    {
        HideZones();
        try
        {
            _window.Close();
        }
        catch (Exception)
        {
            // Closing as the app ends.
        }
    }

    private void PlaceOnWork()
    {
        Rect = new RectInt32(_work.X, _work.Y, _work.Width, _work.Height);
        _window.AppWindow.MoveAndResize(Rect);
        // A display with another DPI makes Windows suggest another size as the window moves onto it: put it back.
        if (Win32.GetWindowRect(_hwnd, out var now) && (now.Left != _work.X || now.Top != _work.Y || now.Width != _work.Width || now.Height != _work.Height))
            _window.AppWindow.MoveAndResize(Rect);
    }

    private void Draw(bool dark)
    {
        double scale = Win32.GetDpiForWindow(_hwnd) is var dpi and > 0 ? dpi / 96.0 : 1;
        _root.Background = Brushes.Of(dark ? 0x30000000u : 0x18000000u);
        _root.Children.Clear();
        _panels.Clear();
        foreach (var zone in _zones)
        {
            double left = (zone.X - _work.X) / scale + Inset, top = (zone.Y - _work.Y) / scale + Inset;
            double width = zone.Width / scale - 2 * Inset, height = zone.Height / scale - 2 * Inset;
            var panel = new Rectangle
            {
                Width = Math.Max(0, width),
                Height = Math.Max(0, height),
                RadiusX = Radius,
                RadiusY = Radius,
            };
            Canvas.SetLeft(panel, left);
            Canvas.SetTop(panel, top);
            _root.Children.Add(panel);
            _panels.Add(panel);
        }
    }

    private void Paint(Rectangle panel, bool hot)
    {
        uint rgb = _accent & 0x00FFFFFF;
        panel.Fill = Brushes.Of((hot ? 0x70000000u : 0x26000000u) | rgb);
        panel.Stroke = Brushes.Of((hot ? 0xE6000000u : 0x80000000u) | rgb);
        panel.StrokeThickness = hot ? 2.5 : 1.5;
    }

    private nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint data)
    {
        switch (msg)
        {
            case Win32.WM_NCCALCSIZE when wParam != 0:
                return 0;
            case Win32.WM_MOUSEACTIVATE:
                return Win32.MA_NOACTIVATE;
            case Win32.WM_ERASEBKGND:
                if (WindowStyles.EraseTransparent(hwnd, wParam)) return 1;
                break;
        }
        return Win32.DefSubclassProc(hwnd, msg, wParam, lParam);
    }
}
