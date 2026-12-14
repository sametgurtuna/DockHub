using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace CustomDock.Dock;

/// <summary>Common drag initiator for reordering dock items via drag and drop.</summary>
public static class DockDragHelper
{
    public const string ItemFormat = "DockHub.ItemId";
    public const string RunningAppFormat = "DockHub.AppKey";
    /// <summary>A widget dragged from the gallery: its type and layout (see <see cref="NewWidgetDrag"/>).</summary>
    public const string NewWidgetFormat = "DockHub.NewWidget";

    private static FrameworkElement? _source;
    private static Point _start;

    /// <summary>True immediately after drag ends; click handlers use this to suppress click.</summary>
    public static bool JustDragged { get; private set; }

    public static event Action<bool>? DraggingChanged;

    /// <summary>
    /// Drag data carrying only a string (an item id or app key). Other objects would have to be serialized when a
    /// drag leaves the process, and .NET no longer has the BinaryFormatter that did it.
    /// </summary>
    public static DataObject StringData(string format, string value) => new(format, value);

    /// <summary>A new dock item for a widget dragged from the gallery (<see cref="NewWidgetFormat"/>), or null.</summary>
    public static Core.DockItem? NewWidgetItem(IDataObject data)
    {
        if (NewWidgetDrag.Decode(ReadString(data, NewWidgetFormat)) is not { } widget
            || Widgets.WidgetRegistry.Find(widget.WidgetId) is not { } descriptor)
            return null;
        return Core.DockItem.ForWidget(descriptor.Id, descriptor.Variants.Any(v => v.Id == widget.Variant) ? widget.Variant : null);
    }

    /// <summary>The string <see cref="StringData"/> put in <paramref name="data"/>, or null.</summary>
    public static string? ReadString(IDataObject data, string format) =>
        data.GetDataPresent(format) ? data.GetData(format) as string : null;

    /// <param name="takeOver">
    /// Asked when the drag starts, with the mouse event: true when the element moves the item itself (a desktop widget
    /// follows the pointer live) and no drag and drop is needed.
    /// </param>
    public static void Attach(FrameworkElement element, Func<DataObject?> dataFactory, Func<MouseEventArgs, bool>? takeOver = null)
    {
        element.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (IsInsideInteractive(e.OriginalSource as DependencyObject, element))
            {
                _source = null;
                return;
            }
            _source = element;
            _start = e.GetPosition(element);
        };

        element.PreviewMouseLeftButtonUp += (_, _) => _source = null;

        element.PreviewMouseMove += (_, e) =>
        {
            if (!ReferenceEquals(_source, element) || e.LeftButton != MouseButtonState.Pressed) return;
            var delta = e.GetPosition(element) - _start;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance * 2.5 &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance * 2.5)
                return;

            _source = null;
            if (takeOver?.Invoke(e) == true)
            {
                e.Handled = true;
                return;
            }
            var data = dataFactory();
            if (data is null) return;
            Run(element, data);
        };
    }

    /// <summary>A drag and drop of <paramref name="data"/> from <paramref name="element"/>, as from the dock (it returns when dropped).</summary>
    public static void Run(FrameworkElement element, DataObject data)
    {
        JustDragged = true;
        DraggingChanged?.Invoke(true);
        try
        {
            DragDrop.DoDragDrop(element, data, DragDropEffects.Move);
        }
        finally
        {
            DraggingChanged?.Invoke(false);
            element.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => JustDragged = false);
        }
    }

    /// <summary>A move that wasn't a drag and drop (a desktop widget moved live): the click that ends it opens nothing.</summary>
    public static void MarkDragged(Dispatcher dispatcher)
    {
        JustDragged = true;
        dispatcher.BeginInvoke(DispatcherPriority.Input, () => JustDragged = false);
    }

    private static bool IsInsideInteractive(DependencyObject? source, FrameworkElement root)
    {
        for (var d = source; d is not null && !ReferenceEquals(d, root); d = VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d))
        {
            if (d is TextBoxBase or Slider or ScrollBar) return true;
        }
        return false;
    }
}
