using DockHub.Core.Motion;
using DockHub.Core.Settings;
using DockHub.UI.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace DockHub.Dock;

/// <summary>Running: an app with windows and no pin. Tray: another app's notification area icon; TrayMore: the arrow to the rest.</summary>
internal enum ItemKind { Start, App, Group, Widget, Separator, Running, Clock, ControlCenter, Tray, TrayMore }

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

    /// <summary>The card around a widget.</summary>
    public Border? Card { get; set; }

    /// <summary>The thin line after it in the Seamless style.</summary>
    public Border? Divider { get; set; }

    /// <summary>An HTML widget's page, instead of <see cref="Widget"/>.</summary>
    public DockHub.Web.WebWidgetView? Web { get; set; }

    /// <summary>The app of a <see cref="ItemKind.Running"/> item.</summary>
    public DockHub.Core.Apps.RunningApp? App { get; set; }

    /// <summary>The one window it stands for when buttons aren't combined; 0 stands for all of the app's.</summary>
    public nint Window { get; set; }

    /// <summary>Its window's title beside the icon.</summary>
    public Microsoft.UI.Xaml.Controls.TextBlock? TitleText { get; set; }

    /// <summary>The running mark beside the icon, and what it was drawn for.</summary>
    public FrameworkElement? Indicator { get; set; }
    public string? IndicatorLook { get; set; }

    /// <summary>The count or dot on the icon (from the app's window titles), and what it was drawn for.</summary>
    public FrameworkElement? Badge { get; set; }
    public string? BadgeLook { get; set; }

    /// <summary>Along the bar, and out from the edge, in DIP.</summary>
    public double Length { get; set; }
    public double Depth { get; set; }

    /// <summary>Where it rests along the bar (its left or top edge, unmagnified), and how visible it is.</summary>
    public Spring Pos = new(double.NaN);
    public Spring Opacity = new(0) { Target = 1 };

    // Worked out each frame by the magnification.
    public double Scale = 1;
    public double Offset;

    public bool Magnifies => TitleText is null && Kind is ItemKind.App or ItemKind.Start or ItemKind.Group or ItemKind.Running;

    /// <summary>The tray icons, and the top bar's clock and control center button, at the far end of a full-width bar.</summary>
    public bool AtEnd => Kind is ItemKind.Clock or ItemKind.ControlCenter or ItemKind.Tray or ItemKind.TrayMore;

    /// <summary>A widget the host stopped for errors, or that has no view yet, is shown dimmed.</summary>
    public bool Dimmed { get; set; }

    public void Replace(FrameworkElement content)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(content, true);
        Inner.Children.Clear();
        Inner.Children.Add(content);
        if (Divider is not null) Inner.Children.Add(Divider);
        Content = content;
    }

    public override string ToString() => $"{Kind} {Id}";
}
