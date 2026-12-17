using System.Diagnostics;
using System.Numerics;
using System.Text.Json.Nodes;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace DockHub.Spike;

/// <summary>
/// The dock's items and their motion. Magnification, sliding and fading are worked out once per frame while something
/// moves (springs toward a target) and written to composition properties (Translation, Scale, Opacity): no layout
/// pass, nothing runs when nothing moves. The bounce is a pure composition animation and keeps going even when the
/// UI thread is blocked.
/// </summary>
internal sealed partial class DockWindow
{
    private static readonly string System32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
    private static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    private static readonly string[] StartApps =
    [
        Path.Combine(WindowsDir, "explorer.exe"),
        Path.Combine(System32, "notepad.exe"),
        Path.Combine(System32, "cmd.exe"),
        Path.Combine(System32, "taskmgr.exe"),
        Path.Combine(System32, "control.exe"),
        Path.Combine(System32, "charmap.exe"),
    ];

    private static readonly string[] MoreApps =
    [
        Path.Combine(System32, "calc.exe"),
        Path.Combine(System32, "mspaint.exe"),
        Path.Combine(System32, "osk.exe"),
        Path.Combine(System32, "magnify.exe"),
        Path.Combine(System32, "msinfo32.exe"),
        Path.Combine(System32, "resmon.exe"),
    ];

    private readonly List<DockItem> _items = [];
    private readonly List<DockItem> _leaving = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private int _nextApp;
    private double _factor, _factorTarget, _pointerX;
    private double _barWidth = double.NaN, _extra;
    private bool _grown, _animating;
    private double _lastFrameAt;

    public FrameStats Frames { get; } = new();

    private double TargetBarWidth
    {
        get
        {
            double width = 2 * Pad;
            for (int i = 0; i < _items.Count; i++) width += _items[i].Width + (i > 0 ? Gap : 0);
            return width;
        }
    }

    private double DisplayedBarWidth => (double.IsNaN(_barWidth) ? TargetBarWidth : _barWidth) + _extra;

    // ---------------------------------------------------------------- Items

    private void LoadItems()
    {
        foreach (string path in StartApps) AddApp(path);
        _items.Add(Create("separator", DockItemKind.Separator, 13, 36, null, Separator()));
        _items.Add(Create("clock", DockItemKind.Widget, 92, BarHeight - 12, null, Placeholder()));
        _items.Add(Create("cpu", DockItemKind.Widget, 76, BarHeight - 12, null, Placeholder()));
        Relayout(snap: true);
    }

    private void AddApp(string path)
    {
        var image = new Image { Width = IconSize, Height = IconSize, Stretch = Stretch.Uniform };
        _ = LoadIconAsync(image, path);
        var item = Create(Path.GetFileNameWithoutExtension(path) + "-" + _items.Count, DockItemKind.App, IconSize, IconSize, path, image);
        int separator = _items.FindIndex(i => i.Kind == DockItemKind.Separator);
        _items.Insert(separator < 0 ? _items.Count : separator, item);
    }

    public void AddNextApp()
    {
        AddApp(MoreApps[_nextApp++ % MoreApps.Length]);
        Relayout(snap: false);
    }

    public void RemoveLastApp()
    {
        int index = _items.FindLastIndex(i => i.Kind == DockItemKind.App);
        if (index < 0 || _items.Count(i => i.Kind == DockItemKind.App) <= 1) return;
        var item = _items[index];
        _items.RemoveAt(index);
        item.TargetOpacity = 0;
        _leaving.Add(item);
        Relayout(snap: false);
    }

