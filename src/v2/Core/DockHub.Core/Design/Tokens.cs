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

    /// <summary>This palette with another accent color (the user's choice or Windows').</summary>
    public Palette WithAccent(uint accent) => this with { Accent = 0xFF000000 | accent };

    /// <summary>A theme's glass color on every glass and surface; how strongly each one covers stays the design's.</summary>
    public Palette WithTint(uint? tint)
    {
        if (tint is not { } color) return this;
        uint Colored(uint own) => (own & 0xFF000000) | (color & 0x00FFFFFF);
        return this with { GlassTint = Colored(GlassTint), SolidTint = Colored(SolidTint), Surface = Colored(Surface) };
    }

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

/// <summary>How much things move: everything, fades only, or nothing (Windows' animation setting and DockHub's own).</summary>
public enum MotionLevel { Full, Reduced, Off }

/// <summary>Spacing steps in DIP: every gap and padding is one of these.</summary>
public static class Spacing
{
    public const double XS = 4;
    public const double S = 8;
    public const double M = 12;
    public const double L = 16;
    public const double XL = 24;
}

/// <summary>A cubic Bezier curve for an animation (CSS's cubic-bezier).</summary>
public readonly record struct Ease(float X1, float Y1, float X2, float Y2);

/// <summary>
/// One motion system for every surface: how long things take and how they move. Panels appear with
/// <see cref="Enter"/> over <see cref="Normal"/>, leave faster with <see cref="Exit"/>; a reduced-motion user gets
/// fades only, and "off" gets no animation (<see cref="DurationFor"/>).
/// </summary>
public static class MotionSpec
{
    public static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(120);
    public static readonly TimeSpan Normal = TimeSpan.FromMilliseconds(200);
    public static readonly TimeSpan Slow = TimeSpan.FromMilliseconds(320);

    /// <summary>Things coming in: fast start, soft landing.</summary>
    public static readonly Ease Enter = new(0.2f, 0.9f, 0.3f, 1f);

    /// <summary>Things going away: soft start, quick end.</summary>
    public static readonly Ease Exit = new(0.6f, 0f, 0.8f, 0.2f);

    /// <summary>Something moving from one place to another.</summary>
    public static readonly Ease Move = new(0.4f, 0f, 0.2f, 1f);

    /// <summary>How far a panel travels as it appears, in DIP, and how small it starts.</summary>
    public const float Travel = 16;

    public const float StartScale = 0.96f;

    /// <summary>A movement's duration at the user's motion level: none when off; a fade only (no travel) when reduced.</summary>
    public static TimeSpan DurationFor(TimeSpan duration, MotionLevel level, bool movement) => level switch
    {
        MotionLevel.Off => TimeSpan.Zero,
        MotionLevel.Reduced when movement => TimeSpan.Zero,
        _ => duration,
    };
}

/// <summary>Shadows, by how high a surface sits: the dock and panels float, menus float higher.</summary>
public readonly record struct Shadow(float Blur, float OffsetY, float Opacity);

public static class Elevation
{
    public static readonly Shadow Flat = new(0, 0, 0);
    public static readonly Shadow Raised = new(8, 2, 0.18f);
    public static readonly Shadow Floating = new(24, 8, 0.28f);
    public static readonly Shadow Overlay = new(40, 16, 0.36f);
}

/// <summary>
/// The accent color: 1.x's "themeAccent" (#RRGGBB), empty to follow Windows' accent color. The choices offered are
/// DockHub's own set; any #RRGGBB 1.x or a theme wrote is kept as it is.
/// </summary>
public static class Accents
{
    public static readonly (string Name, uint Dark, uint Light)[] Choices =
    [
        ("blue", 0xFF5B8CFF, 0xFF2F6BFF),
        ("purple", 0xFFA78BFA, 0xFF7C4DFF),
        ("pink", 0xFFFF7EB6, 0xFFD6336C),
        ("red", 0xFFFF6B6B, 0xFFD93C3C),
        ("orange", 0xFFFFA654, 0xFFE8590C),
        ("yellow", 0xFFFFD43B, 0xFFB08800),
        ("green", 0xFF4CD58A, 0xFF1E9E5A),
        ("teal", 0xFF3BC9DB, 0xFF0C8599),
        ("graphite", 0xFFADB5BD, 0xFF495057),
    ];

