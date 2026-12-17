using Microsoft.UI.Xaml;
using Windows.UI;

namespace DockHub.Spike;

/// <summary>The spike's colors. A stand-in for 2.0's design tokens (Faz 2).</summary>
internal static class Theme
{
    public static bool IsDark => Application.Current.RequestedTheme == ApplicationTheme.Dark;

    public static Color Text => IsDark ? Color.FromArgb(255, 245, 245, 247) : Color.FromArgb(255, 28, 28, 30);
    public static Color TextDim => IsDark ? Color.FromArgb(166, 245, 245, 247) : Color.FromArgb(150, 28, 28, 30);
    public static Color Accent => Color.FromArgb(255, 64, 156, 255);
    public static Color Track => IsDark ? Color.FromArgb(56, 255, 255, 255) : Color.FromArgb(40, 0, 0, 0);

    /// <summary>Drawn over the glass; on its own (Color mode) it is the whole bar.</summary>
    public static Color Tint(GlassMode mode) => (IsDark, mode) switch
    {
        (true, GlassMode.Color) => Color.FromArgb(225, 30, 30, 34),
        (false, GlassMode.Color) => Color.FromArgb(225, 246, 246, 248),
        (true, _) => Color.FromArgb(70, 20, 20, 24),
        (false, _) => Color.FromArgb(90, 255, 255, 255),
    };

    public static Color Rim => IsDark ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(110, 255, 255, 255);

    /// <summary>AABBGGRR for the 1.x accent blur.</summary>
    public static uint AccentGradient => IsDark ? 0x60181818u : 0x60F4F4F4u;
}
