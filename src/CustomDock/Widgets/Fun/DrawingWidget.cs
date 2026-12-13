using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Dock;
using CustomDock.Native;

namespace CustomDock.Widgets;

public sealed class DrawingData
{
    /// <summary>The strokes as Ink Serialized Format, base64.</summary>
    public string? Ink { get; set; }
}

/// <summary>Undo for one or more ink canvases (one per screen when drawing on the screen): every added and erased stroke, in order.</summary>
internal sealed class InkHistory
{
    private readonly Stack<(InkCanvas Ink, StrokeCollection Added, StrokeCollection Removed)> _steps = new();
    private readonly InkCanvas[] _inks;
    private readonly Dictionary<InkCanvas, (StrokeCollection Strokes, StrokeCollectionChangedEventHandler Handler)> _watched = new();
    private bool _undoing;

    public InkHistory(params InkCanvas[] inks)
    {
        _inks = inks;
        foreach (var ink in inks) Watch(ink);
    }

    public event Action? Changed;

    public IReadOnlyList<InkCanvas> Inks => _inks;

    public bool CanUndo => _steps.Count > 0;

    public bool HasStrokes => _inks.Any(i => i.Strokes.Count > 0);

    /// <summary>Call after replacing a canvas' strokes.</summary>
    public void Reset()
    {
        _steps.Clear();
        foreach (var ink in _inks) Watch(ink);
        Changed?.Invoke();
    }

    private void Watch(InkCanvas ink)
    {
        if (_watched.TryGetValue(ink, out var old)) old.Strokes.StrokesChanged -= old.Handler;
        StrokeCollectionChangedEventHandler handler = (_, e) =>
        {
            if (!_undoing) _steps.Push((ink, new StrokeCollection(e.Added), new StrokeCollection(e.Removed)));
            Changed?.Invoke();
        };
        ink.Strokes.StrokesChanged += handler;
        _watched[ink] = (ink.Strokes, handler);
    }

    public void Undo()
    {
        if (_steps.Count == 0) return;
        var (ink, added, removed) = _steps.Pop();
        _undoing = true;
        try
        {
            foreach (var stroke in added) ink.Strokes.Remove(stroke);
            ink.Strokes.Add(removed);
        }
        finally
        {
            _undoing = false;
        }
        Changed?.Invoke();
    }

    public void Clear()
    {
        foreach (var ink in _inks)
            if (ink.Strokes.Count > 0) ink.Strokes.Clear();
    }
}

internal static class DrawTools
{
    public static readonly Color[] Colors =
    {
        Color.FromRgb(0x1F, 0x1F, 0x24), Color.FromRgb(0xF2, 0xF2, 0xF2), Color.FromRgb(0xE5, 0x48, 0x4D), Color.FromRgb(0xF5, 0xA5, 0x24),
        Color.FromRgb(0xF7, 0xD3, 0x3C), Color.FromRgb(0x3D, 0xB8, 0x6B), Color.FromRgb(0x3B, 0x82, 0xF6), Color.FromRgb(0xA8, 0x5C, 0xF0),
    };

    private static readonly double[] Sizes = { 2.5, 5, 10 };

    public static void Pen(IEnumerable<InkCanvas> inks, Color color, double size, bool highlighter)
    {
        foreach (var ink in inks)
        {
            ink.EditingMode = InkCanvasEditingMode.Ink;
            ink.DefaultDrawingAttributes = new DrawingAttributes
            {
                Color = highlighter ? Color.FromArgb(0x80, color.R, color.G, color.B) : color,
                Width = highlighter ? size * 3 : size,
                Height = highlighter ? size * 3 : size,
                IsHighlighter = highlighter,
                FitToCurve = true,
                StylusTip = highlighter ? StylusTip.Rectangle : StylusTip.Ellipse,
            };
        }
    }

