using System.Numerics;
using System.Text.Json.Nodes;
using DockHub.Core.Design;
using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;
using DockHub.Platform;
using DockHub.UI.Design;
using DockHub.UI.Widgets;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using VirtualKey = Windows.System.VirtualKey;

namespace DockHub.Dock;

/// <summary>
/// A widget's panel: the bigger view a widget sends with its small one (a list to tick, a note to type, the buttons
/// that don't fit on the dock). Opens beside the widget, takes the focus so its text boxes take typing, and closes
/// when the focus goes elsewhere or on Esc, like the control center. While it is open the widget keeps sending its
/// panel and it updates in place.
/// </summary>
internal sealed class WidgetPanelWindow
{
    private const double Pad = 18, MinWidth = 220, MaxHeight = 560;

    private readonly AppHost _host;
    private readonly DockWindow _dock;
    private readonly Window _window = new();
    private readonly Grid _root = new();
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly WidgetView _view = new(interactive: true);
    private readonly nint _hwnd;
    private readonly Win32.SubclassProc _subclass;
    private RectInt32 _anchor;
    private RectInt32? _area;
    private bool _activated, _closed, _acrylic;
    private Size _size;

    private WidgetPanelWindow(AppHost host, DockWindow dock, string id, RectInt32 anchor)
    {
        _host = host;
        _dock = dock;
        Id = id;
        _anchor = anchor;
        _window.Content = _root;
        _window.AppWindow.Title = "DockHub widget";
        _hwnd = Win32Interop.GetWindowFromWindowId(_window.AppWindow.Id);
        var presenter = OverlappedPresenter.Create();
        presenter.IsAlwaysOnTop = true;
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.SetBorderAndTitleBar(false, false);
        _window.AppWindow.SetPresenter(presenter);
        _window.AppWindow.HideFromSwitchers();
        WindowStyles.MakeToolWindow(_hwnd);
        WindowStyles.SetActivatable(_hwnd, true);
        _subclass = WndProc;
        Win32.SetWindowSubclass(_hwnd, _subclass, 1, 0);
        WindowStyles.MakeFrameless(_hwnd);
        WindowStyles.SetCorners(_hwnd, rounded: true);
        try
        {
            _window.SystemBackdrop = new Microsoft.UI.Xaml.Media.DesktopAcrylicBackdrop();
            _acrylic = true;
        }
        catch (Exception e)
        {
            Log.Warn("widget panel backdrop: " + e.Message);
        }

        _scroll.Content = _view.Element;
        _view.Element.Margin = new Thickness(Pad);
        _view.Element.HorizontalAlignment = HorizontalAlignment.Left;
        _view.Element.VerticalAlignment = VerticalAlignment.Top;
        _root.Children.Add(_scroll);
        _root.KeyDown += OnKey;
        Theme();
        // The first measure runs before the window has laid anything out: the panel takes its real size once it has.
        _view.Element.SizeChanged += (_, _) =>
        {
            if (_closed) return;
            var old = _size;
            Measure();
            if (old != _size) Place();
        };
        _view.Pressed += OnPressed;

        _window.Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated)
            {
                if (_activated) _host.Ui.TryEnqueue(Close);
                return;
            }
            _activated = true;
        };
        _window.Closed += (_, _) => Closed();
        host.Dock.PaletteChanged += OnPaletteChanged;
    }

    /// <summary>The panel open now, if any: one at a time.</summary>
    public static WidgetPanelWindow? Current { get; private set; }

    private static DateTime s_lastClosed;
    private static string? s_lastId;

    /// <summary>The widget whose panel this is.</summary>
    public string Id { get; }

    public RectInt32 Rect { get; private set; }

    /// <summary>The measurement: what the panel shows, as text.</summary>
    public string Summary => string.Join(" | ", Texts(_view.Element).Where(t => t.Length > 0).Take(12));

    /// <summary>Presses a button of the panel as a click would (measurement).</summary>
    public void Press(string action, string? text = null) => OnPressed(action, text);

    /// <summary>Opens the widget's panel, or closes it when it is the one open.</summary>
    public static void Toggle(AppHost host, DockWindow dock, string id, RectInt32? anchor, RectInt32? area = null)
    {
        if (Current is { } open)
        {
            bool same = open.Id == id;
            open.Close();
            if (same) return;
        }
        // The click on the widget that took the focus from its panel (and closed it) must not open it again.
        if (s_lastId == id && DateTime.UtcNow - s_lastClosed < TimeSpan.FromMilliseconds(250)) return;
        Open(host, dock, id, anchor, area);
    }

    /// <param name="area">For a widget that isn't on a dock: the work area it is in; the panel goes above it, or below without room.</param>
    public static WidgetPanelWindow? Open(AppHost host, DockWindow dock, string id, RectInt32? anchor, RectInt32? area = null)
    {
        if (host.LastWidgetPanel(id) is not { } panel) return null;
        Current?.Close();
        try
        {
            var window = new WidgetPanelWindow(host, dock, id, anchor ?? dock.WindowRect) { _area = area };
            Current = window;
            window.Show(panel);
            window.Place();
            host.Widgets.Press(id, Core.Protocol.View.PanelOpened);
            window._window.Activate();
            if (Win32.GetForegroundWindow() != window._hwnd) WindowTracker.Activate(window._hwnd);
            var from = dock.EdgeOf switch { DockEdge.Left => new Vector2(-1, 0), DockEdge.Right => new Vector2(1, 0), DockEdge.Top => new Vector2(0, -1), _ => new Vector2(0, 1) };
            DockHub.UI.Motion.Appear.Rise(window._root, host.Dock.Motion, from);
            return window;
        }
        catch (Exception e)
        {
            Log.Error("widget panel", e);
            Current = null;
            return null;
        }
    }

    /// <summary>The widget sent its panel again: drawn in place, the window grows or shrinks to it.</summary>
    public void Show(JsonObject panel)
    {
        if (_closed) return;
        _view.Show(panel, _host.Dock.Palette);
        // A list starts at the left; a panel of centered lines (the clock) stays in the middle of a wider window.
        _view.Element.HorizontalAlignment = (string?)panel["align"] == "start" ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        var old = _size;
        Measure();
        if (old != _size && old != default) Place();
    }

    public void Close()
    {
        if (_closed) return;
        try
        {
            _window.Close();
        }
        catch (Exception e)
        {
            Log.Warn($"widget panel didn't close: {e.Message}");
            Closed();
        }
    }

    private void Closed()
    {
        if (_closed) return;
        _closed = true;
        _host.Widgets.Press(Id, Core.Protocol.View.PanelClosed);
        _host.Dock.PaletteChanged -= OnPaletteChanged;
        s_lastClosed = DateTime.UtcNow;
        s_lastId = Id;
        if (ReferenceEquals(Current, this)) Current = null;
    }

    private void OnPressed(string action, string? text)
    {
        if (action == Core.Protocol.View.OpenPanel) return;
        _host.PressWidget(Id, action, text);
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        e.Handled = true;
        Close();
    }

    private void OnPaletteChanged()
    {
        if (_closed) return;
        Theme();
        _view.Restyle(_host.Dock.Palette);
    }

    /// <summary>The dock's colors: its surface over the acrylic, its theme for text boxes, its accent on controls.</summary>
    private void Theme()
    {
        var palette = _host.Dock.Palette;
        _root.RequestedTheme = _host.Dock.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        var kit = new Kit(palette);
        kit.Popup(_root, _acrylic);
        kit.TintControls(_root);
    }

    private nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint data)
    {
        if (msg == Win32.WM_NCCALCSIZE && wParam != 0) return 0;
        return Win32.DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    private void Measure()
    {
        // The rim takes a DIP of the window on every side.
        const double rim = 2;
        _view.Element.Measure(new Windows.Foundation.Size(420, double.PositiveInfinity));
        var desired = _view.Element.DesiredSize;
        // DesiredSize holds the view's margin (the padding) already.
        _size = new Size(Math.Max(MinWidth, Math.Ceiling(desired.Width) + rim), Math.Min(MaxHeight, Math.Ceiling(desired.Height) + rim));
    }

    /// <summary>Beside the widget, on the screen's side of the dock, kept inside the work area.</summary>
    private void Place()
    {
        if (_size == default) Measure();
        double scale = Win32.GetDpiForWindow(_hwnd) is var dpi and > 0 ? dpi / 96.0 : 1;
        var area = _area ?? _dock.WorkArea;
        int w = (int)Math.Ceiling(_size.Width * scale), h = (int)Math.Ceiling(_size.Height * scale), gap = (int)(10 * scale);
        int cx = _anchor.X + _anchor.Width / 2, cy = _anchor.Y + _anchor.Height / 2;
        int x, y;
        var edge = _area is null ? _dock.EdgeOf : _anchor.Y - h - gap < area.Y ? DockEdge.Top : DockEdge.Bottom;
        switch (edge)
        {
            case DockEdge.Left:
                x = _anchor.X + _anchor.Width + gap;
                y = cy - h / 2;
                break;
            case DockEdge.Right:
                x = _anchor.X - w - gap;
                y = cy - h / 2;
                break;
            case DockEdge.Top:
                x = cx - w / 2;
                y = _anchor.Y + _anchor.Height + gap;
                break;
            default:
                x = cx - w / 2;
                y = _anchor.Y - h - gap;
                break;
        }
        x = Math.Clamp(x, area.X + gap, Math.Max(area.X + gap, area.X + area.Width - w - gap));
        y = Math.Clamp(y, area.Y + gap, Math.Max(area.Y + gap, area.Y + area.Height - h - gap));
        Rect = new RectInt32(x, y, w, Math.Min(h, area.Height - 2 * gap));
        _window.AppWindow.MoveAndResize(Rect);
    }

    private static IEnumerable<string> Texts(DependencyObject element)
    {
        if (element is TextBlock t) yield return t.Text;
        if (element is TextBox box) yield return "[" + (box.Text.Length > 0 ? box.Text : box.PlaceholderText) + "]";
        int count = VisualTreeHelper.GetChildrenCount(element);
        for (int i = 0; i < count; i++)
            foreach (string s in Texts(VisualTreeHelper.GetChild(element, i)))
                yield return s;
    }

    private readonly record struct Size(double Width, double Height);
}
