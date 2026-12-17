using Microsoft.UI.Xaml.Controls;

namespace DockHub.Spike;

internal enum DockItemKind { App, Separator, Widget }

/// <summary>
/// One thing on the dock. Three nested elements, each moved by a different hand: the container is placed with
/// Translation (no layout pass), the inner part is scaled by the magnification, the content bounces with a
/// composition animation that runs without the UI thread.
/// </summary>
internal sealed class DockItem
{
    public required string Id { get; init; }
    public required DockItemKind Kind { get; init; }
    public required double Width { get; set; }
    public required double Height { get; init; }
    public required Grid Container { get; init; }
    public required Grid Inner { get; init; }
    public string? Path { get; init; }

    public bool Magnifies => Kind == DockItemKind.App;

    /// <summary>Shown left edge in stage coordinates; follows TargetX on a spring.</summary>
    public double X = double.NaN;
    public double TargetX;
    public double Opacity;
    public double TargetOpacity = 1;

    // Worked out each frame by the magnification.
    public double Scale = 1;
    public double Offset;
}
