using System.Diagnostics;
using System.Globalization;
using DockHub.Core.Diagnostics;
using DockHub.Core.Pets;
using DockHub.Core.Settings;
using DockHub.Dock;
using DockHub.Platform;
using DockHub.UI.Design;
using DockHub.UI.Glass;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics;

namespace DockHub.Pets;

/// <summary>
/// 1.x's walks of the pet widget: every few minutes the pet leaves its place, walks along the dock, rests on an icon and
/// comes back. Only on a dock along the bottom or top that is on screen, with full motion, and no full-screen app.
/// Nothing runs while there is no pet on the dock.
/// </summary>
internal sealed class PetWalks
{
    private const double Size = 44, Cell = Size / 16;

    private readonly AppHost _host;
    private readonly DispatcherQueueTimer _look;
    private readonly Random _random = new();
    private DateTime _next;
    private Walk? _walk;

    public PetWalks(AppHost host)
    {
        _host = host;
        _look = host.Ui.CreateTimer();
        _look.Interval = TimeSpan.FromSeconds(20);
        _look.Tick += (_, _) =>
        {
            if (DateTime.UtcNow < _next) return;
            _next = DateTime.UtcNow.AddMinutes(_random.Next(6, 15));
            Start();
        };
    }

    public bool Walking => _walk is not null;

    /// <summary>The items or a pet's settings changed.</summary>
    public void Sync()
    {
        if (Pet() is null)
        {
            _look.Stop();
            Stop();
        }
        else if (!_look.IsRunning)
        {
            _next = DateTime.UtcNow.AddMinutes(_random.Next(2, 6));
            _look.Start();
        }
        if (_walk is { } walk && Pet()?.Id != walk.Id) Stop();
    }

    /// <summary>Goes for a walk now, if it may.</summary>
    public bool Start()
    {
        var dock = _host.Dock;
        if (_walk is not null || Pet() is not { } pet || !MayWalk(dock) || WidgetPanelWindow.Current is not null) return false;
        if (dock.ScreenRectOf(pet.Id) is not { } tile || dock.PetGround() is not { } ground) return false;
        double scale = dock.DpiScale, size = Size * scale;
        bool bottom = dock.EdgeOf == DockEdge.Bottom;
        var icons = bottom ? ground.Icons.Select(r => ((double)r.X, (double)r.X + r.Width, r.Y + 2 * scale - size)).ToArray() : Array.Empty<(double, double, double)>();
        var plan = PetWalkPlan.Make(tile.X + tile.Width / 2.0 - size / 2, ground.Left, ground.Right - size,
            bottom ? ground.Top - size + 6 * scale : ground.Bottom + 2 * scale - (size - 11 * Cell * scale), size, scale, icons, _random);
        if (plan is null) return false;
        try
        {
            _walk = new Walk(this, pet, plan);
            dock.SetItemOpacity(pet.Id, 0.25);
            return true;
        }
        catch (Exception e)
        {
            Log.Error("pet walk", e);
            Stop();
            return false;
        }
    }

    public void Stop()
    {
        if (_walk is not { } walk) return;
        _walk = null;
        _host.Dock.SetItemOpacity(walk.Id, 1);
        walk.Close();
    }

