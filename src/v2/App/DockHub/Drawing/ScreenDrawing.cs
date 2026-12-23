using DockHub.Core.Design;
using DockHub.Core.Diagnostics;
using DockHub.Core.Drawing;
using DockHub.Platform;
using DockHub.UI.Design;
using DockHub.UI.Glass;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;
using VirtualKey = Windows.System.VirtualKey;

namespace DockHub.Drawing;

/// <summary>
/// Drawing over everything, as in 1.x: a see-through window on each display and the pens at the top of the one with the
/// pointer. Esc or the close button ends it; nothing is kept.
/// </summary>
internal static class ScreenDrawing
{
    private static List<Sheet>? s_open;

    /// <summary>Which sheet each line went to, for one undo across displays.</summary>
    private static readonly List<Sketch> s_order = [];

    public static bool ControlDown => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    public static bool IsOpen => s_open is not null;

    public static int Lines => s_open?.Sum(s => s.Sketch.Strokes.Count) ?? 0;

    public static void Toggle(AppHost host)
    {
        if (s_open is not null)
        {
            Close();
            return;
        }
        try
        {
            App.Current.EnsureControlResources();
            Win32.GetCursorPos(out var pointer);
            var displays = Displays.All();
            string with = (Displays.At(pointer.X, pointer.Y) ?? displays[0]).Device;
            var pen = new Pen { Color = Sketch.Colors[2] };
            s_order.Clear();
            s_open = displays.Select(d => new Sheet(host, d, pen)).ToList();
            var main = s_open.FirstOrDefault(s => s.Device == with) ?? s_open[0];
            main.AddTools(host, pen);
            foreach (var sheet in s_open.Where(s => s != main)) sheet.Show();
            main.Show();
            main.Focus();
        }
        catch (Exception e)
        {
            Log.Error("drawing on the screen", e);
            Close();
        }
    }

    public static void Close()
    {
        var open = s_open;
        s_open = null;
        s_order.Clear();
        foreach (var sheet in open ?? []) sheet.Close();
    }

    private static void Undo()
    {
        // The last sheet that still has a step.
        while (s_order.Count > 0)
        {
            var last = s_order[^1];
            s_order.RemoveAt(s_order.Count - 1);
            if (!last.CanUndo) continue;
            last.Undo();
            return;
        }
    }

    private static void Clear()
    {
        foreach (var sheet in s_open ?? []) sheet.Sketch.Clear();
    }

    private sealed class Sheet
    {
        private readonly Window _window = new();
        private readonly Grid _root = new();
        private readonly InkSurface _ink;
        private readonly DisplayInfo _display;
        private readonly nint _hwnd;
        private readonly Win32.SubclassProc _subclass;
        private Border? _bar;
        private bool _closed;

        public Sheet(AppHost host, DisplayInfo display, Pen pen)
        {
            _display = display;
            _ink = new InkSurface(Sketch, pen);
            _root.Children.Add(_ink);
            _root.RequestedTheme = host.Dock.IsDark ? ElementTheme.Dark : ElementTheme.Light;
            _window.Content = _root;
            _window.SystemBackdrop = new ClearBackdrop();
            _window.AppWindow.Title = "DockHub " + Strings.L("Draw on the screen");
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
            WindowStyles.MakeSeeThrough(_hwnd);
            WindowStyles.SetCorners(_hwnd, rounded: false);
            WindowStyles.HideBorder(_hwnd);
            int steps = 0;
            Sketch.Changed += () =>
            {
                // One drag of the eraser changes the sheet often, but is one step.
                if (Sketch.Steps == steps) return;
                steps = Sketch.Steps;
                s_order.Add(Sketch);
            };
            _root.KeyDown += (_, e) =>
            {
                if (e.Key == VirtualKey.Escape) ScreenDrawing.Close();
                else if (e.Key == VirtualKey.Z && ControlDown) ScreenDrawing.Undo();
                else return;
                e.Handled = true;
            };
            _window.Closed += (_, _) =>
            {
                _closed = true;
                _ink.Close();
                if (s_open is not null) ScreenDrawing.Close();
            };
        }

        public Sketch Sketch { get; } = new();

        public string Device => _display.Device;

        public void AddTools(AppHost host, Pen pen)
        {
            var kit = new Kit(host.Dock.Palette);
            var tools = new DrawTools(kit, pen, ScreenDrawing.Undo, ScreenDrawing.Clear, kit.IconButton(Glyphs.Close, Strings.L("Close (Esc)"), ScreenDrawing.Close, 28));
            var hint = kit.Text(Strings.L("Draw anywhere. Esc to finish."), TypeRamp.Caption, kit.Palette.TextDim);
            hint.HorizontalAlignment = HorizontalAlignment.Center;
            _bar = new Border
            {
                CornerRadius = new CornerRadius(Radius.Panel),
                Padding = new Thickness(Spacing.M, Spacing.S, Spacing.M, Spacing.S),
                Background = Brushes.Of(host.Dock.IsDark ? 0xF5202024 : 0xF5F6F6F8),
                BorderBrush = Brushes.Of(0x40808080),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Child = new StackPanel { Spacing = 2, Children = { tools.Element, hint } },
            };
            _root.Children.Add(_bar);
        }

        public void Show()
        {
            Cover();
            _window.AppWindow.Show(false);
            // A display with another scale suggests a size of its own: over it again.
            Cover();
            // Under a bar at the top, in this display's own scale.
            double scale = Win32.GetDpiForWindow(_hwnd) is var dpi and > 0 ? dpi / 96.0 : 1;
            if (_bar is not null) _bar.Margin = new Thickness(0, (_display.WorkArea.Top - _display.Bounds.Top) / scale + 18, 0, 0);
        }

        public void Focus()
        {
            _window.Activate();
            if (Win32.GetForegroundWindow() != _hwnd) WindowTracker.Activate(_hwnd);
        }

        public void Close()
        {
            if (!_closed) _window.Close();
        }

        private void Cover() => _window.AppWindow.MoveAndResize(new RectInt32(_display.Bounds.Left, _display.Bounds.Top, _display.Bounds.Width, _display.Bounds.Height));

        private nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint data)
        {
            switch (msg)
            {
                case Win32.WM_NCCALCSIZE when wParam != 0:
                    return 0;
                case Win32.WM_ERASEBKGND when WindowStyles.EraseTransparent(hwnd, wParam):
                    return 1;
                case Win32.WM_DWMCOMPOSITIONCHANGED:
                    WindowStyles.MakeSeeThrough(hwnd);
                    break;
            }
            return Win32.DefSubclassProc(hwnd, msg, wParam, lParam);
        }
    }
}