    private DockItem Create(string id, DockItemKind kind, double width, double height, string? path, UIElement content)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(content, true);
        var inner = new Grid { Width = width, Height = height };
        inner.Children.Add(content);
        var container = new Grid { Width = width, Height = height, IsHitTestVisible = false, Opacity = 0 };
        container.Children.Add(inner);
        _stage.Children.Insert(_stage.Children.IndexOf(_hitArea), container);
        return new DockItem { Id = id, Kind = kind, Width = width, Height = height, Container = container, Inner = inner, Path = path };
    }

    private static UIElement Separator() => new Border
    {
        Width = 1,
        Height = 32,
        Background = new SolidColorBrush(Theme.Track),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static UIElement Placeholder() => new TextBlock
    {
        Text = "…",
        FontSize = 17,
        Foreground = new SolidColorBrush(Theme.TextDim),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static async Task LoadIconAsync(Image image, string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var thumbnail = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 96, ThumbnailOptions.ResizeThumbnail);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(thumbnail);
            image.Source = bitmap;
        }
        catch (Exception e)
        {
            Log.Write($"icon {Path.GetFileName(path)}: {e.GetType().Name}");
        }
    }

    /// <summary>Works out where every item goes; with snap, they go there at once (first layout).</summary>
    private void Relayout(bool snap)
    {
        double x = StageWidth / 2 - TargetBarWidth / 2 + Pad;
        foreach (var item in _items)
        {
            item.TargetX = x;
            x += item.Width + Gap;
            if (snap || double.IsNaN(item.X))
            {
                item.X = item.TargetX;
                if (snap) item.Opacity = item.TargetOpacity;
            }
        }
        if (snap || double.IsNaN(_barWidth)) _barWidth = TargetBarWidth;
        PlaceWindow();
        if (snap) ApplyFrame();
        else Animate();
    }

    // ---------------------------------------------------------------- Widgets

    private void OnWidgetUpdated(string id, double width, JsonNode tree)
    {
        var item = _items.Find(i => i.Id == id);
        if (item is null) return;
        item.Inner.Opacity = 1;
        if (item.Inner.Children.Count == 1 && WidgetRenderer.TryUpdate(item.Inner.Children[0], tree))
        {
            WidgetPatches++;
        }
        else
        {
            var element = WidgetRenderer.Render(tree);
            ElementCompositionPreview.SetIsTranslationEnabled(element, true);
            item.Inner.Children.Clear();
            item.Inner.Children.Add(element);
            WidgetRebuilds++;
        }
        if (Math.Abs(item.Width - width) > 0.5)
        {
            item.Width = width;
            item.Container.Width = width;
            item.Inner.Width = width;
            Relayout(snap: false);
        }
    }

    /// <summary>Widget updates done in place, and ones that needed new elements.</summary>
    public int WidgetPatches { get; private set; }
    public int WidgetRebuilds { get; private set; }

    private void OnWidgetStateChanged(string state)
    {
        foreach (var item in _items.Where(i => i.Kind == DockItemKind.Widget)) item.Inner.Opacity = state == "running" ? 1 : 0.4;
    }

    // ---------------------------------------------------------------- Pointer

    private void HookPointer()
    {
        _hitArea.PointerMoved += (_, e) => Hover(e.GetCurrentPoint(_stage).Position.X);
        _hitArea.PointerExited += (_, _) => EndHover();
        _hitArea.Tapped += (_, e) =>
        {
            if (ItemAt(e.GetPosition(_stage).X) is { } item) Launch(item);
        };
        _hitArea.RightTapped += (_, e) => ShowMenu(e.GetPosition(_hitArea));
    }

    private void Hover(double x)
    {
        _pointerX = x;
        _factorTarget = 1;
        if (!_grown && Headroom > 0)
        {
            _grown = true; // room above the bar for the magnified icons, only while the pointer is on the dock
            PlaceWindow();
        }
        if (_animating) return;
        ApplyFrame();
        Animate();
    }

    public void SimulateHover(int appIndex)
    {
        var apps = _items.Where(i => i.Kind == DockItemKind.App).ToList();
        if (apps.Count == 0) return;
        var app = apps[Math.Clamp(appIndex, 0, apps.Count - 1)];
        Hover(app.X + app.Width / 2);
    }

    public void EndHover()
    {
        _factorTarget = 0;
        Animate();
    }

    private DockItem? ItemAt(double x)
    {
        foreach (var item in _items)
        {
            double left = item.X + item.Offset - (item.Scale - 1) * item.Width / 2;
            if (x >= left && x <= left + item.Width * item.Scale) return item;
        }
        return null;
    }

    private void Launch(DockItem item)
    {
        switch (item.Kind)
        {
            case DockItemKind.App when item.Path is not null:
                try { Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true }); }
                catch (Exception e) { Log.Write($"launch {Path.GetFileName(item.Path)}: {e.Message}"); }
                Bounce(item, 1);
                break;
            case DockItemKind.Widget:
                Widgets.Tap(item.Id);
                Bounce(item, 1);
                break;
        }
    }

    /// <summary>A hop, done by the compositor alone: it runs on even if the UI thread is busy.</summary>
    private static void Bounce(DockItem item, int times)
    {
        if (item.Inner.Children.FirstOrDefault() is not UIElement content) return;
        var visual = ElementCompositionPreview.GetElementVisual(content);
        var c = visual.Compositor;
        var up = c.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.8f), new Vector2(0.4f, 1f));
        var down = c.CreateCubicBezierEasingFunction(new Vector2(0.6f, 0f), new Vector2(0.8f, 0.2f));
        var hop = c.CreateVector3KeyFrameAnimation();
        hop.InsertKeyFrame(0.35f, new Vector3(0, -20, 0), up);
        hop.InsertKeyFrame(0.7f, Vector3.Zero, down);
        hop.InsertKeyFrame(0.85f, new Vector3(0, -6, 0), up);
        hop.InsertKeyFrame(1f, Vector3.Zero, down);
        hop.Duration = TimeSpan.FromMilliseconds(650);
        hop.IterationBehavior = AnimationIterationBehavior.Count;
        hop.IterationCount = times;
        visual.StartAnimation("Translation", hop);
    }

    /// <summary>Test: every icon hops four times, then the UI thread sleeps for two seconds. The hops should not stop.</summary>
    public void BounceWhileBlocked()
    {
        foreach (var item in _items.Where(i => i.Kind == DockItemKind.App)) Bounce(item, 4);
        var timer = _ui.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(300);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            Log.Write("UI thread blocked for 2 s");
            Thread.Sleep(2000);
        };
        timer.Start();
    }

    // ---------------------------------------------------------------- Motion

    private void Animate()
    {
        if (_animating) return;
        _animating = true;
        _lastFrameAt = _clock.Elapsed.TotalSeconds;
        Frames.Begin();
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, object e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        Frames.Add((now - _lastFrameAt) * 1000);
        double dt = Math.Clamp(now - _lastFrameAt, 0, 0.05);
        _lastFrameAt = now;
        bool moving = Step(dt);
        ApplyFrame();
        if (moving) return;
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnFrame;
        _animating = false;
        Frames.End();
        if (_factor == 0 && _grown) _grown = false;
        PlaceWindow(); // back to the smaller size once everything is still
    }

    private static double Approach(double value, double target, double rate, double dt) => target + (value - target) * Math.Exp(-rate * dt);

    /// <summary>One frame of every spring; false when all of them are at rest.</summary>
    private bool Step(double dt)
    {
        bool moving = false;
        bool Settle(ref double value, double target, double rate, double epsilon)
        {
            value = Approach(value, target, rate, dt);
            if (Math.Abs(value - target) < epsilon) { value = target; return false; }
            return true;
        }

        moving |= Settle(ref _factor, _factorTarget, 16, 0.002);
        moving |= Settle(ref _barWidth, TargetBarWidth, 14, 0.1);
        foreach (var item in _items)
        {
            moving |= Settle(ref item.X, item.TargetX, 14, 0.1);
            moving |= Settle(ref item.Opacity, item.TargetOpacity, 12, 0.01);
        }
        for (int i = _leaving.Count - 1; i >= 0; i--)
        {
            var item = _leaving[i];
            if (Settle(ref item.Opacity, 0, 14, 0.01)) { moving = true; continue; }
            _stage.Children.Remove(item.Container);
            _leaving.RemoveAt(i);
        }
        return moving;
    }

    /// <summary>Writes the current state to the visuals: magnification (cosine falloff, neighbours pushed aside), places, opacity, the bar.</summary>
    private void ApplyFrame()
    {
        double top = BarBottomInStage - BarHeight;
        double grow = MaxScale - 1, reach = IconSize * 2.6;
        double extra = 0;
        foreach (var item in _items)
        {
            item.Scale = 1;
            if (item.Magnifies && _factor > 0)
            {
                double d = Math.Abs(_pointerX - (item.X + item.Width / 2)) / reach;
                if (d < 1) item.Scale = 1 + grow * _factor * (Math.Cos(Math.PI * d) + 1) / 2;
            }
            extra += (item.Scale - 1) * item.Width;
        }

        double before = 0;
        foreach (var item in _items)
        {
            double own = (item.Scale - 1) * item.Width;
            item.Offset = (before - (extra - before - own)) / 2;
            before += own;
            Place(item, top);
        }
        foreach (var item in _leaving)
        {
            item.Scale = 1;
            item.Offset = 0;
            Place(item, top);
        }

        _extra = extra;
        PlaceBar(DisplayedBarWidth);
    }

    private static void Place(DockItem item, double barTop)
    {
        item.Container.Translation = new Vector3((float)(item.X + item.Offset), (float)(barTop + (BarHeight - item.Height) / 2), 0);
        item.Container.Opacity = item.Opacity;
        item.Inner.CenterPoint = new Vector3((float)(item.Width / 2), (float)item.Height, 0);
        item.Inner.Scale = new Vector3((float)item.Scale, (float)item.Scale, 1);
    }
}

/// <summary>Frame intervals while the dock animates: how smooth it is.</summary>
internal sealed class FrameStats
{
    private bool _skipNext;

    public int Count { get; private set; }
    public double TotalMs { get; private set; }
    public double WorstMs { get; private set; }
    public int Slow { get; private set; }

    public double AverageMs => Count == 0 ? 0 : TotalMs / Count;

    public void Begin() => _skipNext = true;

    public void End() { }

    public void Add(double ms)
    {
        if (_skipNext) { _skipNext = false; return; } // the first interval includes the time before the animation began
        Count++;
        TotalMs += ms;
        WorstMs = Math.Max(WorstMs, ms);
        if (ms > 25) Slow++;
    }
}