    /// <summary>Builds the toolbar for every canvas of <paramref name="history"/>; <paramref name="extra"/> buttons go at the end.</summary>
    public static Panel Toolbar(InkHistory history, Color start, params FrameworkElement[] extra)
    {
        var ink = history.Inks;
        var color = start;
        double size = Sizes[1];
        bool highlighter = false;
        var bar = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        string group = "ink-" + Guid.NewGuid().ToString("N");
        var swatches = new List<RadioButton>();
        foreach (var c in Colors)
        {
            var swatch = new RadioButton
            {
                GroupName = group + "c",
                IsChecked = c == start,
                Margin = new Thickness(0, 2, 5, 2),
                Cursor = Cursors.Hand,
                ToolTip = L.T("Color"),
                Template = SwatchTemplate(),
                Background = new SolidColorBrush(c),
            };
            swatch.Checked += (_, _) =>
            {
                color = c;
                Pen(ink, color, size, highlighter);
            };
            swatches.Add(swatch);
            bar.Children.Add(swatch);
        }
        bar.Children.Add(Separator());

        var sizeButton = WidgetUi.IconButton("", L.T("Pen size"), 28, 12);
        sizeButton.Click += (_, _) =>
        {
            int index = (Array.IndexOf(Sizes, size) + 1) % Sizes.Length;
            size = Sizes[index];
            sizeButton.FontSize = 10 + index * 3;
            Pen(ink, color, size, highlighter);
        };
        bar.Children.Add(sizeButton);

        var marker = WidgetUi.IconButton("\uE7E6", L.T("Highlighter"), 28, 13);
        var eraser = WidgetUi.IconButton("\uE75C", L.T("Eraser"), 28, 13);
        bool erasing = false;
        void Mark()
        {
            foreach (var (button, on) in new[] { (marker, highlighter && !erasing), (eraser, erasing) })
            {
                if (on) button.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
                else button.ClearValue(Control.ForegroundProperty);
            }
        }
        marker.Click += (_, _) =>
        {
            highlighter = erasing || !highlighter;
            erasing = false;
            Pen(ink, color, size, highlighter);
            Mark();
        };
        eraser.Click += (_, _) =>
        {
            erasing = !erasing;
            if (erasing)
            {
                foreach (var canvas in ink)
                {
                    canvas.EditingMode = InkCanvasEditingMode.EraseByPoint;
                    canvas.EraserShape = new EllipseStylusShape(14, 14);
                }
            }
            else
            {
                Pen(ink, color, size, highlighter);
            }
            Mark();
        };
        foreach (var swatch in swatches)
            swatch.Click += (_, _) =>
            {
                erasing = false;
                Pen(ink, color, size, highlighter);
                Mark();
            };
        bar.Children.Add(marker);
        bar.Children.Add(eraser);

        var undo = WidgetUi.IconButton("", L.T("Undo (Ctrl+Z)"), 28, 13);
        undo.Click += (_, _) => history.Undo();
        var clear = WidgetUi.IconButton("", L.T("Clear"), 28, 13);
        clear.Click += (_, _) => history.Clear();
        void Update()
        {
            undo.IsEnabled = history.CanUndo;
            clear.IsEnabled = history.HasStrokes;
        }
        history.Changed += Update;
        Update();
        bar.Children.Add(undo);
        bar.Children.Add(clear);
        if (extra.Length > 0) bar.Children.Add(Separator());
        foreach (var element in extra) bar.Children.Add(element);
        Pen(ink, color, size, highlighter);
        return bar;
    }

