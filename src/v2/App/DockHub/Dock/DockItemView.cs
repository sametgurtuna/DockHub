using DockHub.Core.Motion;
using DockHub.Core.Settings;
using DockHub.UI.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace DockHub.Dock;

internal enum ItemKind { Start, App, Group, Widget, Separator }

/// <summary>
/// One thing on the dock. Three nested elements, each moved by a different hand: the container is placed with
/// Translation (no layout pass), the inner part is scaled by the magnification, the content hops with a composition
/// animation that runs without the UI thread.
/// </summary>
internal sealed class DockItemView
{
    public DockItemView(string id, ItemKind kind, DockItemNode? node, FrameworkElement content)
    {
        Id = id;
        Kind = kind;
        Node = node;
        Content = content;
        ElementCompositionPreview.SetIsTranslationEnabled(content, true);
        Inner = new Grid();
        Inner.Children.Add(content);
        Container = new Grid { IsHitTestVisible = false, Opacity = 0 };
        Container.Children.Add(Inner);
    }

    public string Id { get; }
    public ItemKind Kind { get; }

    /// <summary>The item in config.json (null for the Start button).</summary>
    public DockItemNode? Node { get; }

    public Grid Container { get; }
    public Grid Inner { get; }
    public FrameworkElement Content { get; private set; }
    public WidgetView? Widget { get; set; }

    /// <summary>Along the bar, and out from the edge, in DIP.</summary>
    public double Length { get; set; }
    public double Depth { get; set; }

    /// <summary>Where it rests along the bar (its left or top edge, unmagnified), and how visible it is.</summary>
    public Spring Pos = new(double.NaN);
    public Spring Opacity = new(0) { Target = 1 };

    // Worked out each frame by the magnification.
    public double Scale = 1;
    public double Offset;

    public bool Magnifies => Kind is ItemKind.App or ItemKind.Start or ItemKind.Group;

    /// <summary>A widget the host stopped for errors, or that has no view yet, is shown dimmed.</summary>
    public bool Dimmed { get; set; }

    public void Replace(FrameworkElement content)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(content, true);
        Inner.Children.Clear();
        Inner.Children.Add(content);
        Content = content;
    }

    public override string ToString() => $"{Kind} {Id}";
}
