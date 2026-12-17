using DockHub.Core.Design;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DockHub.UI.Design;

/// <summary>The design tokens (DockHub.Core.Design) as WinUI colors and brushes. Brushes are shared and cached per color.</summary>
public static class Brushes
{
    private static readonly Dictionary<uint, SolidColorBrush> Cache = [];

    public static Color ToColor(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    /// <summary>One brush per color, made on the UI thread and reused.</summary>
    public static SolidColorBrush Of(uint argb)
    {
        if (!Cache.TryGetValue(argb, out var brush))
        {
            brush = new SolidColorBrush(ToColor(argb));
            Cache[argb] = brush;
        }
        return brush;
    }
}
