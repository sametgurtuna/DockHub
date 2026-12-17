using DockHub.Core.Settings;

namespace DockHub.Core.Design;

/// <summary>
/// DockHub 2.0's design language in numbers: colors, type, corners and spacing. Every surface (the dock, panels,
/// widgets, and later the phone and the Mac) takes its look from here, so they look like one product. Colors are
/// 0xAARRGGBB; each platform turns them into its own color type.
/// </summary>
public sealed record Palette(
    uint Text,
    uint TextDim,
    uint TextFaint,
    uint Accent,
    uint Good,
    uint Warn,
    uint Bad,
    uint Track,
    uint Separator,
    uint GlassTint,
    uint SolidTint,
    uint Rim,
    uint Highlight,
    uint Surface,
    uint Indicator)
{
    /// <summary>Night: light text on dark, smoky glass.</summary>
    public static readonly Palette Dark = new(
        Text: 0xFFF5F5F7,
        TextDim: 0xA6F5F5F7,
        TextFaint: 0x66F5F5F7,
        Accent: 0xFF5B8CFF,
        Good: 0xFF4CD58A,
        Warn: 0xFFFFC145,
        Bad: 0xFFFF6B6B,
        Track: 0x38FFFFFF,
        Separator: 0x33FFFFFF,
        GlassTint: 0x461A1B20,
        SolidTint: 0xE61E1F24,
        Rim: 0x3CFFFFFF,
        Highlight: 0x1FFFFFFF,
        Surface: 0xF2202127,
        Indicator: 0xCCF5F5F7);

    /// <summary>Day: dark text on bright, milky glass.</summary>
    public static readonly Palette Light = new(
        Text: 0xFF1C1C1E,
        TextDim: 0x961C1C1E,
        TextFaint: 0x611C1C1E,
        Accent: 0xFF2F6BFF,
        Good: 0xFF1E9E5A,
        Warn: 0xFFC77C00,
        Bad: 0xFFD93C3C,
        Track: 0x28000000,
        Separator: 0x24000000,
        GlassTint: 0x5AFFFFFF,
        SolidTint: 0xE6F6F6F8,
        Rim: 0x6EFFFFFF,
        Highlight: 0x14000000,
        Surface: 0xF5FAFAFC,
        Indicator: 0xB31C1C1E);

    public static Palette For(bool dark) => dark ? Dark : Light;

    /// <summary>A widget's tone (protocol: default, dim, accent, good, warn, bad) as a color.</summary>
    public uint Tone(string? tone) => tone switch
    {
        "dim" => TextDim,
        "accent" => Accent,
        "good" => Good,
        "warn" => Warn,
        "bad" => Bad,
        _ => Text,
    };

    /// <summary>The glass tint with the user's tint opacity (1.x's setting, 0 to 1) applied to its alpha.</summary>
    public uint TintWith(double opacity, bool solid)
    {
        uint color = solid ? SolidTint : GlassTint;
        double baseAlpha = (color >> 24) / 255.0;
        // 0.55 (the default) keeps the designed alpha; 0 is clear, 1 twice as strong (capped).
        double alpha = Math.Clamp(baseAlpha * Math.Clamp(opacity, 0, 1) / 0.55, 0, solid ? 1 : 0.85);
        return ((uint)Math.Round(alpha * 255) << 24) | (color & 0x00FFFFFF);
    }
}

/// <summary>Type sizes in DIP, by the protocol's text styles.</summary>
public static class TypeRamp
{
    public const double Display = 22;
    public const double Title = 15;
    public const double Body = 13;
    public const double Caption = 11;

    public static double Size(string? style) => style switch
    {
        "display" => Display,
        "title" => Title,
        "caption" => Caption,
        _ => Body,
    };

    /// <summary>Semibold for display and title; regular otherwise.</summary>
    public static bool Strong(string? style) => style is "display" or "title";
}

/// <summary>Corner radii in DIP.</summary>
public static class Radius
{
    public const double Bar = 18;
    public const double Item = 10;
    public const double Panel = 14;
    public const double Small = 6;
}

/// <summary>The dock's measurements for a size setting, in DIP.</summary>
public sealed record DockMetrics(double Icon, double Pad, double Gap, double Corner, double Margin, double Magnify)
{
    /// <summary>How thick the bar is: an icon and padding on both sides.</summary>
    public double Thickness => Icon + 2 * Pad;

    /// <summary>A widget's height on the dock.</summary>
    public double WidgetHeight => Thickness - 2 * Math.Max(4, Pad - 2);

    /// <summary>Room above the bar while icons grow (only reserved while the pointer is on the dock).</summary>
    public double Headroom => Magnify > 0 ? Math.Ceiling(Icon * Magnify) + 10 : 0;

    public static DockMetrics For(DockSize size, DockLayout layout, double edgeMargin, double magnificationPercent)
    {
        double icon = size switch { DockSize.Medium => 48, DockSize.Large => 56, _ => 40 };
        double pad = size switch { DockSize.Medium => 9, DockSize.Large => 10, _ => 8 };
        bool floating = layout == DockLayout.Floating;
        return new DockMetrics(
            Icon: icon,
            Pad: pad,
            Gap: Math.Round(icon / 7),
            Corner: floating ? Radius.Bar * icon / 48 : 0,
            Margin: floating ? Math.Clamp(edgeMargin, 0, 64) : 0,
            Magnify: Math.Clamp(magnificationPercent, 0, 100) / 100);
    }
}
