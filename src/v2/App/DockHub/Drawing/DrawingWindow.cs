using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using DockHub.Core.Design;
using DockHub.Core.Diagnostics;
using DockHub.Core.Drawing;
using DockHub.Platform;
using DockHub.UI.Design;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using VirtualKey = Windows.System.VirtualKey;

namespace DockHub.Drawing;

/// <summary>The drawing board of the "drawing" widget: a sheet and its pens, beside the pointer. It closes when the focus goes elsewhere or on Esc.</summary>
internal sealed class DrawingWindow
{
    /// <summary>1.x's sheet, so its drawings fit.</summary>
    public const double BoardWidth = 396, BoardHeight = 250;
    private const double Pad = 14;

    private readonly AppHost _host;
    private readonly Window _window = new();
    private readonly Grid _root = new();
    private readonly Border _paper;
    private readonly InkSurface _ink;
    private readonly DrawTools _tools;
    private readonly TextBlock _note;
    private readonly nint _hwnd;
    private readonly Win32.SubclassProc _subclass;
    private bool _activated, _closed;

    private DrawingWindow(AppHost host, Sketch sketch)
    {
        _host = host;
        Sketch = sketch;
        App.Current.EnsureControlResources();
        var kit = new Kit(host.Dock.Palette);
        _window.Content = _root;
        _window.AppWindow.Title = "DockHub " + Strings.L("Drawing board");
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
        _subclass = (hwnd, msg, w, l, _, _) => msg == Win32.WM_NCCALCSIZE && w != 0 ? 0 : Win32.DefSubclassProc(hwnd, msg, w, l);
        Win32.SetWindowSubclass(_hwnd, _subclass, 1, 0);
        WindowStyles.MakeFrameless(_hwnd);
        WindowStyles.SetCorners(_hwnd, rounded: true);
        try { _window.SystemBackdrop = new DesktopAcrylicBackdrop(); }
        catch (Exception e)
        {
            Log.Warn("drawing board backdrop: " + e.Message);
            _root.Background = Brushes.Of(host.Dock.IsDark ? 0xFF202024 : 0xFFF6F6F8);
        }
        _root.RequestedTheme = host.Dock.IsDark ? ElementTheme.Dark : ElementTheme.Light;

        var pen = new Pen();
        _ink = new InkSurface(sketch, pen) { Width = BoardWidth, Height = BoardHeight };
        _ink.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, BoardWidth, BoardHeight) };
        _paper = new Border { Width = BoardWidth, Height = BoardHeight, CornerRadius = new CornerRadius(Radius.Item), Background = Brushes.Of(host.Dock.IsDark ? 0xFF2B2B30 : 0xFFFFFFFF), Child = _ink };
        _tools = new DrawTools(kit, pen, sketch.Undo, sketch.Clear,
            kit.IconButton("\uE8C8", Strings.L("Copy as an image"), () => _ = CopyAsync(), 28),
            kit.IconButton("\uE74E", Strings.L("Save as PNG"), () => _ = SaveAsync(), 28),
            kit.IconButton("\uE740", Strings.L("Draw on the screen"), () =>
            {
                Close();
                ScreenDrawing.Toggle(host);
            }, 28));
        _note = kit.Text(Strings.L("Your drawing is kept until you clear it. Ctrl+Z undoes."), TypeRamp.Caption, kit.Palette.TextDim);
        _note.HorizontalAlignment = HorizontalAlignment.Center;
        _root.Children.Add(new StackPanel { Spacing = Spacing.S, Margin = new Thickness(Pad), Children = { _tools.Element, _paper, _note } });
        _root.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape) Close();
            else if (e.Key == VirtualKey.Z && ScreenDrawing.ControlDown) sketch.Undo();
            else return;
            e.Handled = true;
        };
        sketch.Changed += Update;
        Update();
        _window.Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated)
            {
                if (_activated) _host.Ui.TryEnqueue(Close);
                return;
            }
            _activated = true;
        };
        _window.Closed += (_, _) =>
        {
            _closed = true;
            sketch.Changed -= Update;
            _ink.Close();
            if (ReferenceEquals(Current, this)) Current = null;
        };
    }

    public static DrawingWindow? Current { get; private set; }

    public Sketch Sketch { get; }

    /// <summary>The sheet on the screen, in physical pixels (measurement).</summary>
    public RectInt32 PaperRect
    {
        get
        {
            double scale = Scale;
            var at = _paper.TransformToVisual(_root).TransformPoint(new Windows.Foundation.Point(0, 0));
            var window = _window.AppWindow.Position;
            return new RectInt32(window.X + (int)(at.X * scale), window.Y + (int)(at.Y * scale), (int)(BoardWidth * scale), (int)(BoardHeight * scale));
        }
    }

    private double Scale => Win32.GetDpiForWindow(_hwnd) is var dpi and > 0 ? dpi / 96.0 : 1;

    public static void Toggle(AppHost host, Sketch sketch)
    {
        if (Current is { } open)
        {
            open.Close();
            return;
        }
        try
        {
            Current = new DrawingWindow(host, sketch);
            Current.Place();
            Current._window.Activate();
            if (Win32.GetForegroundWindow() != Current._hwnd) WindowTracker.Activate(Current._hwnd);
        }
        catch (Exception e)
        {
            Log.Error("drawing board", e);
            Current = null;
        }
    }

    public void Close()
    {
        if (!_closed) _window.Close();
    }

    private void Update() => _tools.Update(Sketch.CanUndo, Sketch.Strokes.Count > 0);

    /// <summary>By the pointer, at the nearer end of its display: above a dock at the bottom, below a bar at the top.</summary>
    private void Place()
    {
        Win32.GetCursorPos(out var pointer);
        var display = Displays.At(pointer.X, pointer.Y) ?? Displays.All()[0];
        var area = display.WorkArea;
        // On the display first: its scale decides the size.
        _window.AppWindow.Move(new PointInt32(area.Left + 1, area.Top + 1));
        double scale = Scale;
        _root.Measure(new Windows.Foundation.Size(BoardWidth + 2 * Pad + 60, double.PositiveInfinity));
        int w = (int)Math.Ceiling(Math.Max(BoardWidth + 2 * Pad, _root.DesiredSize.Width) * scale);
        int h = (int)Math.Ceiling(Math.Max(BoardHeight + 90, _root.DesiredSize.Height) * scale);
        int gap = (int)(10 * scale);
        int x = Math.Clamp(pointer.X - w / 2, area.Left + gap, Math.Max(area.Left + gap, area.Left + area.Width - w - gap));
        int y = pointer.Y > area.Top + area.Height / 2 ? area.Top + area.Height - h - gap : area.Top + gap;
        _window.AppWindow.MoveAndResize(new RectInt32(x, Math.Max(area.Top, y), w, h));
    }

    // ---------------------------------------------------------------- As a picture

    /// <summary>The sheet as a PNG.</summary>
    public async Task<byte[]> PngAsync()
    {
        var picture = new RenderTargetBitmap();
        await picture.RenderAsync(_paper);
        var pixels = await picture.GetPixelsAsync();
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)picture.PixelWidth, (uint)picture.PixelHeight, 96, 96, pixels.ToArray());
        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }

    private async Task CopyAsync()
    {
        try
        {
            byte[] png = await PngAsync();
            var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(png.AsBuffer());
            stream.Seek(0);
            var package = new DataPackage();
            package.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
            Clipboard.SetContent(package);
            Clipboard.Flush();
            _note.Text = Strings.L("Copied");
        }
        catch (Exception e)
        {
            Log.Warn("copy drawing: " + e.Message);
        }
    }

    private async Task SaveAsync()
    {
        try
        {
            byte[] png = await PngAsync();
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            Directory.CreateDirectory(folder);
            string name = $"{Strings.L("Drawing")} {DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture)}.png";
            await File.WriteAllBytesAsync(Path.Combine(folder, name), png);
            _note.Text = Strings.SavedAs + name;
        }
        catch (Exception e)
        {
            Log.Warn("save drawing: " + e.Message);
            _note.Text = Strings.L("The drawing couldn't be saved");
        }
    }
}