    /// <summary>"#RRGGBB" (or "RRGGBB") as an opaque color; null when it isn't one.</summary>
    public static uint? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string hex = text.Trim().TrimStart('#');
        return hex.Length == 6 && uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out uint rgb) ? 0xFF000000 | rgb : null;
    }

    public static string Format(uint color) => "#" + (color & 0xFFFFFF).ToString("X6");

    /// <summary>The choice's color for the theme: a set color's own shade, else the color itself.</summary>
    public static uint ForTheme(uint color, bool dark)
    {
        foreach (var (_, d, l) in Choices)
            if ((d & 0xFFFFFF) == (color & 0xFFFFFF) || (l & 0xFFFFFF) == (color & 0xFFFFFF)) return dark ? d : l;
        return 0xFF000000 | color;
    }

    /// <summary>The choice a stored color is, by name; null for one of 1.x's own colors.</summary>
    public static string? NameOf(uint color) =>
        Choices.FirstOrDefault(c => (c.Dark & 0xFFFFFF) == (color & 0xFFFFFF) || (c.Light & 0xFFFFFF) == (color & 0xFFFFFF)).Name;

    /// <summary>White text on the color while its WCAG contrast is good enough, else near-black.</summary>
    public static uint TextOn(uint color)
    {
        double Channel(int shift)
        {
            double c = ((color >> shift) & 0xFF) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        double luminance = 0.2126 * Channel(16) + 0.7152 * Channel(8) + 0.0722 * Channel(0);
        double onWhite = 1.05 / (luminance + 0.05), onBlack = (luminance + 0.05) / 0.05;
        // White while it reads well (button text is short and bold), as accent buttons usually are.
        return onWhite >= 3.5 || onWhite >= onBlack ? 0xFFFFFFFF : 0xFF1C1C1E;
    }
}

/// <summary>
/// DockHub's icon set: every glyph by name, so the same thing has the same icon everywhere (Segoe Fluent Icons
/// code points, which Windows 11 has built in).
/// </summary>
public static class Glyphs
{
    public const string FontFamily = "Segoe Fluent Icons, Segoe MDL2 Assets";

    public const string Start = "\uE8FC";
    public const string Search = "\uE721";
    public const string Settings = "\uE713";
    public const string Dock = "\uE8A9";
    public const string Items = "\uE71D";
    public const string Look = "\uE790";
    public const string Keyboard = "\uE765";
    public const string Focus = "\uE71C";
    public const string Windows = "\uE737";
    public const string Automation = "\uE945";
    public const string Info = "\uE946";
    public const string Assistant = "\uE99A";
    public const string Wifi = "\uE701";
    public const string Bluetooth = "\uE702";
    public const string DarkMode = "\uE793";
    public const string Volume = "\uE767";
    public const string Mute = "\uE74F";
    public const string Brightness = "\uE706";
    public const string Battery = "\uE83F";
    public const string Lock = "\uE72E";
    public const string Sleep = "\uE708";
    public const string Power = "\uE7E8";
    public const string Restart = "\uE777";
    public const string SignOut = "\uF3B1";
    public const string User = "\uE77B";
    public const string Pin = "\uE718";
    public const string Unpin = "\uE77A";
    public const string Add = "\uE710";
    public const string Remove = "\uE74D";
    public const string Up = "\uE70E";
    public const string Down = "\uE70D";
    public const string Calculator = "\uE8EF";
    public const string Convert = "\uE8AB";
    public const string Command = "\uE756";
    public const string Web = "\uE774";
    public const string File = "\uE8A5";
    public const string Folder = "\uE8B7";
    public const string Screenshot = "\uF7ED";
    public const string Play = "\uE768";
    public const string Pause = "\uE769";
    public const string Next = "\uE893";
    public const string Previous = "\uE892";
    public const string Check = "\uE73E";
    public const string Close = "\uE711";
    public const string System = "\uE770";
    public const string WindowClose = "\uE8BB";
    public const string Note = "\uE70B";
    public const string Currency = "\uE8C7";
    public const string Microphone = "\uE720";
    public const string Phone = "\uE8EA";
    public const string Music = "\uE8D6";
    public const string ChevronLeft = "\uE76B";
    public const string ChevronRight = "\uE76C";
}