    private static Border Separator()
    {
        var line = new Border { Width = 1, Height = 18, Margin = new Thickness(4, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        line.SetResourceReference(Border.BackgroundProperty, "SubtleFillBrush");
        return line;
    }

    private static ControlTemplate? s_swatch;

    /// <summary>A round color dot with a ring when chosen.</summary>
    private static ControlTemplate SwatchTemplate()
    {
        if (s_swatch is not null) return s_swatch;
        var template = new ControlTemplate(typeof(RadioButton));
        var ring = new FrameworkElementFactory(typeof(Border), "Ring");
        ring.SetValue(FrameworkElement.WidthProperty, 22.0);
        ring.SetValue(FrameworkElement.HeightProperty, 22.0);
        ring.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
        ring.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        ring.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
        ring.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var dot = new FrameworkElementFactory(typeof(Border));
        dot.SetValue(FrameworkElement.WidthProperty, 14.0);
        dot.SetValue(FrameworkElement.HeightProperty, 14.0);
        dot.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        dot.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        dot.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(0x40, 0x80, 0x80, 0x80)));
        dot.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        ring.AppendChild(dot);
        template.VisualTree = ring;
        var chosen = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
        chosen.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("AccentBrush"), "Ring"));
        template.Triggers.Add(chosen);
        template.Seal();
        return s_swatch = template;
    }

    /// <summary>The strokes as a PNG-ready image on a solid background.</summary>
    public static BitmapSource Render(StrokeCollection strokes, double width, double height, Color background)
    {
        var dpi = 2.0;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(background), null, new Rect(0, 0, width, height));
            strokes.Draw(dc);
        }
        var bitmap = new RenderTargetBitmap((int)(width * dpi), (int)(height * dpi), 96 * dpi, 96 * dpi, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    public static void Copy(BitmapSource image)
    {
        try
        {
            Clipboard.SetImage(image);
        }
        catch (Exception ex)
        {
            Log.Warn($"Copy drawing failed: {ex.Message}");
        }
    }

    public static void Save(BitmapSource image, string name)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = name + ".png",
            DefaultExt = ".png",
            Filter = L.T("PNG image") + " (*.png)|*.png",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            using var file = File.Create(dialog.FileName);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            encoder.Save(file);
        }
        catch (Exception ex)
        {
            Log.Warn($"Save drawing failed: {ex.Message}");
            ConfirmDialog.Show(L.T("The drawing couldn't be saved"), ex.Message, "", null, new DialogButton("ok", L.T("OK"), IsCancel: true));
        }
    }

    public static string? Serialize(StrokeCollection strokes)
    {
        if (strokes.Count == 0) return null;
        using var stream = new MemoryStream();
        strokes.Save(stream, compress: true);
        return Convert.ToBase64String(stream.ToArray());
    }

    public static StrokeCollection Deserialize(string? data)
    {
        if (string.IsNullOrEmpty(data)) return new StrokeCollection();
        try
        {
            using var stream = new MemoryStream(Convert.FromBase64String(data));
            return new StrokeCollection(stream);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IOException)
        {
            Log.Warn($"Drawing could not be read: {ex.Message}");
            return new StrokeCollection();
        }
    }
}

/// <summary>
/// Draw over everything: a see-through window on each screen, at that screen's own scale, with the pen tools at the
/// top of the screen the pointer is on. One window per screen rather than one across all of them keeps the memory of
/// three 4K screens in check and the ink under the pen on screens with different scales. Esc (or the close button)
/// ends it; nothing is kept.
/// </summary>
public sealed class ScreenDrawWindow : Window
{
    private static List<ScreenDrawWindow>? s_open;
    private readonly MonitorInfo _monitor;
    private bool _closed;
    private readonly InkCanvas _ink = new() { Background = new SolidColorBrush(Color.FromArgb(0x01, 0, 0, 0)), UseCustomCursor = false };

