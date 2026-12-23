using DockHub.Core.Settings;

namespace DockHub.Core.Desktop;

/// <summary>Desktop widgets in config.json: which there are, and joining, leaving and moving between the dock and the desktop, with 1.x's fields.</summary>
public static class DesktopStacks
{
    public static bool IsOnDesktop(DockItemNode item) =>
        item.Kind == DockItemKind.Widget && string.Equals(item.Surface, WidgetPlacement.DesktopSurface, StringComparison.OrdinalIgnoreCase);

    /// <summary>The cards of the desktop: a widget alone, or the widgets of a stack (a stack of one is no stack).</summary>
    public static IReadOnlyList<IReadOnlyList<DockItemNode>> Cards(IEnumerable<DockItemNode> items) =>
        items.Where(IsOnDesktop).GroupBy(i => i.StackId is { Length: > 0 } stack ? "stack:" + stack : i.Id).Select(g => (IReadOnlyList<DockItemNode>)g.ToList()).ToList();

    public static IReadOnlyList<DockItemNode> Members(IEnumerable<DockItemNode> items, DockItemNode item) =>
        item.StackId is { Length: > 0 } id ? items.Where(i => IsOnDesktop(i) && i.StackId == id).ToList() : new[] { item };

    /// <summary>Puts a widget on the desktop: a medium card in the first free spot of a display (null: the dock's).</summary>
    public static void ToDesktop(DockItemNode item, string? display)
    {
        item.Surface = WidgetPlacement.DesktopSurface;
        item.Display = display;
        item.DesktopX = item.DesktopY = null;
        item.DesktopSize ??= DesktopCells.Format(DesktopSize.Medium);
    }

    public static void ToDock(IEnumerable<DockItemNode> items, DockItemNode item)
    {
        Leave(items, item);
        item.Surface = null;
        item.Display = null;
    }

    /// <summary><paramref name="item"/> goes onto the card of <paramref name="target"/>, in front.</summary>
    public static void Join(IEnumerable<DockItemNode> items, DockItemNode item, DockItemNode target)
    {
        var all = items.ToList();
        if (item.Id == target.Id || (item.StackId is not null && item.StackId == target.StackId)) return;
        Leave(all, item);
        string id = target.StackId ?? DockItemNode.NewId();
        target.StackId = id;
        target.DesktopSize ??= DesktopCells.Format(DesktopSize.Medium);
        var members = Members(all, target);
        bool smart = members.Any(m => m.StackSmart);
        foreach (var member in members) member.StackFront = false;
        item.StackId = id;
        item.StackFront = true;
        item.StackSmart = smart;
        item.Surface = WidgetPlacement.DesktopSurface;
        item.Display = target.Display;
        item.DesktopX = target.DesktopX;
        item.DesktopY = target.DesktopY;
        item.DesktopSize = target.DesktopSize;
    }

    /// <summary>Takes a widget out of its stack, to the first free spot; the stack goes when one widget is left in it.</summary>
    public static void Leave(IEnumerable<DockItemNode> items, DockItemNode item)
    {
        if (item.StackId is null) return;
        var rest = Members(items, item).Where(m => m.Id != item.Id).ToList();
        Clear(item);
        item.DesktopX = item.DesktopY = null;
        if (rest.Count == 1) Clear(rest[0]);
        else if (rest.Count > 1 && !rest.Any(m => m.StackFront)) rest[0].StackFront = true;

        static void Clear(DockItemNode i)
        {
            i.StackId = null;
            i.StackFront = i.StackSmart = false;
        }
    }
}
