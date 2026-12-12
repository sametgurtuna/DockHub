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

/// <summary>Undo for an ink canvas: every added and erased stroke, in order.</summary>
internal sealed class InkHistory
{
    private readonly Stack<(StrokeCollection Added, StrokeCollection Removed)> _steps = new();
    private readonly InkCanvas _ink;
    private StrokeCollection _strokes;
    private bool _undoing;

    public InkHistory(InkCanvas ink)
    {
        _ink = ink;
        _strokes = ink.Strokes;
        _strokes.StrokesChanged += Record;
    }

    public event Action? Changed;

    public bool CanUndo => _steps.Count > 0;

    /// <summary>Call after replacing the canvas' strokes.</summary>
    public void Reset()
    {
        _steps.Clear();
        _strokes.StrokesChanged -= Record;
        _strokes = _ink.Strokes;
        _strokes.StrokesChanged += Record;
        Changed?.Invoke();
    }

    private void Record(object? sender, StrokeCollectionChangedEventArgs e)
    {
        if (!_undoing) _steps.Push((new StrokeCollection(e.Added), new StrokeCollection(e.Removed)));
        Changed?.Invoke();
    }

    public void Undo()
    {
        if (_steps.Count == 0) return;
        var (added, removed) = _steps.Pop();
        _undoing = true;
        try
        {
            foreach (var stroke in added) _ink.Strokes.Remove(stroke);
            _ink.Strokes.Add(removed);
        }
        finally
        {
            _undoing = false;
        }
        Changed?.Invoke();
    }

    public void Clear()
    {
        if (_ink.Strokes.Count == 0) return;
        _ink.Strokes.Clear();
    }
}

/// <summary>The pen tools shared by the drawing board and the screen drawing: colors, sizes, highlighter, eraser, undo.</summary>
internal static class DrawTools
{
    public static readonly Color[] Colors =
    {
        Color.FromRgb(0x1F, 0x1F, 0x24), Color.FromRgb(0xF2, 0xF2, 0xF2), Color.FromRgb(0xE5, 0x48, 0x4D), Color.FromRgb(0xF5, 0xA5, 0x24),
        Color.FromRgb(0xF7, 0xD3, 0x3C), Color.FromRgb(0x3D, 0xB8, 0x6B), Color.FromRgb(0x3B, 0x82, 0xF6), Color.FromRgb(0xA8, 0x5C, 0xF0),
    };

    private static readonly double[] Sizes = { 2.5, 5, 10 };

    public static void Pen(InkCanvas ink, Color color, double size, bool highlighter)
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

    /// <summary>Builds the toolbar; <paramref name="extra"/> buttons go at the end.</summary>
    public static Panel Toolbar(InkCanvas ink, InkHistory history, Color start, params FrameworkElement[] extra)
    {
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
                ink.EditingMode = InkCanvasEditingMode.EraseByPoint;
                ink.EraserShape = new EllipseStylusShape(14, 14);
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
            clear.IsEnabled = ink.Strokes.Count > 0;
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
/// Draw over everything: a see-through window on every screen with the pen tools at the top.
/// Esc (or the close button) ends it; nothing is kept.
/// </summary>
public sealed class ScreenDrawWindow : Window
{
    private static ScreenDrawWindow? s_open;
    private readonly InkCanvas _ink = new() { Background = new SolidColorBrush(Color.FromArgb(0x01, 0, 0, 0)), UseCustomCursor = false };
    private readonly InkHistory _history;

    public static void Toggle()
    {
        if (s_open is not null)
        {
            s_open.Close();
            return;
        }
        s_open = new ScreenDrawWindow();
        s_open.Closed += (_, _) => s_open = null;
        s_open.Show();
        s_open.Activate();
    }

    private ScreenDrawWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;
        Title = L.T("Draw on the screen");
        _history = new InkHistory(_ink);

        var close = WidgetUi.IconButton("", L.T("Close (Esc)"), 28, 12);
        close.Click += (_, _) => Close();
        var tools = DrawTools.Toolbar(_ink, _history, DrawTools.Colors[2], close);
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

        // The toolbar sits at the top middle of the screen the pointer is on.
        var root = new Canvas();
        root.Children.Add(_ink);
        root.Children.Add(bar);
        SizeChanged += (_, _) =>
        {
            _ink.Width = ActualWidth;
            _ink.Height = ActualHeight;
        };
        bar.Loaded += (_, _) =>
        {
            var work = SystemParameters.WorkArea;
            Canvas.SetLeft(bar, work.Left - Left + (work.Width - bar.ActualWidth) / 2);
            Canvas.SetTop(bar, work.Top - Top + 18);
        };
        Content = root;

        SourceInitialized += (_, _) => WindowEffects.MakeToolWindow(new WindowInteropHelper(this).Handle);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
            else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                _history.Undo();
            }
        };
        Log.Info("Screen drawing started");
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
        Content = new Grid { Background = Brushes.Transparent, Children = { _thumbLayout, _popup } };
        Cursor = Cursors.Hand;
        MouseLeftButtonUp += (_, e) =>
        {
            if (DockDragHelper.JustDragged) return;
            e.Handled = true;
            BuildPanel();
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
        var tools = DrawTools.Toolbar(_ink, _history, DrawTools.Colors[6], copy, save, screen);
        tools.Margin = new Thickness(0, 0, 0, 8);
        _panel.Children.Add(tools);
        var paper = new Border { CornerRadius = new CornerRadius(10), ClipToBounds = true, Child = _ink, HorizontalAlignment = HorizontalAlignment.Center };
        paper.SetResourceReference(Border.BackgroundProperty, "SubtleFillBrush");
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