    public static void Toggle()
    {
        if (s_open is not null)
        {
            CloseAll();
            return;
        }
        var monitors = MonitorHelper.GetAll();
        if (monitors.Count == 0) return;
        NativeMethods.GetCursorPos(out var cursor);
        var pointerScreen = monitors.FirstOrDefault(m => cursor.X >= m.Bounds.Left && cursor.X < m.Bounds.Right && cursor.Y >= m.Bounds.Top && cursor.Y < m.Bounds.Bottom)
                            ?? monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
        var windows = monitors.Select(m => new ScreenDrawWindow(m)).ToList();
        var history = new InkHistory(windows.Select(w => w._ink).ToArray());
        s_open = windows;
        foreach (var window in windows)
        {
            window.Closed += (_, _) => CloseAll();
            window.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    CloseAll();
                }
                else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    e.Handled = true;
                    history.Undo();
                }
            };
        }
        var owner = windows.First(w => w._monitor == pointerScreen);
        owner.AddToolbar(history);
        foreach (var window in windows) window.Show();
        owner.Activate();
        Log.Info($"Screen drawing started on {windows.Count} screen(s)");
    }

    private static void CloseAll()
    {
        var windows = s_open;
        s_open = null;
        if (windows is null) return;
        foreach (var window in windows)
            if (!window._closed) window.Close();
    }

    private ScreenDrawWindow(MonitorInfo monitor)
    {
        _monitor = monitor;
        Closed += (_, _) => _closed = true;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        // Placed in pixels once the window exists (below); this only keeps it off screen until then.
        Left = -32000;
        Top = -32000;
        Width = 100;
        Height = 100;
        Title = L.T("Draw on the screen");
        Content = new Canvas { Children = { _ink } };
        SizeChanged += (_, _) =>
        {
            _ink.Width = ActualWidth;
            _ink.Height = ActualHeight;
        };
        SourceInitialized += (_, _) =>
        {
            WindowEffects.MakeToolWindow(new WindowInteropHelper(this).Handle);
            Cover();
        };
        // Moving onto a screen with another scale makes Windows suggest a rescaled size; cover the screen again after it.
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Cover, DispatcherPriority.Background);
        Loaded += (_, _) => Cover();
    }

    /// <summary>Covers this window's screen exactly, in pixels.</summary>
    private void Cover()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || _closed) return;
        var b = _monitor.Bounds;
        NativeMethods.SetWindowPos(handle, IntPtr.Zero, b.Left, b.Top, b.Width, b.Height, NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    private void AddToolbar(InkHistory history)
    {
        var close = WidgetUi.IconButton("", L.T("Close (Esc)"), 28, 12);
        close.Click += (_, _) => CloseAll();
        var tools = DrawTools.Toolbar(history, DrawTools.Colors[2], close);
        var hint = WidgetUi.Text("CaptionText", L.T("Draw anywhere. Esc to finish."));
        hint.Margin = new Thickness(4, 4, 0, 0);
        hint.HorizontalAlignment = HorizontalAlignment.Center;
        var bar = new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 6, 8, 6),
            Child = new StackPanel { Children = { tools, hint } },
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Opacity = 0.3 },
        };
        bar.SetResourceReference(Border.BackgroundProperty, "DockSolidBrush");
        ((Canvas)Content).Children.Add(bar);

        // The top middle of this screen's work area (above the taskbar or dock), in this screen's own scale.
        void Place()
        {
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var work = _monitor.WorkArea;
            var bounds = _monitor.Bounds;
            Canvas.SetLeft(bar, Math.Max(0, ((work.Left - bounds.Left) + work.Width / 2.0) / scale - bar.ActualWidth / 2));
            Canvas.SetTop(bar, (work.Top - bounds.Top) / scale + 18);
        }
        bar.SizeChanged += (_, _) => Place();
        DpiChanged += (_, _) => Place();
    }
}

/// <summary>A small drawing board on the dock: pen, colors, highlighter, eraser, undo, copy or save as PNG, and drawing on the whole screen.</summary>
public sealed class DrawingWidget : WidgetBase
{
    public const string Icon = "M4,20 L4.8,16.2 L15.5,5.5 L18.5,8.5 L7.8,19.2 Z M13.5,7.5 L16.5,10.5 M15.5,5.5 L17,4 A1.4,1.4 0 0 1 19,4 L20,5 A1.4,1.4 0 0 1 20,7 L18.5,8.5";

    private const double BoardWidth = 396, BoardHeight = 250;
    private readonly InkCanvas _ink = new() { Width = BoardWidth, Height = BoardHeight, ClipToBounds = true };
    private readonly InkHistory _history;
    private readonly Popup _popup;
    private readonly StackPanel _panel;
    private readonly Border _thumb;
    private readonly InkPresenter _thumbInk = new();
    private readonly StackPanel _thumbLayout;
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private DrawingData _data = new();
    private bool _built;
    private Border? _paper;
    private Border? _largePaper;

