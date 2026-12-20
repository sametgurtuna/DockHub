using DockHub.Core.Design;

namespace DockHub.Core.Media;

/// <summary>
/// The colors of the notch and the side indicator, by the notch's style: a black pill (1.x's look), the album cover's
/// colors, or the dock's theme. The black and cover pills are dark whatever the theme, so they use the dark palette's
/// text. Their accent is 1.x's green, the cover's own, or the accent the user chose (in its dark shade).
/// </summary>
public static class NotchPalette
{
    public const uint BlackPill = 0xFF0E0F12, Green = 0xFF63E68A;

    public static Palette For(NotchStyle style, Palette dock, uint? coverColor, uint? chosenAccent)
    {
        if (style == NotchStyle.Theme) return dock with { Surface = dock.Surface | 0xFF000000 };
        var pill = Palette.Dark with
        {
            Text = 0xFFFFFFFF,
            TextDim = 0xFFA6ADB7,
            TextFaint = 0x40FFFFFF,
            Highlight = 0x22FFFFFF,
            Surface = BlackPill,
            Accent = chosenAccent is { } chosen ? Accents.ForTheme(chosen, dark: true) : Green,
        };
        return style == NotchStyle.CoverColor && coverColor is { } color
            ? pill with { Surface = CoverColors.Background(color), Accent = CoverColors.Accent(color) }
            : pill;
    }
}
