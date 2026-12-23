using DockHub.Core.Apps;
using DockHub.Core.Diagnostics;
using DockHub.Core.Motion;
using Microsoft.UI.Dispatching;
using Windows.Graphics;

namespace DockHub.Dock;

/// <summary>
/// Resting the pointer on a running app shows its windows as live pictures beyond the dock (<see cref="PreviewWindow"/>).
/// Moving to another running app switches at once; leaving both the dock and the preview hides it a moment later,
/// so the pointer can cross the gap between them.
/// </summary>
internal sealed partial class DockWindow
{
    private static readonly TimeSpan PreviewAfter = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan PreviewHideAfter = TimeSpan.FromMilliseconds(280);

    private PreviewWindow? _preview;
    private DispatcherQueueTimer? _previewTimer;
    private DockItemView? _previewFor;
    private DockItemView? _previewNext;

    private bool PreviewShown => _preview is { Shown: true };

    /// <summary>The pointer is over this item (or none).</summary>
    private void UpdatePreview(DockItemView? item)
    {
        var app = item is null || _dragged is not null || _hidden ? null : RunningOf(item);
        if (app is null || app.Windows.Count == 0)
        {
            _previewNext = null;
            if (PreviewShown) LaterPreview(PreviewHideAfter, null);
            else _previewTimer?.Stop();
            return;
        }
        if (PreviewShown)
        {
            _previewTimer?.Stop();
            if (!ReferenceEquals(item, _previewFor)) ShowPreview(item!);
            return;
        }
        if (ReferenceEquals(item, _previewNext) && _previewTimer is { IsRunning: true }) return;
        _previewNext = item;
        LaterPreview(PreviewAfter, item);
    }

    /// <summary>After a while: shows the preview for the item (if the pointer is still on it), or hides it (null).</summary>
    private void LaterPreview(TimeSpan after, DockItemView? item)
    {
        if (_previewTimer is null)
        {
            _previewTimer = _ui.CreateTimer();
            _previewTimer.IsRepeating = false;
            _previewTimer.Tick += (_, _) =>
            {
                if (_previewNext is { } next)
                {
                    if (_pointerOver && ReferenceEquals(ItemAt(_pointer), next)) ShowPreview(next);
                }
                else if (_preview is { HasPointer: false } && !(_pointerOver && ItemAt(_pointer) is { } under && RunningOf(under) is { Windows.Count: > 0 }))
                {
                    HidePreview();
                }
            };
        }
        _previewNext = item;
        _previewTimer.Stop();
        _previewTimer.Interval = after;
        _previewTimer.Start();
    }

    private void ShowPreview(DockItemView item)
    {
        if (RunningOf(item) is not { Windows.Count: > 0 } app || double.IsNaN(item.Pos.Value)) return;
        try
        {
            if (_preview is null)
            {
                _preview = new PreviewWindow();
                _preview.PointerEntered += () => _previewTimer?.Stop();
                _preview.PointerLeft += () => LaterPreview(PreviewHideAfter, null);
                _preview.Used += OnPreviewUsed;
            }
            HideLabel();
            _previewFor = item;
            _previewNext = null;
            _preview.PeekEnabled = Shared.PreviewPeek;
            _preview.Show(app, Edge, PreviewTip(item), Display.OuterBounds, _palette);
        }
        catch (Exception e)
        {
            Log.Error("window preview", e);
            HidePreview();
        }
    }

    public void HidePreview()
    {
        bool shown = PreviewShown;
        _previewTimer?.Stop();
        _previewNext = null;
        _previewFor = null;
        _preview?.Hide();
        // Only a preview that was there held the dock: called with none, it would put the hiding off again and again.
        if (shown && AutoHides && !_pointerOver) ScheduleHide(HideAfter);
    }

    private void OnPreviewUsed(nint handle, bool closed)
    {
        if (!closed)
        {
            if (_previewFor is { } item) Hop(item, 1);
            HidePreview();
            QueueRunning();
            return;
        }
        // The window may ask first (unsaved work): its card goes when the window does, at the next refresh.
        QueueRunning();
    }

    /// <summary>The window list changed while the preview is up: the cards follow.</summary>
    private void RefreshPreview()
    {
        if (!PreviewShown || _previewFor is not { } item) return;
        if (!_items.Contains(item) || RunningOf(item) is not { Windows.Count: > 0 } app)
        {
            HidePreview();
            return;
        }
        if (!app.Windows.Select(w => w.Handle).Take(_preview!.Handles.Count).SequenceEqual(_preview.Handles)
            || app.Windows.Count != _preview.Handles.Count)
            ShowPreview(item);
    }

    /// <summary>The middle of the item's far side when grown all the way, a little beyond it, in physical pixels.</summary>
    private PointInt32 PreviewTip(DockItemView item)
    {
        var m = Metrics;
        var (w, h) = WindowDip;
        var (ax, ay) = DockGeometry.Anchor(Edge, w, h);
        double center = item.Pos.Value + item.Offset + item.Length / 2;
        double far = BarCross + (m.Thickness + item.Depth) / 2 + Magnify * item.Depth + 6;
        var tip = DockGeometry.Place(Edge, center, 0, far, 0);
        return new PointInt32(
            WindowRect.X + (int)Math.Round((ax + tip.X) * DpiScale),
            WindowRect.Y + (int)Math.Round((ay + tip.Y) * DpiScale));
    }

    /// <summary>Measurement: Aero Peek at the shown preview's first window.</summary>
    public bool SimulatePeek() => _preview?.PeekFirst() ?? false;

    /// <summary>Measurement: the preview of the first running app with a window, shown at once. Null if there is none.</summary>
    public (RectInt32 Rect, int Cards, int Pictures)? SimulatePreview()
    {
        var item = _items.FirstOrDefault(i => i.Kind == ItemKind.App && RunningOf(i) is { Windows.Count: > 0 })
            ?? _items.FirstOrDefault(i => RunningOf(i) is { Windows.Count: > 0 });
        if (item is null) return null;
        Hover(item.Pos.Value + item.Length / 2);
        ShowPreview(item);
        return _preview is { Shown: true } p ? (p.Rect, p.Handles.Count, p.LivePictures) : null;
    }
}
