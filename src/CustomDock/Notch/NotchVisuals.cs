using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using CustomDock.Controls;
using CustomDock.Core;

namespace CustomDock.Notch;

/// <summary>Colors taken from an album cover for the notch: a dark tint for the pill and a bright one for accents.</summary>
public static class CoverColors
{
    /// <summary>
    /// The cover's most telling color: an average over a small copy of the image that counts colorful, mid-bright pixels
    /// much more than grey, black or white ones. Null for no cover or one that cannot be read.
    /// </summary>
    public static Color? Dominant(ImageSource? image)
    {
        if (image is not BitmapSource source || source.PixelWidth <= 0 || source.PixelHeight <= 0) return null;
        try
        {
            const int side = 24;
            var small = new TransformedBitmap(source, new ScaleTransform((double)side / source.PixelWidth, (double)side / source.PixelHeight));
            var bgra = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
            int width = bgra.PixelWidth, height = bgra.PixelHeight;
            var pixels = new byte[width * height * 4];
            bgra.CopyPixels(pixels, width * 4, 0);
            return Dominant(pixels);
        }
        catch (Exception ex)
        {
            Log.Debug($"Cover color could not be read: {ex.Message}");
            return null;
        }
    }

    /// <summary>The weighted average over BGRA pixels (see <see cref="Dominant(ImageSource?)"/>).</summary>
    public static Color? Dominant(byte[] bgra)
    {
        double r = 0, g = 0, b = 0, total = 0;
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            if (bgra[i + 3] < 128) continue;
            double pb = bgra[i] / 255.0, pg = bgra[i + 1] / 255.0, pr = bgra[i + 2] / 255.0;
            double max = Math.Max(pr, Math.Max(pg, pb)), min = Math.Min(pr, Math.Min(pg, pb));
            double saturation = max <= 0 ? 0 : (max - min) / max;
            double brightness = max is > 0.15 and < 0.97 ? 1 : 0.15;
            double weight = 0.05 + saturation * saturation * brightness;
            r += pr * weight;
            g += pg * weight;
            b += pb * weight;
            total += weight;
        }
        if (total <= 0) return null;
        return Color.FromRgb((byte)Math.Round(r / total * 255), (byte)Math.Round(g / total * 255), (byte)Math.Round(b / total * 255));
    }

    /// <summary>A dark version for the pill, dark enough for white text on it.</summary>
    public static Color Background(Color color) => WithBrightness(color, 0.22, 0.85);

    /// <summary>A bright version for the level bars and active buttons.</summary>
    public static Color Accent(Color color) => WithBrightness(color, 0.88, 1.15);

    /// <summary>Sets the color's HSV brightness to <paramref name="value"/> and scales its saturation (at most 1).</summary>
    private static Color WithBrightness(Color color, double value, double saturationScale)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double hue = 0;
        if (max > min)
        {
            double d = max - min;
            hue = max == r ? (g - b) / d % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            hue *= 60;
            if (hue < 0) hue += 360;
        }
        double saturation = max <= 0 ? 0 : Math.Min(1, (max - min) / max * saturationScale);
        return FromHsv(hue, saturation, value);
    }

    private static Color FromHsv(double hue, double saturation, double value)
    {
        double c = value * saturation;
        double x = c * (1 - Math.Abs(hue / 60 % 2 - 1));
        double m = value - c;
        (double r, double g, double b) = (int)(hue / 60) switch
        {
            0 => (c, x, 0d),
            1 => (x, c, 0d),
            2 => (0d, c, x),
            3 => (0d, x, c),
            4 => (x, 0d, c),
            _ => (c, 0d, x),
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }
}

/// <summary>
/// A few bars that follow the playing app's audio level (<see cref="SetLevel"/>), or, without a level to read, rise
/// and fall on their own while something plays (<see cref="SetPlaying"/>).
/// </summary>
internal sealed class LevelBars : StackPanel
{
    private static readonly double[] Periods = { 0.62, 0.48, 0.71, 0.55 };
    private static readonly double[] Speeds = { 7.1, 9.3, 5.7, 8.2 };
    private const double Rest = 0.2;
    private readonly List<ScaleTransform> _scales = new();
    private readonly double[] _levels;
    private bool _playing;

    public LevelBars(int count, double height, Brush brush)
    {
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Center;
        Height = height;
        _levels = new double[count];
        for (int i = 0; i < count; i++)
        {
            var scale = new ScaleTransform(1, Rest);
            _scales.Add(scale);
            Children.Add(new Rectangle
            {
                Width = 3,
                Height = height,
                RadiusX = 1.5,
                RadiusY = 1.5,
                Fill = brush,
                Margin = new Thickness(i == 0 ? 0 : 2, 0, 0, 0),
                RenderTransformOrigin = new Point(0.5, 1),
                RenderTransform = scale,
            });
        }
    }

