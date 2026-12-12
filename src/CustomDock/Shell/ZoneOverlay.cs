using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using CustomDock.Core;
using CustomDock.Native;
using static CustomDock.Native.NativeMethods;

namespace CustomDock.Shell;

/// <summary>
/// The drag zones over a display's work area while a window is dragged with Shift held: every zone a soft panel in
/// the accent color, the one under the pointer brighter. Click-through and never activated.
/// </summary>
internal sealed class ZoneOverlay : Window
{
    private Box _work;
    private IReadOnlyList<Box> _zones = Array.Empty<Box>();
    private int _hot = -1;
    private IntPtr _hwnd;

    public ZoneOverlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Left = -32000;
        Top = -32000;
        Width = 10;
        Height = 10;
        Title = "DockHub zones";
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            WindowEffects.MakeToolWindow(_hwnd, noActivate: true, clickThrough: true);
        };
        // A display with another DPI makes WPF resize the window; put it back on the work area.
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(PlaceOnWork);
    }

    /// <summary>The zone the window goes to if dropped now, if any.</summary>
    public Box? Chosen => IsVisible && _hot >= 0 && _hot < _zones.Count ? _zones[_hot] : null;

    public void ShowZones(Box work, IReadOnlyList<Box> zones, int hot)
    {
        bool moved = work != _work;
        bool changed = moved || hot != _hot || !ReferenceEquals(zones, _zones) && !zones.SequenceEqual(_zones);
        _work = work;
        _zones = zones;
        _hot = hot;
        if (!IsVisible) Show();
        if (moved || !IsVisible) PlaceOnWork();
        if (changed) InvalidateVisual();
    }

    public void HideZones()
    {
        _hot = -1;
        if (IsVisible) Hide();
    }

    private void PlaceOnWork()
    {
        if (_hwnd == IntPtr.Zero || _work.IsEmpty) return;
        SetWindowPos(_hwnd, new IntPtr(-1) /* HWND_TOPMOST */, _work.X, _work.Y, _work.Width, _work.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (_zones.Count == 0 || PresentationSource.FromVisual(this)?.CompositionTarget is not { } target) return;
        var toDip = target.TransformFromDevice;
        var accent = (TryFindResource("AccentBrush") as SolidColorBrush)?.Color ?? Color.FromRgb(0x60, 0xCD, 0xFF);
        bool dark = ThemeManager.IsDark;

        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(dark ? (byte)0x30 : (byte)0x18, 0, 0, 0)), null,
            new Rect(toDip.Transform(new Point(0, 0)), toDip.Transform(new Point(_work.Width, _work.Height))));

        for (int i = 0; i < _zones.Count; i++)
        {
            var zone = _zones[i];
            var rect = new Rect(toDip.Transform(new Point(zone.X - _work.X, zone.Y - _work.Y)),
                toDip.Transform(new Point(zone.Right - _work.X, zone.Bottom - _work.Y)));
            rect.Inflate(-8, -8);
            if (rect.Width <= 0 || rect.Height <= 0) continue;
            bool hot = i == _hot;
            var fill = new SolidColorBrush(Color.FromArgb(hot ? (byte)0x70 : (byte)0x26, accent.R, accent.G, accent.B));
            var edge = new Pen(new SolidColorBrush(Color.FromArgb(hot ? (byte)0xE6 : (byte)0x80, accent.R, accent.G, accent.B)), hot ? 2.5 : 1.5);
            dc.DrawRoundedRectangle(fill, edge, rect, 14, 14);
        }
    }
}
