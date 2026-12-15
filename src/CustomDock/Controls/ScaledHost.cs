using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CustomDock.Core;

namespace CustomDock.Controls;

/// <summary>
/// Shows content at its own size, scaled up (at most <see cref="DesktopCells.MaxScale"/>) or down to fill the space
/// and centered: a dock widget in a small or medium desktop card. A layout transform, so text stays sharp and clicks
/// land where they are drawn.
/// </summary>
public sealed class ScaledHost : FrameworkElement
{
    private readonly Border _inner = new();
    private readonly ScaleTransform _scale = new();

    public ScaledHost()
    {
        _inner.LayoutTransform = _scale;
        _inner.HorizontalAlignment = HorizontalAlignment.Center;
        _inner.VerticalAlignment = VerticalAlignment.Center;
        AddVisualChild(_inner);
        AddLogicalChild(_inner);
    }

    public UIElement? Child
    {
        get => _inner.Child;
        set => _inner.Child = value;
    }

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) => _inner;

    protected override System.Collections.IEnumerator LogicalChildren => new[] { _inner }.GetEnumerator();

    protected override Size MeasureOverride(Size available)
    {
        if (_inner.Child is not { } child) return new Size(0, 0);
        child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var natural = child.DesiredSize;
        double scale = double.IsInfinity(available.Width) || double.IsInfinity(available.Height)
            ? 1
            : DesktopCells.Fit(natural.Width, natural.Height, available.Width, available.Height);
        if (Math.Abs(_scale.ScaleX - scale) > 0.001)
        {
            _scale.ScaleX = scale;
            _scale.ScaleY = scale;
        }
        _inner.Measure(available);
        return new Size(double.IsInfinity(available.Width) ? _inner.DesiredSize.Width : available.Width,
            double.IsInfinity(available.Height) ? _inner.DesiredSize.Height : available.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var size = _inner.DesiredSize;
        _inner.Arrange(new Rect((final.Width - size.Width) / 2, (final.Height - size.Height) / 2, size.Width, size.Height));
        return final;
    }
}