    /// <summary>
    /// One frame of real level (0-1). Each bar gets the level with its own slow wobble so they do not move as one,
    /// rises at once and falls back more slowly, like a level meter.
    /// </summary>
    public void SetLevel(double level, double time)
    {
        for (int i = 0; i < _scales.Count; i++)
        {
            double wobble = 0.72 + 0.28 * Math.Sin(time * Speeds[i % Speeds.Length] + i * 1.7);
            double target = Math.Clamp(level * wobble * 1.25, Rest, 1);
            double current = _levels[i];
            current += (target - current) * (target > current ? 0.65 : 0.22);
            _levels[i] = current;
            _scales[i].ScaleY = current;
        }
    }

    /// <summary>The plain animation (no level to read), or still bars.</summary>
    public void SetPlaying(bool playing)
    {
        if (Motion.Level == MotionLevel.Off) playing = false;
        if (playing == _playing) return;
        _playing = playing;
        for (int i = 0; i < _scales.Count; i++)
        {
            if (!playing)
            {
                _scales[i].BeginAnimation(ScaleTransform.ScaleYProperty, null);
                _scales[i].ScaleY = _levels[i] = Rest;
                continue;
            }
            var animation = new DoubleAnimation(0.3, 1, TimeSpan.FromSeconds(Periods[i % Periods.Length]))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            };
            // The bars are small and do not need the display's full frame rate.
            Timeline.SetDesiredFrameRate(animation, 30);
            _scales[i].BeginAnimation(ScaleTransform.ScaleYProperty, animation);
        }
    }
}

/// <summary>
/// A value that moves toward its target like a damped spring. Unlike a fixed-length animation, a new target keeps the
/// current speed, so a pill that is opening and then asked to close turns around smoothly instead of jumping.
/// </summary>
internal sealed class Spring
{
    public Spring(double value, double epsilon = 0.25)
    {
        Value = Target = value;
        Epsilon = epsilon;
    }

    public double Value { get; private set; }
    public double Target { get; set; }
    public double Velocity { get; private set; }

    /// <summary>Roughly how long one swing takes, in seconds: smaller is quicker.</summary>
    public double Response { get; set; } = 0.35;

    /// <summary>1 settles without passing the target; below 1 springs a little past it first.</summary>
    public double Damping { get; set; } = 1;

    /// <summary>Close enough to the target to stop.</summary>
    public double Epsilon { get; }

    public bool AtRest => Value == Target && Velocity == 0;

    public void Snap(double value)
    {
        Value = Target = value;
        Velocity = 0;
    }

    /// <summary>Advances by <paramref name="seconds"/>; true once the value has settled on the target.</summary>
    public bool Step(double seconds)
    {
        if (AtRest) return true;
        double omega = 2 * Math.PI / Math.Max(0.05, Response);
        double stiffness = omega * omega;
        double friction = 2 * Damping * omega;
        // Small steps keep a stiff spring stable at any frame rate.
        int steps = Math.Max(1, (int)Math.Ceiling(seconds / 0.004));
        double h = seconds / steps;
        for (int i = 0; i < steps; i++)
        {
            double acceleration = -stiffness * (Value - Target) - friction * Velocity;
            Velocity += acceleration * h;
            Value += Velocity * h;
        }
        if (Math.Abs(Value - Target) < Epsilon && Math.Abs(Velocity) < Epsilon * 10)
        {
            Snap(Target);
            return true;
        }
        return false;
    }
}

/// <summary>
/// Moves a few springs together once per rendered frame and applies them; it only listens to frames while a spring is
/// moving, so it costs nothing at rest.
/// </summary>
internal sealed class SpringGroup
{
    private readonly Spring[] _springs;
    private readonly Action _apply;
    private TimeSpan _lastFrame;
    private bool _running;

    public SpringGroup(Action apply, params Spring[] springs)
    {
        _apply = apply;
        _springs = springs;
    }

    /// <summary>Raised once all springs have come to rest after a <see cref="Start"/>.</summary>
    public event Action? Settled;

    public bool IsRunning => _running;

    public void Start()
    {
        if (_running) return;
        _running = true;
        _lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnRendering;
    }

    /// <summary>Puts every spring on its target at once and applies it.</summary>
    public void SnapAll()
    {
        Stop();
        foreach (var spring in _springs) spring.Snap(spring.Target);
        _apply();
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var time = e is RenderingEventArgs rendering ? rendering.RenderingTime : TimeSpan.FromMilliseconds(Environment.TickCount64);
        // The event can come more than once for the same frame.
        if (time == _lastFrame) return;
        double seconds = _lastFrame == TimeSpan.Zero ? 1 / 60.0 : (time - _lastFrame).TotalSeconds;
        _lastFrame = time;
        // A long pause (the window was busy) is not made up in one jump.
        seconds = Math.Clamp(seconds, 0.001, 1 / 30.0);

        bool settled = true;
        foreach (var spring in _springs) settled &= spring.Step(seconds);
        _apply();
        if (!settled) return;
        Stop();
        Settled?.Invoke();
    }
}
