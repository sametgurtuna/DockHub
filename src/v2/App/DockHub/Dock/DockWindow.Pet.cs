using Windows.Graphics;

namespace DockHub.Dock;

/// <summary>What the pet's walk needs of the dock: the bar it walks along, the icons it can rest on, and its own place dimmed.</summary>
internal sealed partial class DockWindow
{
    /// <summary>The bar's ends and its two long sides, and the app icons on it, in screen pixels.</summary>
    public (double Left, double Right, double Top, double Bottom, IReadOnlyList<RectInt32> Icons)? PetGround()
    {
        var rects = _items.Select(i => (i.Kind, Rect: ScreenRectOf(i.Id))).Where(i => i.Rect is not null).Select(i => (i.Kind, Rect: i.Rect!.Value)).ToArray();
        if (rects.Length == 0) return null;
        var first = rects[0].Rect;
        double middle = first.Y + first.Height / 2.0, half = Metrics.Thickness * DpiScale / 2;
        return (rects.Min(r => r.Rect.X), rects.Max(r => r.Rect.X + r.Rect.Width), middle - half, middle + half,
            rects.Where(r => r.Kind is ItemKind.App or ItemKind.Running).Select(r => r.Rect).ToArray());
    }

    public void SetItemOpacity(string id, double opacity)
    {
        if (_items.Find(i => i.Id == id) is { } item) item.Content.Opacity = opacity;
    }
}