    public DrawingWidget()
    {
        Background = Brushes.Transparent;
        _history = new InkHistory(_ink);
        _history.Changed += () =>
        {
            _save.Stop();
            _save.Start();
            UpdateThumb();
        };
        _save.Tick += (_, _) =>
        {
            _save.Stop();
            Save();
        };
        _thumb = new Border
        {
            Width = 44,
            Height = 32,
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Child = new Viewbox { Stretch = Stretch.Uniform, Child = new Grid { Width = BoardWidth, Height = BoardHeight, Children = { _thumbInk } } },
        };
        _thumb.SetResourceReference(Border.BackgroundProperty, "SubtleFillBrush");
        _thumbLayout = new StackPanel { Name = "Layout_thumb", VerticalAlignment = VerticalAlignment.Center, Children = { _thumb } };
        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Wide, L.T("Drawing board"), null);
        _popup.Closed += (_, _) => Save();
        // The dock never takes the keyboard by itself (it doesn't activate), so Ctrl+Z would go to the app in front.
        _panel.Focusable = true;
        _panel.FocusVisualStyle = null;
        _popup.Opened += (_, _) =>
        {
            if (IsPreview) return;
            Host.ActivateForInput();
            Dispatcher.BeginInvoke(() => Keyboard.Focus(_panel), DispatcherPriority.Input);
        };
        Content = new Grid { Background = Brushes.Transparent, Children = { _thumbLayout, _popup } };
        Cursor = Cursors.Hand;
        MouseLeftButtonUp += (_, e) =>
        {
            if (DockDragHelper.JustDragged) return;
            e.Handled = true;
            BuildPanel();
            PutInk(_paper!);
            OpenPopup(_popup);
        };
    }

    protected override void OnAttached()
    {
        if (!IsPreview)
        {
            _data = JsonStore.LoadData<DrawingData>(StateKey) ?? new DrawingData();
            _ink.Strokes = DrawTools.Deserialize(_data.Ink);
            _history.Reset();
        }
        UpdateThumb();
    }

    protected override void OnDetached()
    {
        _save.Stop();
        Save();
    }

    protected override void OnVariantChanged()
    {
        ShowLayout(_thumbLayout);
        RefreshCompact();
    }

    private void Save()
    {
        if (IsPreview) return;
        string? ink = DrawTools.Serialize(_ink.Strokes);
        if (ink == _data.Ink) return;
        _data.Ink = ink;
        JsonStore.SaveData(StateKey, _data);
    }

    private void UpdateThumb()
    {
        _thumbInk.Strokes = _ink.Strokes.Clone();
        ToolTip = _ink.Strokes.Count == 0 ? L.T("Drawing board · click to draw") : L.T("Drawing board · {0} strokes", _ink.Strokes.Count);
        RefreshCompact();
    }

    private Color Paper => TryFindResource("DockSolidBrush") is SolidColorBrush brush ? Color.FromRgb(brush.Color.R, brush.Color.G, brush.Color.B) : Colors.White;

    private void BuildPanel()
    {
        if (_built) return;
        _built = true;
        var copy = WidgetUi.IconButton("", L.T("Copy as an image"), 28, 13);
        copy.Click += (_, _) => DrawTools.Copy(DrawTools.Render(_ink.Strokes, BoardWidth, BoardHeight, Paper));
        var save = WidgetUi.IconButton("", L.T("Save as PNG"), 28, 13);
        save.Click += (_, _) =>
        {
            ClosePopup(_popup);
            DrawTools.Save(DrawTools.Render(_ink.Strokes, BoardWidth, BoardHeight, Paper), L.T("Drawing") + " " + DateTime.Now.ToString("yyyy-MM-dd HHmm", System.Globalization.CultureInfo.InvariantCulture));
        };
        var screen = WidgetUi.IconButton("", L.T("Draw on the screen"), 28, 13);
        screen.Click += (_, _) =>
        {
            ClosePopup(_popup);
            ScreenDrawWindow.Toggle();
        };
        var tools = DrawTools.Toolbar(_history, DrawTools.Colors[6], copy, save, screen);
        tools.Margin = new Thickness(0, 0, 0, 8);
        _panel.Children.Add(tools);
        var paper = new Border { CornerRadius = new CornerRadius(10), ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Center };
        paper.SetResourceReference(Border.BackgroundProperty, "SubtleFillBrush");
        _paper = paper;
        PutInk(paper);
        _ink.Background = Brushes.Transparent;
        _panel.Children.Add(paper);
        _panel.Children.Add(WidgetUi.Note(L.T("Your drawing is kept until you clear it. Ctrl+Z undoes.")));
        _panel.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                _history.Undo();
            }
        };
    }

    /// <summary>The board has one ink surface; it moves between the panel and the large card.</summary>
    private void PutInk(Border target)
    {
        if (ReferenceEquals(target.Child, _ink)) return;
        if (_ink.Parent is Border from) from.Child = null;
        else if (_ink.Parent is Panel panel) panel.Children.Remove(_ink);
        target.Child = _ink;
    }

    public override bool HasLargeView => true;

    /// <summary>Large on the desktop: the board itself with its tools, drawn on right there.</summary>
    public override FrameworkElement CreateLargeView()
    {
        var copy = WidgetUi.IconButton("\uE8C8", L.T("Copy as an image"), 26, 12);
        copy.Click += (_, _) => DrawTools.Copy(DrawTools.Render(_ink.Strokes, BoardWidth, BoardHeight, Paper));
        var screen = WidgetUi.IconButton("\uE740", L.T("Draw on the screen"), 26, 12);
        screen.Click += (_, _) => ScreenDrawWindow.Toggle();
        var tools = DrawTools.Toolbar(_history, DrawTools.Colors[6], copy, screen);
        tools.Margin = new Thickness(0, 0, 0, 6);
        tools.HorizontalAlignment = HorizontalAlignment.Center;
        _largePaper = new Border { Width = BoardWidth, Height = BoardHeight };
        var paper = new Border
        {
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true,
            Child = new Viewbox { Stretch = Stretch.Uniform, Child = _largePaper },
        };
        paper.SetResourceReference(Border.BackgroundProperty, "SubtleFillBrush");
        // The desktop doesn't take the keyboard by itself: drawing on it does, so Ctrl+Z reaches the board.
        paper.PreviewMouseLeftButtonDown += (_, _) =>
        {
            Host.ActivateForInput();
            Keyboard.Focus(paper);
        };
        paper.Focusable = true;
        paper.FocusVisualStyle = null;
        paper.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                _history.Undo();
            }
        };
        DockPanel.SetDock(tools, System.Windows.Controls.Dock.Top);
        _ink.Background = Brushes.Transparent;
        if (IsLarge) PutInk(_largePaper);
        return new DockPanel { Margin = new Thickness(2), Children = { tools, paper } };
    }

    protected override void OnDesktopSizeChanged(DesktopSize size)
    {
        base.OnDesktopSizeChanged(size);
        if (size == DesktopSize.Large && _largePaper is not null) PutInk(_largePaper);
        else if (_largePaper is not null && ReferenceEquals(_largePaper.Child, _ink)) _largePaper.Child = null;
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        if (_ink.Strokes.Count == 0)
        {
            tile.ShowGlyph(Descriptor.Icon, "AccentPurpleBrush");
            return;
        }
        var view = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Child = new Viewbox { Stretch = Stretch.Uniform, Child = new Grid { Width = BoardWidth, Height = BoardHeight, Children = { new InkPresenter { Strokes = _ink.Strokes.Clone() } } } },
        };
        view.SetResourceReference(Border.BackgroundProperty, "SubtleFillBrush");
        tile.SetVisual(view);
    }
}
