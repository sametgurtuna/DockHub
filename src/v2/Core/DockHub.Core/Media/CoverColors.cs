namespace DockHub.Core.Media;

/// <summary>
/// Colors taken from an album cover for the notch, as 1.x takes them: a dark tint for the pill and a bright one for
/// accents. Colors are 0xAARRGGBB.
/// </summary>
public static class CoverColors
{
    /// <summary>
    /// The cover's most telling color: an average over BGRA pixels (a small copy of the image) that counts colorful,
    /// mid-bright pixels much more than grey, black or white ones. Null when there is nothing to count.
    /// </summary>
    public static uint? Dominant(ReadOnlySpan<byte> bgra)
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
        return Rgb(r / total, g / total, b / total);
    }

    /// <summary>A dark version for the pill, dark enough for white text on it.</summary>
    public static uint Background(uint color) => WithBrightness(color, 0.22, 0.85);

    /// <summary>A bright version for the level bars and the progress.</summary>
    public static uint Accent(uint color) => WithBrightness(color, 0.88, 1.15);

    /// <summary>Sets the color's HSV brightness to <paramref name="value"/> and scales its saturation (at most 1).</summary>
    private static uint WithBrightness(uint color, double value, double saturationScale)
    {
        double r = (color >> 16 & 0xFF) / 255.0, g = (color >> 8 & 0xFF) / 255.0, b = (color & 0xFF) / 255.0;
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

    private static uint FromHsv(double hue, double saturation, double value)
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
        return Rgb(r + m, g + m, b + m);
    }

    private static uint Rgb(double r, double g, double b) =>
        0xFF000000u | (uint)Math.Round(Math.Clamp(r, 0, 1) * 255) << 16 | (uint)Math.Round(Math.Clamp(g, 0, 1) * 255) << 8 | (uint)Math.Round(Math.Clamp(b, 0, 1) * 255);
}
