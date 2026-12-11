using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using CustomDock.Core;

namespace CustomDock.Notch;

/// <summary>
/// The lit rim of Liquid Glass on a pill whose shape is a clip (the notch, the volume indicator): a thin stroke along
/// the same geometry, so it follows every spring of the shape. Shown only with the material on.
/// </summary>
internal static class LiquidRim
{
    public static Path For(Geometry shape)
    {
        var rim = new Path
        {
            Data = shape,
            StrokeThickness = 1.2,
            IsHitTestVisible = false,
            SnapsToDevicePixels = false,
        };
        rim.SetResourceReference(Shape.StrokeProperty, "LiquidRimBrush");
        Update(rim);
        return rim;
    }

    public static void Update(Path rim) => rim.Visibility = ThemeManager.IsLiquid ? Visibility.Visible : Visibility.Collapsed;
}
