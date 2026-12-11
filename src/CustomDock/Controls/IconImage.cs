using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CustomDock.Controls;

/// <summary>
/// An app icon drawn pixel for pixel, the way the Windows taskbar draws its icons. Shell icons come in large (96 to
/// 256 pixels) so they stay sharp on any display, but letting the graphics card shrink one to 30 pixels on every
/// frame gives jagged, soft edges. This control instead keeps a copy made once at exactly the size it covers on
/// screen (its layout size, the scale of the dock around it and the display's DPI), shrunk in a few smooth steps.
/// While the dock magnifies it, a copy at the magnified size is shown, so a growing icon stays sharp too.
/// </summary>
public sealed class IconImage : Image
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(ImageSource), typeof(IconImage), new PropertyMetadata(null, (d, _) => ((IconImage)d).UpdateSource()));

    /// <summary>The icon at full size. <see cref="Image.Source"/> is set from it; do not set that directly.</summary>
    public ImageSource? Icon
    {
        get => (ImageSource?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    private double _boost = 1;

    /// <summary>
    /// How much larger than its layout size the icon is drawn right now (the dock's magnification), so the copy shown
    /// matches. 1 at rest.
    /// </summary>
    public double Boost
    {
        get => _boost;
        set
        {
            double boost = Math.Max(1, value);
            if (Math.Abs(boost - _boost) < 0.001) return;
            _boost = boost;
            UpdateSource();
        }
    }

    /// <summary>Raised when something above many icons changed their size on screen (the dock's size setting).</summary>
    public static event Action? ScaleChanged;

    public static void RaiseScaleChanged() => ScaleChanged?.Invoke();

    public IconImage()
    {
        Stretch = Stretch.Uniform;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        Loaded += (_, _) =>
        {
            ScaleChanged += UpdateSource;
            UpdateSource();
        };
        Unloaded += (_, _) => ScaleChanged -= UpdateSource;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateSource();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateSource();
    }

    private void UpdateSource()
    {
        var icon = Icon;
        if (icon is null || !IsLoaded)
        {
            Source = icon;
            return;
        }
        var (width, height) = DevicePixels();
        Source = width > 0 && height > 0 ? IconRaster.Fit(icon, width, height) : icon;
    }

    /// <summary>The size in device pixels the icon covers: layout size, the layout scale of every parent, DPI, boost.</summary>
    private (int Width, int Height) DevicePixels()
    {
        double boxWidth = !double.IsNaN(Width) ? Width : ActualWidth;
        double boxHeight = !double.IsNaN(Height) ? Height : ActualHeight;
        if (boxWidth <= 0 || boxHeight <= 0 || Icon is not { Width: > 0, Height: > 0 } icon) return (0, 0);

        double scale = LayoutScale() * VisualTreeHelper.GetDpi(this).DpiScaleX * _boost;
        // Uniform stretch: the icon keeps its shape inside the box.
        double fit = Math.Min(boxWidth / icon.Width, boxHeight / icon.Height);
        return ((int)Math.Round(icon.Width * fit * scale), (int)Math.Round(icon.Height * fit * scale));
    }

    /// <summary>
    /// The scale of the layout transforms above this icon (the dock scales its whole content by its size setting).
    /// Render transforms (hover, press) are left out: they move, the copy is made for the icon at rest.
    /// </summary>
    private double LayoutScale()
    {
        double scale = 1;
        for (DependencyObject? node = this; node is not null; node = VisualTreeHelper.GetParent(node) ?? LogicalTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement { LayoutTransform: { } transform } && !transform.Value.IsIdentity)
            {
                var m = transform.Value;
                scale *= Math.Sqrt(m.M11 * m.M11 + m.M12 * m.M12);
            }
            if (node is Window) break;
        }
        return scale;
    }
}

/// <summary>High-quality copies of icons at an exact pixel size, kept while the icon lives.</summary>
public static class IconRaster
{
    private static readonly ConditionalWeakTable<ImageSource, Dictionary<long, BitmapSource>> Copies = new();

    /// <summary>
    /// The icon at exactly <paramref name="width"/> × <paramref name="height"/> pixels. An icon already that size,
    /// and one smaller (nothing to gain by enlarging it here), is returned as it is.
    /// </summary>
    public static ImageSource Fit(ImageSource icon, int width, int height)
    {
        if (width <= 0 || height <= 0 || width > 1024 || height > 1024) return icon;
        if (icon is BitmapSource bitmap && (bitmap.PixelWidth <= width || bitmap.PixelHeight <= height)) return icon;

        var copies = Copies.GetOrCreateValue(icon);
        long key = ((long)width << 32) | (uint)height;
        if (copies.TryGetValue(key, out var copy)) return copy;
        try
        {
            copy = Shrink(icon, width, height);
        }
        catch (Exception ex)
        {
            Core.Log.Debug($"Icon copy failed: {ex.Message}");
            return icon;
        }
        // A handful of sizes per icon at most (displays, dock sizes, magnified); keep the newest.
        if (copies.Count >= 8) copies.Clear();
        copies[key] = copy;
        return copy;
    }

    /// <summary>
    /// Halves the size step by step, then goes to the exact size: every step shrinks at most by half, which keeps
    /// thin lines and edges smooth whatever filter the renderer uses.
    /// </summary>
    internal static BitmapSource Shrink(ImageSource icon, int width, int height)
    {
        ImageSource current = icon;
        double currentWidth = icon is BitmapSource b ? b.PixelWidth : icon.Width;
        double currentHeight = icon is BitmapSource b2 ? b2.PixelHeight : icon.Height;
        foreach (var (stepWidth, stepHeight) in Steps(currentWidth, currentHeight, width, height))
            current = Render(current, stepWidth, stepHeight);
        return (BitmapSource)current;
    }

    /// <summary>The sizes to pass through: halving while more than twice the target, then the target.</summary>
    internal static IEnumerable<(int Width, int Height)> Steps(double fromWidth, double fromHeight, int width, int height)
    {
        double w = fromWidth, h = fromHeight;
        while (w > width * 2 && h > height * 2)
        {
            w = Math.Ceiling(w / 2);
            h = Math.Ceiling(h / 2);
            yield return ((int)w, (int)h);
        }
        yield return (width, height);
    }

    private static BitmapSource Render(ImageSource source, int width, int height)
    {
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
            dc.DrawImage(source, new Rect(0, 0, width, height));
        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();
        return target;
    }
}
