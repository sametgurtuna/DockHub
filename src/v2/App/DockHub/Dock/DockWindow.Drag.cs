using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace DockHub.Dock;

/// <summary>
/// Dragging on the dock, as in 1.x: a file, folder or shortcut dropped on the bar is pinned where it lands, and an
/// item dragged along the bar moves there (the others make room). Items pinned to the end stay among themselves.
/// </summary>
internal sealed partial class DockWindow
{
    /// <summary>How far the pointer goes before a press becomes a drag, in DIP.</summary>
    private const double DragThreshold = 8;

    private DockItemView? _pressed;
    private double _pressedAt;
    private DockItemView? _dragged;
    private List<DockItemView>? _dragOrder;
    private bool _dragEndedTap;

    private void HookDrag()
    {
        // Files are pinned on the dock; the top bar holds widgets only.
        _hitArea.AllowDrop = !IsBar;
        _hitArea.DragOver += (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.AcceptedOperation = DataPackageOperation.Link;
            e.DragUIOverride.Caption = Strings.PinToDock;
            Hover(MainOf(e.GetPosition(_root)));
        };
        _hitArea.DragLeave += (_, _) => EndHover();
        _hitArea.Drop += OnDrop;

        _hitArea.PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(_root);
            if (!point.Properties.IsLeftButtonPressed) return;
            _pressedAt = MainOf(point.Position);
            _pressed = ItemAt(_pressedAt) is { Node: not null } item && item.Kind != ItemKind.Running ? item : null;
        };
        _hitArea.PointerMoved += (_, e) =>
        {
            if (_pressed is null) return;
            double main = MainOf(e.GetCurrentPoint(_root).Position);
            if (_dragged is null)
            {
                if (Math.Abs(main - _pressedAt) < DragThreshold) return;
                if (!e.GetCurrentPoint(_root).Properties.IsLeftButtonPressed)
                {
                    _pressed = null;
                    return;
                }
                StartDrag(_pressed);
                _hitArea.CapturePointer(e.Pointer);
            }
            DragTo(main);
        };
        _hitArea.PointerReleased += (_, e) =>
        {
            _pressed = null;
            if (_dragged is null) return;
            _hitArea.ReleasePointerCapture(e.Pointer);
            EndDrag(commit: true);
        };
        _hitArea.PointerCaptureLost += (_, _) =>
        {
            _pressed = null;
            if (_dragged is not null) EndDrag(commit: true);
        };
    }

    /// <summary>A tap that ends a drag isn't a click.</summary>
    private bool TakeDragTap()
    {
        bool was = _dragEndedTap;
        _dragEndedTap = false;
        return was;
    }

    // ---------------------------------------------------------------- Moving an item

    private void StartDrag(DockItemView item)
    {
        _dragged = item;
        _dragOrder = [.. _items];
        HideLabel();
        HidePreview();
    }

    /// <summary>The dragged item follows the pointer; it takes the place of the neighbors it passes in its section.</summary>
    private void DragTo(double main)
    {
        if (_dragged is not { } item || _dragOrder is not { } order) return;
        if (!_items.Contains(item))
        {
            EndDrag(commit: false);
            return;
        }
        var section = order.Where(i => SameSection(i, item)).ToList();
        int from = section.IndexOf(item);
        int to = 0;
        foreach (var other in section)
        {
            if (ReferenceEquals(other, item)) continue;
            if (main > other.Pos.Target + other.Length / 2) to++;
        }
        if (to != from)
        {
            section.RemoveAt(from);
            section.Insert(to, item);
            // The section's places in the whole order are filled with its items in their new order.
            int next = 0;
            for (int i = 0; i < order.Count; i++)
                if (SameSection(order[i], item)) order[i] = section[next++];
            Relayout(snap: false);
        }
        item.Pos.Target = main - item.Length / 2;
        item.Pos.Snap();
        if (!_loop.Running) ApplyFrame();
        Animate();
    }

    private static bool SameSection(DockItemView candidate, DockItemView dragged) =>
        candidate.Node is { } node && candidate.Kind != ItemKind.Running && dragged.Node is { } d && node.PinnedEnd == d.PinnedEnd;

    private void EndDrag(bool commit)
    {
        var item = _dragged;
        var order = _dragOrder;
        _dragged = null;
        _dragOrder = null;
        _dragEndedTap = true;
        if (item is null) return;
        bool moved = false;
        if (commit && order is not null && item.Node is { } node)
        {
            var section = order.Where(i => SameSection(i, item)).ToList();
            int at = section.IndexOf(item);
            string? before = at + 1 < section.Count ? section[at + 1].Node!.Id : null;
            string? after = at > 0 ? section[at - 1].Node!.Id : null;
            moved = Shared.MoveItem(node.Id, before, after);
            if (moved) Log.Info("item moved on the dock");
        }
        if (!moved) Relayout(snap: false);
        // The tap that may follow the release is dropped a moment later if it doesn't come.
        _ui.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _dragEndedTap = false);
    }

    /// <summary>The order Relayout places items in: while dragging, the order the drag made.</summary>
    private IReadOnlyList<DockItemView> LayoutOrder => _dragOrder is { } order && order.Count == _items.Count ? order : _items;

    // ---------------------------------------------------------------- Dropping files

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var deferral = e.GetDeferral();
        double main = MainOf(e.GetPosition(_root));
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            PinPaths(items.Select(i => i.Path).Where(p => !string.IsNullOrWhiteSpace(p)).ToList(), main);
        }
        catch (Exception ex)
        {
            Log.Error("drop", ex);
        }
        finally
        {
            deferral.Complete();
            EndHover();
        }
    }

    /// <summary>Pins files where they were dropped; one already pinned hops instead of being pinned twice.</summary>
    public void PinPaths(IReadOnlyList<string> paths, double main)
    {
        string? before = PinBefore(main);
        var pinned = Shared.Items.Where(n => n.Kind == DockItemKind.App && n.Path is not null).Select(n => n.Path!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int added = 0;
        foreach (string path in paths)
        {
            if (pinned.Contains(path))
            {
                if (_items.FirstOrDefault(i => i.Node?.Path is { } p && string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) is { } item) Hop(item, 1);
                continue;
            }
            Shared.AddItemBefore(DockItemNode.App(path), before);
            pinned.Add(path);
            added++;
        }
        if (added > 0) Log.Info($"pinned {added} dropped item(s)");
    }

    /// <summary>The pinned item a drop at this place goes before (null: after all of the dock's own items).</summary>
    private string? PinBefore(double main)
    {
        foreach (var item in _items)
        {
            if (double.IsNaN(item.Pos.Value) || item.Node is null || item.Node.PinnedEnd) continue;
            if (item.Pos.Value + item.Offset + item.Length / 2 > main) return item.Node.Id;
        }
        return null;
    }
}