    private DockItemNode? Pet() => _host.Shared.Items.FirstOrDefault(i => i.Kind == DockItemKind.Widget && i.Widget == "pet"
        && !(i.Settings?["walks"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue(out bool on) && !on)
        && _host.Dock.ScreenRectOf(i.Id) is not null);

    private static bool MayWalk(DockWindow dock) =>
        dock.EdgeOf is DockEdge.Bottom or DockEdge.Top && !dock.Hidden && !dock.FullscreenApp && dock.Motion == Core.Design.MotionLevel.Full;

    /// <summary>One walk: its little see-through window, moved once per frame.</summary>
    private sealed class Walk
    {
        private readonly PetWalks _owner;
        private readonly Window _window = new();
        private readonly Canvas _canvas = new() { Background = Brushes.Of(0x01000000) };
        private readonly nint _hwnd;
        private readonly Win32.SubclassProc _subclass;
        private readonly DispatcherQueueTimer _clock;
        private readonly Stopwatch _time = Stopwatch.StartNew();
        private readonly bool _dog;
        private readonly string _color;
        private (bool, bool, bool, bool)? _drawn;
        private bool _closed;

        public Walk(PetWalks owner, DockItemNode pet, PetWalkPlan plan)
        {
            _owner = owner;
            Id = pet.Id;
            _dog = Text("kind") == "dog";
            _color = Text("color") ?? "ginger";
            string? Text(string key) => pet.Settings?[key] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue(out string? s) ? s : null;

            _window.Content = _canvas;
            _window.SystemBackdrop = new ClearBackdrop();
            _window.AppWindow.Title = "DockHub pet";
            _hwnd = Win32Interop.GetWindowFromWindowId(_window.AppWindow.Id);
            var presenter = OverlappedPresenter.Create();
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.SetBorderAndTitleBar(false, false);
            _window.AppWindow.SetPresenter(presenter);
            _window.AppWindow.HideFromSwitchers();
            // Never takes the focus.
            WindowStyles.MakeToolWindow(_hwnd);
            _subclass = WndProc;
            Win32.SetWindowSubclass(_hwnd, _subclass, 1, 0);
            WindowStyles.MakeFrameless(_hwnd);
            WindowStyles.MakeSeeThrough(_hwnd);
            WindowStyles.SetCorners(_hwnd, rounded: false);
            WindowStyles.HideBorder(_hwnd);
            _canvas.Tapped += (_, _) => _owner._host.PressWidget(Id, "pet");
            _window.Closed += (_, _) =>
            {
                _closed = true;
                _clock?.Stop();
                if (ReferenceEquals(_owner._walk, this)) _owner.Stop();
            };

            Show(plan.At(0));
            _window.AppWindow.Show(false);
            _clock = owner._host.Ui.CreateTimer();
            _clock.Interval = TimeSpan.FromMilliseconds(16);
            _clock.Tick += (_, _) =>
            {
                var pose = plan.At(_time.Elapsed.TotalSeconds);
                if (pose.Done || !MayWalk(_owner._host.Dock)) _owner.Stop();
                else Show(pose);
            };
            _clock.Start();
        }

        public string Id { get; }

        public void Close()
        {
            _clock.Stop();
            if (!_closed) _window.Close();
        }

        private void Show(PetWalkPlan.Pose pose)
        {
            int size = (int)Math.Round(Size * _owner._host.Dock.DpiScale);
            _window.AppWindow.MoveAndResize(new RectInt32((int)Math.Round(pose.X), (int)Math.Round(pose.Y), size, size));
            bool blink = _time.Elapsed.TotalSeconds % 4 > 3.85;
            var look = (pose.Step, pose.Sit, pose.Left, blink);
            if (_drawn == look) return;
            _drawn = look;
            var (rows, palette) = PetArt.Sprite(_dog, _color, pose.Sit, blink, pose.Step, pose.Left);
            _canvas.Children.Clear();
            // It stands on the window's lower edge.
            double top = Size - rows.Length * Cell;
            for (int y = 0; y < rows.Length; y++)
                for (int x = 0; x < rows[y].Length;)
                {
                    char c = rows[y][x];
                    int end = x + 1;
                    while (end < rows[y].Length && rows[y][end] == c) end++;
                    if (palette.TryGetValue(c, out string? hex))
                    {
                        var cell = new Rectangle { Width = (end - x) * Cell + 0.3, Height = Cell + 0.3, Fill = Brushes.Of(0xFF000000 | uint.Parse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture)) };
                        Canvas.SetLeft(cell, x * Cell);
                        Canvas.SetTop(cell, top + y * Cell);
                        _canvas.Children.Add(cell);
                    }
                    x = end;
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
