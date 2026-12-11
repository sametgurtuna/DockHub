namespace CustomDock.Core;

/// <summary>
/// The optics of Liquid Glass for a picture of what is behind a pane: near the rim the glass bends the picture inwards
/// like the edge of a lens, the colours come apart a little along the bend, a thin line of light runs round the rim
/// (lit from the upper left, with an echo lower right), and the whole is lightly frosted.
/// <para>
/// The bend follows the bezel optics of bilalgursen/liquid-glass (Glisse's, MIT): a point at depth <c>x</c> of the
/// bevel (0 at the rim, 1 where it ends) reads the picture <c>bend · (1 − √((2 − x)·x))</c> further in, along the way
/// in from the rim of a shape whose corners are at least as round as the bevel is wide.
/// </para>
/// Everything that depends only on the size is worked out once; a frame is then a lookup per pixel. Pixels are BGRA,
/// rows top to bottom, no padding.
/// </summary>
public sealed class LiquidLens
{
    private readonly int _width;
    private readonly int _height;
    // Per pixel: where green reads (x, y), the colour spread (x, y), and the rim light (0 to 1). NaN x: no bend.
    private readonly float[] _map;

    public LiquidLens(int width, int height, double radius, double depth, double bend, double split = 0.2, double shine = 0.55)
    {
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);
        _map = new float[_width * _height * 5];
        Build(Math.Max(0, radius), Math.Max(0.5, depth), Math.Max(0, bend), Math.Max(0, split), Math.Clamp(shine, 0, 1));
    }

    public int Width => _width;
    public int Height => _height;

    /// <summary>Signed distance from a rounded rectangle centred on the origin (negative inside).</summary>
    public static double RoundedRectDistance(double x, double y, double halfWidth, double halfHeight, double radius)
    {
        radius = Math.Min(radius, Math.Min(halfWidth, halfHeight));
        double qx = Math.Abs(x) - halfWidth + radius;
        double qy = Math.Abs(y) - halfHeight + radius;
        double outside = Math.Sqrt(Math.Max(qx, 0) * Math.Max(qx, 0) + Math.Max(qy, 0) * Math.Max(qy, 0));
        return outside + Math.Min(Math.Max(qx, qy), 0) - radius;
    }

    /// <summary>How far in a point at depth <paramref name="x"/> of the bevel reads (0 at the rim: the full bend).</summary>
    public static double Pull(double x, double bend)
    {
        x = Math.Clamp(x, 0, 1);
        return bend * (1 - Math.Sqrt((2 - x) * x));
    }

    private void Build(double radius, double depth, double bend, double split, double shine)
    {
        double halfW = _width / 2.0, halfH = _height / 2.0;
        // The way in turns round the corners of a shape at least as round as the bevel is wide.
        double fieldRadius = Math.Max(radius, depth);
        const double e = 0.5;
        // Light from the upper left.
        double lightX = -Math.Sqrt(0.5), lightY = -Math.Sqrt(0.5);
        for (int py = 0; py < _height; py++)
        {
            for (int px = 0; px < _width; px++)
            {
                int i = (py * _width + px) * 5;
                double x = px + 0.5 - halfW, y = py + 0.5 - halfH;
                double dist = RoundedRectDistance(x, y, halfW, halfH, radius);
                double field = RoundedRectDistance(x, y, halfW, halfH, fieldRadius);
                double gx = RoundedRectDistance(x + e, y, halfW, halfH, fieldRadius) - field;
                double gy = RoundedRectDistance(x, y + e, halfW, halfH, fieldRadius) - field;
                double length = Math.Sqrt(gx * gx + gy * gy) + 1e-9;
                double wayX = gx / length, wayY = gy / length; // outwards

                double depthIn = -dist / depth;
                if (depthIn >= 1 || dist > 0)
                {
                    _map[i] = float.NaN;
                }
                else
                {
                    double pull = Pull(depthIn, bend);
                    _map[i] = (float)(px + 0.5 - wayX * pull);
                    _map[i + 1] = (float)(py + 0.5 - wayY * pull);
                    _map[i + 2] = (float)(wayX * pull * split);
                    _map[i + 3] = (float)(wayY * pull * split);
                }

                // The rim light: a line about 1.2 px wide, brightest facing the light, half as bright opposite.
                double along = -dist / 1.2;
                if (along >= 0 && along < 1)
                {
                    double facing = wayX * lightX + wayY * lightY;
                    double toLight = facing > 0 ? facing : -facing * 0.5;
                    _map[i + 4] = (float)(shine * Math.Pow(Math.Min(1, toLight), 1.5) * (1 - Math.Pow(along, 1.5)));
                }
            }
        }
    }

    /// <summary>Draws the glass over <paramref name="source"/> (what is behind it) into <paramref name="target"/>.</summary>
    public void Render(ReadOnlySpan<byte> source, Span<byte> target)
    {
        int count = _width * _height;
        if (source.Length < count * 4 || target.Length < count * 4) throw new ArgumentException("Buffers are smaller than the lens.");
        for (int p = 0; p < count; p++)
        {
            int m = p * 5, o = p * 4;
            float bx = _map[m];
            double b, g, r;
            if (float.IsNaN(bx))
            {
                b = source[o];
                g = source[o + 1];
                r = source[o + 2];
            }
            else
            {
                float by = _map[m + 1], sx = _map[m + 2], sy = _map[m + 3];
                // Red reads towards the rim, blue towards the middle, green between (7/9 of the spread each way).
                r = Sample(source, bx + sx * 0.7778f, by + sy * 0.7778f, 2);
                g = Sample(source, bx, by, 1);
                b = Sample(source, bx - sx * 0.7778f, by - sy * 0.7778f, 0);
            }
            float light = _map[m + 4];
            if (light > 0)
            {
                b += (255 - b) * light;
                g += (255 - g) * light;
                r += (255 - r) * light;
            }
            target[o] = (byte)Math.Clamp(b + 0.5, 0, 255);
            target[o + 1] = (byte)Math.Clamp(g + 0.5, 0, 255);
            target[o + 2] = (byte)Math.Clamp(r + 0.5, 0, 255);
            target[o + 3] = 255;
        }
    }

    /// <summary>One channel at a point (pixel centres at .5), read between the four nearest pixels; edges repeat.</summary>
    private double Sample(ReadOnlySpan<byte> source, float x, float y, int channel)
    {
        float fx = x - 0.5f, fy = y - 0.5f;
        int x0 = (int)Math.Floor(fx), y0 = (int)Math.Floor(fy);
        float tx = fx - x0, ty = fy - y0;
        int x1 = Math.Clamp(x0 + 1, 0, _width - 1), y1 = Math.Clamp(y0 + 1, 0, _height - 1);
        x0 = Math.Clamp(x0, 0, _width - 1);
        y0 = Math.Clamp(y0, 0, _height - 1);
        double a = source[(y0 * _width + x0) * 4 + channel], c = source[(y0 * _width + x1) * 4 + channel];
        double d = source[(y1 * _width + x0) * 4 + channel], f = source[(y1 * _width + x1) * 4 + channel];
        return (a + (c - a) * tx) * (1 - ty) + (d + (f - d) * tx) * ty;
    }

    /// <summary>
    /// Frosts a picture in place: a box blur of <paramref name="radius"/> pixels across and then down, twice (close to
    /// a gaussian), with a little more colour so the glass doesn't look grey.
    /// </summary>
    public static void Frost(Span<byte> pixels, int width, int height, int radius, double saturation = 1.15)
    {
        if (radius > 0 && width > 0 && height > 0)
        {
            var scratch = new byte[width * height * 4];
            for (int pass = 0; pass < 2; pass++)
            {
                BlurRows(pixels, scratch, width, height, radius);
                BlurColumns(scratch, pixels, width, height, radius);
            }
        }
        if (Math.Abs(saturation - 1) < 0.001) return;
        for (int o = 0; o + 3 < pixels.Length; o += 4)
        {
            double b = pixels[o], g = pixels[o + 1], r = pixels[o + 2];
            double grey = 0.114 * b + 0.587 * g + 0.299 * r;
            pixels[o] = (byte)Math.Clamp(grey + (b - grey) * saturation + 0.5, 0, 255);
            pixels[o + 1] = (byte)Math.Clamp(grey + (g - grey) * saturation + 0.5, 0, 255);
            pixels[o + 2] = (byte)Math.Clamp(grey + (r - grey) * saturation + 0.5, 0, 255);
        }
    }

    private static void BlurRows(ReadOnlySpan<byte> source, Span<byte> target, int width, int height, int radius)
    {
        int window = radius * 2 + 1;
        for (int y = 0; y < height; y++)
        {
            int row = y * width * 4;
            for (int c = 0; c < 4; c++)
            {
                int sum = 0;
                for (int k = -radius; k <= radius; k++) sum += source[row + Math.Clamp(k, 0, width - 1) * 4 + c];
                for (int x = 0; x < width; x++)
                {
                    target[row + x * 4 + c] = (byte)(sum / window);
                    sum += source[row + Math.Min(x + radius + 1, width - 1) * 4 + c] - source[row + Math.Max(x - radius, 0) * 4 + c];
                }
            }
        }
    }

    private static void BlurColumns(ReadOnlySpan<byte> source, Span<byte> target, int width, int height, int radius)
    {
        int window = radius * 2 + 1, stride = width * 4;
        for (int x = 0; x < width; x++)
        {
            for (int c = 0; c < 4; c++)
            {
                int column = x * 4 + c, sum = 0;
                for (int k = -radius; k <= radius; k++) sum += source[Math.Clamp(k, 0, height - 1) * stride + column];
                for (int y = 0; y < height; y++)
                {
                    target[y * stride + column] = (byte)(sum / window);
                    sum += source[Math.Min(y + radius + 1, height - 1) * stride + column] - source[Math.Max(y - radius, 0) * stride + column];
                }
            }
        }
    }
}
