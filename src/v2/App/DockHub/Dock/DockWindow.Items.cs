using System.Numerics;
using System.Text.Json.Nodes;
using DockHub.Core.Apps;
using DockHub.Core.Design;
using DockHub.Core.Hosting;
using DockHub.Core.Motion;
using DockHub.Core.Settings;
using DockHub.UI.Design;
using DockHub.UI.Widgets;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace DockHub.Dock;

/// <summary>
/// The dock's items and their motion. Magnification, sliding and fading are springs (DockHub.Core.Motion) stepped
/// once per frame while something moves and written to composition properties (Translation, Scale, Opacity): no
/// layout pass, and nothing runs when nothing moves. The hop is a pure composition animation and keeps going even
/// when the UI thread is busy.
/// </summary>
internal sealed partial class DockWindow
{
    private const string StartId = "dockhub-start";
    private const double DefaultWidgetLength = 72;

    private readonly List<DockItemView> _items = [];
    private readonly List<DockItemView> _leaving = [];
    private Spring _factor = new(0);
    private Spring _barLength = new(double.NaN);
    private double _pointer;
    private double _extra;
    private bool _grown;
    private bool _labelRoomPlaced;

    public IReadOnlyList<DockItemView> Items => _items;

    /// <summary>Widget updates done in place, and ones that needed new elements.</summary>
    public int WidgetPatches => _items.Sum(i => i.Widget?.Patches ?? 0);
    public int WidgetRebuilds => _items.Sum(i => i.Widget?.Rebuilds ?? 0);


    /// <summary>The motion level the user chose, or Windows' own when they follow it.</summary>
    public MotionLevel Motion => Shared.Motion switch
    {
        MotionPreference.Off => MotionLevel.Off,
        MotionPreference.Reduced => MotionLevel.Reduced,
        MotionPreference.Full => MotionLevel.Full,
        _ => SystemAnimations ? MotionLevel.Full : MotionLevel.Reduced,
    };

    /// <summary>Motion is off (the notch then jumps between its sizes).</summary>
    public bool MotionOff => Motion == MotionLevel.Off;

    /// <summary>Motion without overshoot or idle movement.</summary>
    public bool MotionReduced => Motion != MotionLevel.Full;

    private bool? _systemAnimations;

    /// <summary>Windows' "animation effects" setting, read once and again when Windows says settings changed.</summary>
    private bool SystemAnimations
    {
        get
        {
            if (_systemAnimations is { } known) return known;
            try { _systemAnimations = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled; }
            catch (Exception) { _systemAnimations = true; }
            return _systemAnimations.Value;
        }
    }

    /// <summary>Room beyond the bar while the pointer is on it or an icon hops.</summary>
    private double GrowRoom => Math.Max(Metrics.Headroom, Math.Ceiling(Metrics.Icon * 0.45));

    /// <summary>
    /// How much icons grow: the setting, within the bar when the glass covers the whole window. As in 1.x it doesn't
    /// depend on the motion setting; with less motion icons grow at once instead of easing in.
    /// </summary>
    private double Magnify
    {
        get
        {
            var m = Metrics;
            return SeeThrough ? m.Magnify : Math.Min(m.Magnify, Math.Max(0, (m.Pad - 2) / m.Icon));
        }
    }

    // ---------------------------------------------------------------- Items from the settings

    /// <summary>Makes the dock show exactly the items in config.json (plus the Start button), reusing what is there.</summary>
    public void SyncItems(bool snap = false)
    {
        var known = _host.WidgetTypes;
        var wanted = new List<(string Id, ItemKind Kind, DockItemNode? Node)>();
        var windowOf = new Dictionary<string, nint>();
        var split = new HashSet<string>();
        if (_surface.ShowStartButton) wanted.Add((StartId, ItemKind.Start, null));
        bool barOn = _host.Bar is not null;
        var docks = _host.SecondaryDisplays;
        var nodes = Shared.Items.Where(n => WidgetPlacement.ShowsOn(n, Role, barOn, SecondaryDevice, docks)).ToList();
        MatchRunning();
        var unpinned = UnpinnedShown;
        _shownRunning = RunningPlan();
        foreach (var node in nodes.Where(n => !n.PinnedEnd))
            AddWanted(node);
        // Running apps without a pin follow the dock's own items, as in 1.x; items pinned to the end stay last.
        if (unpinned.Count > 0)
        {
            wanted.Add((RunningSeparatorId, ItemKind.Separator, null));
            foreach (var app in unpinned)
                if (Combined) wanted.Add((RunningPrefix + app.Key, ItemKind.Running, null));
                else AddWindows(app, WindowsHere(app), null);
        }
        foreach (var node in nodes.Where(n => n.PinnedEnd))
            AddWanted(node);
        AddTray(wanted);
        // The bar's end: the control center's button and the clock, as on 1.x's bar.
        if (IsBar)
        {
            if (!Shared.HideControlCenterButton) wanted.Add((ControlCenterId, ItemKind.ControlCenter, null));
            if (Shared.TopBar.ShowClock) wanted.Add((ClockId, ItemKind.Clock, null));
        }

        void AddWanted(DockItemNode node)
        {
            ItemKind? kind = node.Kind switch
            {
                DockItemKind.App when !string.IsNullOrWhiteSpace(node.Path) => ItemKind.App,
                DockItemKind.Group => ItemKind.Group,
                DockItemKind.Separator => ItemKind.Separator,
                // A widget 2.0 doesn't have yet (or before the widget process said what it has) stays in the file, unseen.
                DockItemKind.Widget when node.Widget is { } type && known.Contains(type) => ItemKind.Widget,
                _ => null,
            };
            if (kind is not { } k || wanted.Any(w => w.Id == node.Id)) return;
            wanted.Add((node.Id, k, node));
            // Not combined: the pin is its app's first window, the others follow it. The same app pinned twice splits once.
            if (Combined || k != ItemKind.App || _match.ByItem.GetValueOrDefault(node.Id) is not { } app || !split.Add(app.Key)) return;
            var windows = WindowsHere(app);
            if (windows.Count == 0) return;
            windowOf[node.Id] = windows[0].Handle;
            AddWindows(app, windows.Skip(1), node);
        }

        void AddWindows(RunningApp app, IEnumerable<OpenWindow> windows, DockItemNode? pin)
        {
            foreach (var window in windows)
            {
                string id = $"{RunningPrefix}{app.Key}{WindowMark}{window.Handle}";
                if (!windowOf.TryAdd(id, window.Handle)) continue;
                wanted.Add((id, ItemKind.Running, pin));
            }
        }

        var old = _items.ToDictionary(i => i.Id);
        var newWidgets = new List<string>();
        _items.Clear();
        foreach (var (id, kind, node) in wanted)
        {
            if (old.Remove(id, out var existing) && existing.Kind == kind)
            {
                _items.Add(existing);
                if (existing.Web?.Update() == true) SizeItem(existing);
                nint window = windowOf.GetValueOrDefault(id);
                if (existing.Window != window)
                {
                    bool looks = (existing.Window == 0) != (window == 0);
                    existing.Window = window;
                    if (looks) SizeItem(existing);
                }
                continue;
            }
            if (existing is not null) Leave(existing);
            _items.Add(Create(id, kind, node, windowOf.GetValueOrDefault(id)));
            if (kind == ItemKind.Widget && _items[^1].Web is null) newWidgets.Add(id);
        }
        foreach (var gone in old.Values) Leave(gone);
        UpdateIndicators();
        Relayout(snap);
        if (IsBar) SyncClock();
        // A widget that came here from another dock (another display) shows what it last drew until it draws again.
        foreach (string id in newWidgets)
            if (_host.LastWidgetView(id) is { } view) ShowWidget(id, view.Width, view.Root);
    }

    private void Leave(DockItemView item)
    {
        item.Opacity.Target = 0;
        _leaving.Add(item);
    }

    private DockItemView Create(string id, ItemKind kind, DockItemNode? node, nint window)
    {
        var item = new DockItemView(id, kind, node, kind switch
        {
            ItemKind.Start => StartMark(),
            ItemKind.Clock => ClockContent(),
            ItemKind.ControlCenter => ControlCenterMark(),
            ItemKind.Separator => new Border(),
            ItemKind.Widget => new Grid(),
            _ => new Grid(),
        });
        item.Window = window;
        if (kind == ItemKind.Running) item.App = _running.Find(id[RunningPrefix.Length..].Split(WindowMark)[0]);
        if (kind == ItemKind.Widget && _host.WebWidgets.Catalog.ForWidgetId(node?.Widget) is { } page)
        {
            item.Web = new DockHub.Web.WebWidgetView(_host, id, page);
            HookWeb(item);
        }
        else if (kind == ItemKind.Widget)
        {
            item.Widget = new WidgetView(card: true);
            item.Dimmed = true;
        }
        // A page takes the pointer itself, so it lies over the area that takes it for the rest of the dock.
        _root.Children.Insert(_root.Children.IndexOf(_hitArea) + (item.Web is null ? 0 : 1), item.Container);
        SizeItem(item);
        return item;
    }

    /// <summary>Sizes every item for the current size setting and edge (icons are loaded again at the new size).</summary>
    private void ResizeItems()
    {
        foreach (var item in _items) SizeItem(item);
        UpdateIndicators();
    }

    private void SizeItem(DockItemView item)
    {
        var m = Metrics;
        switch (item.Kind)
        {
            case ItemKind.Start or ItemKind.App or ItemKind.Group or ItemKind.Running:
                item.Length = item.Depth = m.Icon;
                item.TitleText = null;
                if (item.Kind == ItemKind.Start) item.Replace(StartMark());
                else if (item.Kind == ItemKind.App) item.Replace(WithTitle(item, AppIcon(item.Node!)));
                else if (item.Kind == ItemKind.Running) item.Replace(WithTitle(item, item.Node is { } pin ? AppIcon(pin) : AppIcon(DockItemNode.App(item.App is { } app ? IconPathOf(app) ?? "" : ""))));
                else item.Replace(GroupIcon(item.Node!));
                item.IndicatorLook = null;
                item.BadgeLook = null;
                break;
            case ItemKind.Separator:
                item.Length = Math.Max(9, m.Gap + 4);
                item.Depth = Math.Round(m.Icon * 0.6);
                item.Replace(new Border
                {
                    Width = Vertical ? item.Depth : 1,
                    Height = Vertical ? 1 : item.Depth,
                    Background = Brushes.Of(_palette.Separator),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                break;
            case ItemKind.Clock:
                item.Depth = m.Icon;
                item.Replace(ClockContent());
                item.Length = ClockLength(item);
                break;
            case ItemKind.ControlCenter:
                item.Depth = m.Icon;
                item.Length = Math.Round(m.Icon * 0.8);
                item.Replace(ControlCenterMark());
                break;
            case ItemKind.Tray or ItemKind.TrayMore:
                item.Depth = m.Icon;
                item.Length = Math.Round(m.Icon * (item.Kind == ItemKind.Tray ? 0.6 : 0.5));
                item.Replace(item.Kind == ItemKind.Tray ? TrayMark(item) : TrayMoreMark());
                break;
            case ItemKind.Widget when item.Web is { } web:
                item.Depth = m.WidgetHeight;
                item.Length = Vertical ? m.WidgetHeight : CardLength(web.Width);
                ShowWeb(item, web);
                StyleCard(item);
                break;
            case ItemKind.Widget:
                item.Depth = m.WidgetHeight;
                // Along a side edge a widget is as long as the bar is thick; along the bottom or top, as wide as its
                // view asked (kept from the last view, so coming back from a side edge doesn't cut it).
                item.Length = Vertical ? m.WidgetHeight : CardLength(_widgetWidths.GetValueOrDefault(WidthKey(item.Id), DefaultWidgetLength));
                item.Replace(CardAround(item, WidgetContent(item)));
                break;
        }
        var (w, h) = Vertical ? (item.Depth, item.Length) : (item.Length, item.Depth);
        item.Container.Width = item.Inner.Width = w;
        item.Container.Height = item.Inner.Height = h;
        var (ox, oy) = DockGeometry.GrowOrigin(Edge);
        item.Inner.CenterPoint = new Vector3((float)(w * ox), (float)(h * oy), 0);
        item.Inner.Opacity = item.Dimmed ? 0.45 : 1;
    }

    private FrameworkElement WidgetContent(DockItemView item)
    {
        var element = item.Widget!.Element;
        if (element.Parent is Panel panel) panel.Children.Remove(element);
        else if (element.Parent is Viewbox box) box.Child = null;
        // Still on its old card: it leaves that one first, or the box of a side edge refuses it.
        else if (element.Parent is Border card) card.Child = null;
        if (!Vertical)
        {
            // Back from a side edge: the size set for the small layout there goes; the item's box sizes it again.
            element.ClearValue(FrameworkElement.WidthProperty);
            element.ClearValue(FrameworkElement.HeightProperty);
            return element;
        }
        // On a side edge a widget is drawn at its own width and scaled to fit the bar's thickness.
        element.Width = _widgetWidths.GetValueOrDefault(WidthKey(item.Id), CompactWidgetLength);
        element.Height = Metrics.WidgetHeight;
        // Widgets draw a small layout there (compact); one that still asks for more room is scaled down, never up.
        return new Viewbox { Child = element, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    }

    /// <summary>The width each widget's last view asked for, kept apart for side edges (their small layouts).</summary>
    private readonly Dictionary<string, double> _widgetWidths = [];

    private string WidthKey(string id) => Vertical ? id + "|side" : id;

    /// <summary>A widget's width on a side edge before its small layout comes.</summary>
    private const double CompactWidgetLength = 44;

    // ---------------------------------------------------------------- Item content

    /// <summary>DockHub's mark, four rounded tiles: the Start button.</summary>
    private FrameworkElement StartMark()
    {
        double icon = Metrics.Icon, tile = Math.Round(icon * 0.34), gap = Math.Round(icon * 0.08), radius = Math.Round(icon * 0.09);
        var grid = new Grid { Width = icon, Height = icon };
        uint accent = _palette.Accent;
        double[] alpha = [1, 0.78, 0.78, 0.56];
        for (int i = 0; i < 4; i++)
        {
            var color = ((uint)Math.Round(alpha[i] * 255) << 24) | (accent & 0x00FFFFFF);
            grid.Children.Add(new Border
            {
                Width = tile,
                Height = tile,
                CornerRadius = new CornerRadius(radius),
                Background = Brushes.Of(color),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness((icon - 2 * tile - gap) / 2 + (i % 2) * (tile + gap), (icon - 2 * tile - gap) / 2 + (i / 2) * (tile + gap), 0, 0),
            });
        }
        return grid;
    }

    /// <summary>Room for a window's title beside its icon, in DIP.</summary>
    private const double TitleRoom = 128;

    /// <summary>A window's own button shows its title, as the taskbar's does; on a side edge there is only room for the icon.</summary>
    private FrameworkElement WithTitle(DockItemView item, FrameworkElement icon)
    {
        if (item.Window == 0 || Vertical) return icon;
        item.Length = Metrics.Icon + TitleRoom;
        item.TitleText = new TextBlock
        {
            Text = RunningOf(item)?.Title is not null ? WindowTitle(item) : "",
            Width = TitleRoom - 12,
            Margin = new Thickness(8, 0, 4, 0),
            FontSize = TypeRamp.Caption + 1,
            Foreground = Brushes.Of(_palette.Text),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(icon);
        row.Children.Add(item.TitleText);
        return row;
    }

    private string WindowTitle(DockItemView item) => RunningOf(item)?.Windows.FirstOrDefault()?.Title ?? "";

    private FrameworkElement AppIcon(DockItemNode node)
    {
        double icon = Metrics.Icon;
        var grid = new Grid { Width = icon, Height = icon };
        var image = new Image { Width = icon, Height = icon, Stretch = Stretch.Uniform };
        grid.Children.Add(image);
        _ = FillIconAsync(grid, image, node, icon);
        return grid;
    }

    private async Task FillIconAsync(Grid grid, Image image, DockItemNode node, double icon)
    {
        var source = await DockHub.Appearance.IconPacks.IconAsync(node, (int)Math.Round(icon * DpiScale));
        if (source is not null)
        {
            image.Source = source;
            return;
        }
        grid.Children.Clear();
        grid.Children.Add(new FontIcon
        {
            Glyph = Glyphs.Items,
            FontFamily = new FontFamily(Glyphs.FontFamily),
            FontSize = Math.Round(icon * 0.6),
            Foreground = Brushes.Of(_palette.TextDim),
        });
    }

    /// <summary>A group: a tile in its color (1.x's "groupAccent") with its first four apps small inside.</summary>
    private FrameworkElement GroupIcon(DockItemNode node)
    {
        string accent = node.Node["groupAccent"] is JsonValue v && v.TryGetValue(out string? key) ? key : "AccentBlueBrush";
        uint tone = _palette.Tone(accent.Replace("Accent", "", StringComparison.Ordinal).Replace("Brush", "", StringComparison.Ordinal).ToLowerInvariant());
        double icon = Metrics.Icon, inset = Math.Round(icon * 0.14), cell = Math.Floor((icon - 2 * inset - 3) / 2);
        var grid = new Grid
        {
            Width = icon,
            Height = icon,
            CornerRadius = new CornerRadius(Radius.Item * icon / 48),
            Background = Brushes.Of((tone & 0x00FFFFFF) | 0x2A000000),
            BorderBrush = Brushes.Of((tone & 0x00FFFFFF) | 0x82000000),
            BorderThickness = new Thickness(1),
        };
        int index = 0;
        foreach (var child in node.Children.Where(c => !string.IsNullOrWhiteSpace(c.Path)).Take(4))
        {
            var image = new Image
            {
                Width = cell,
                Height = cell,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(inset + (index % 2) * (cell + 3), inset + (index / 2) * (cell + 3), 0, 0),
            };
            grid.Children.Add(image);
            _ = SetImageAsync(image, child, (int)Math.Round(cell * DpiScale));
            index++;
        }
        return grid;
    }

    private static async Task SetImageAsync(Image image, DockItemNode node, int pixels) => image.Source = await DockHub.Appearance.IconPacks.IconAsync(node, pixels);

    // ---------------------------------------------------------------- Widgets

    public void ShowWidget(string id, double width, JsonObject root)
    {
        var item = _items.Find(i => i.Id == id && i.Kind == ItemKind.Widget);
        if (item?.Widget is null) return;
        item.Widget.Show(root, _palette);
        width = Math.Max(width, Math.Min(Math.Ceiling(item.Widget.NaturalWidth), MostWidgetLength));
        StyleCard(item);
        if (item.Dimmed)
        {
            item.Dimmed = false;
            item.Inner.Opacity = 1;
        }
        _widgetWidths[WidthKey(id)] = width;
        if (Vertical)
        {
            item.Widget.Element.Width = width;
            return;
        }
        double length = CardLength(width);
        if (Math.Abs(item.Length - length) > 0.5)
        {
            item.Length = length;
            SizeItem(item);
            Relayout(snap: false);
        }
    }

    public void WidgetStopped(string id)
    {
        var item = _items.Find(i => i.Id == id);
        if (item is null) return;
        item.Dimmed = true;
        item.Inner.Opacity = 0.45;
    }

    public void OnWidgetHostState(HostState state)
    {
        switch (state)
        {
            case HostState.Running:
                SyncItems();
                break;
            case HostState.Restarting or HostState.Failed:
                foreach (var item in _items.Where(i => i.Kind == ItemKind.Widget))
                {
                    item.Dimmed = true;
                    item.Inner.Opacity = 0.45;
                }
                break;
        }
    }

    // ---------------------------------------------------------------- Layout

    private bool FullWidth => _surface.WidthMode == DockWidthMode.Full;

    /// <summary>The bar's length with every item at rest, unmagnified.</summary>
    private double ContentLength
    {
        get
        {
            var m = Metrics;
            double length = 2 * m.Pad;
            for (int i = 0; i < _items.Count; i++) length += _items[i].Length + (i > 0 ? m.Gap : 0);
            return Math.Max(length, m.Thickness);
        }
    }

    /// <summary>The full-width bar's length: the whole edge, less the margins of a floating dock.</summary>
    private double FullLength(double displayMain) => displayMain - 2 * Metrics.Margin;

    private double _displayMain = 1920;

    /// <summary>The window's length along the edge, in DIP.</summary>
    private double WindowMainLength(double displayMain)
    {
        _displayMain = displayMain;
        if (FullWidth) return displayMain;
        double bar = Math.Max(ContentLength, double.IsNaN(_barLength.Value) ? 0 : _barLength.Value);
        double room = DockGeometry.MaxGrowth(Metrics.Icon, Magnify) + (SeeThrough ? 24 : 0);
        return Math.Min(displayMain, bar + room);
    }

    /// <summary>Works out where every item rests; with snap, they go there at once.</summary>
    public void Relayout(bool snap)
    {
        if (Hwnd == 0) return;
        PlaceWindow(); // also learns the display's length
        var m = Metrics;
        double content = ContentLength;
        double bar = FullWidth ? Math.Max(FullLength(_displayMain), content) : content;
        double start = FullWidth && _surface.Alignment == DockAlignment.Start ? -bar / 2 + m.Pad : -content / 2 + m.Pad;
        // On a full-width bar the clock and its neighbor rest at the far end.
        double tail = 0;
        int tailCount = 0;
        if (FullWidth)
            foreach (var item in _items)
                if (item.AtEnd)
                {
                    tail += item.Length;
                    tailCount++;
                }
        double end = bar / 2 - m.Pad - tail - Math.Max(0, tailCount - 1) * m.Gap;
        bool instant = snap || Motion == MotionLevel.Off;
        foreach (var item in LayoutOrder)
        {
            if (ReferenceEquals(item, _dragged))
            {
                // It follows the pointer; its place in the order is kept free for it.
                start += item.Length + m.Gap;
                continue;
            }
            if (FullWidth && item.AtEnd)
            {
                item.Pos.Target = end;
                end += item.Length + m.Gap;
            }
            else
            {
                item.Pos.Target = start;
                start += item.Length + m.Gap;
            }
            if (instant || double.IsNaN(item.Pos.Value)) item.Pos.Snap();
            if (instant || Motion == MotionLevel.Off) item.Opacity.Snap();
        }
        _barLength.Target = bar;
        UpdateDividers();
        if (instant || double.IsNaN(_barLength.Value)) _barLength.Snap();
        PlaceWindow();
        if (instant)
        {
            foreach (var item in _leaving.ToList()) Remove(item);
            ApplyFrame();
            if (!_loop.Running) UpdateRegion(still: !_grown);
        }
        else Animate();
    }

    /// <summary>Steps the springs every frame until everything rests (the whole window takes clicks meanwhile).</summary>
    private void Animate()
    {
        if (_loop.Running) return;
        ClearRegion();
        _loop.Start();
    }

    private void Remove(DockItemView item)
    {
        _root.Children.Remove(item.Container);
        item.Web?.Close();
        _leaving.Remove(item);
    }

    // ---------------------------------------------------------------- Motion

    /// <summary>One frame of every spring; false when all of them are at rest.</summary>
    private bool Step(double dt)
    {
        bool moving = false;
        moving |= _factor.Step(SpringSpec.Snappy, dt, 0.002);
        moving |= _hide.Step(SpringSpec.Smooth, dt, 0.002);
        moving |= _barLength.Step(SpringSpec.Smooth, dt, 0.05);
        foreach (var item in _items)
        {
            moving |= item.Pos.Step(SpringSpec.Smooth, dt, 0.05);
            moving |= item.Opacity.Step(SpringSpec.Smooth, dt, 0.002);
        }
        foreach (var item in _leaving.ToList())
        {
            if (item.Opacity.Step(SpringSpec.Snappy, dt, 0.01)) moving = true;
            else Remove(item);
        }
        moving |= StepLiquid(dt);
        ApplyFrame();
        if (!moving) Settled();
        return moving;
    }

    /// <summary>Everything is still: the window goes back to its smaller size if the pointer has left.</summary>
    private void Settled()
    {
        if (_factor.Target == 0 && _grown && !_pointerOver)
        {
            _grown = false;
            PlaceWindow();
            ApplyFrame();
        }
        UpdateRegion(still: true);
    }

    /// <summary>Writes the current state to the visuals: magnification (neighbors pushed aside), places, opacity, the bar.</summary>
    private void ApplyFrame()
    {
        if (WindowRect.Width <= 0) return;
        // No growing while an item is dragged: the places stay where the pointer expects them.
        double amount = _dragged is null ? Magnify * _factor.Value : 0;
        double extra = 0;
        foreach (var item in _items)
        {
            item.Scale = item.Magnifies && amount > 0 && !double.IsNaN(item.Pos.Value)
                ? DockMath.Magnify(_pointer - (item.Pos.Value + item.Length / 2), Metrics.Icon, amount)
                : 1;
            extra += (item.Scale - 1) * item.Length;
        }
        double before = 0;
        foreach (var item in LayoutOrder)
        {
            double own = (item.Scale - 1) * item.Length;
            item.Offset = (before - (extra - before - own)) / 2;
            before += own;
            Place(item);
        }
        foreach (var item in _leaving)
        {
            item.Scale = 1;
            item.Offset = 0;
            Place(item);
        }
        _extra = extra;
        PlaceBar();
        DrawLiquid();
        PlaceLabel();
        PlaceFocusRing();
        PlaceNumbers();
    }

    private void Place(DockItemView item)
    {
        if (double.IsNaN(item.Pos.Value)) return;
        var m = Metrics;
        var (w, h) = WindowDip;
        var (ax, ay) = DockGeometry.Anchor(Edge, w, h);
        var box = DockGeometry.Place(Edge, item.Pos.Value + item.Offset, item.Length, BarCross + (m.Thickness - item.Depth) / 2, item.Depth);
        item.Container.Translation = new Vector3((float)(ax + box.X), (float)(ay + box.Y), 0);
        item.Container.Opacity = Math.Clamp(item.Opacity.Value, 0, 1) * (ReferenceEquals(item, _dragged) ? 0.85 : 1);
        item.Inner.Scale = new Vector3((float)item.Scale, (float)item.Scale, 1);
    }

    /// <summary>A hop away from the edge, done by the compositor alone: it runs on even if the UI thread is busy.</summary>
    private void Hop(DockItemView item, int times)
    {
        if (Motion != MotionLevel.Full || !_host.PowerProfile.DecorativeMotion) return;
        var m = Metrics;
        var duration = TimeSpan.FromMilliseconds(650);
        if (SeeThrough && !_grown)
        {
            // The window makes room for the hop, and shrinks back after it unless the pointer came.
            _grown = true;
            ClearRegion();
            PlaceWindow();
            ApplyFrame();
            var shrink = _ui.CreateTimer();
            shrink.Interval = duration * times + TimeSpan.FromMilliseconds(80);
            shrink.IsRepeating = false;
            shrink.Tick += (_, _) =>
            {
                if (_factor.Target == 0 && !_loop.Running) Settled();
            };
            shrink.Start();
        }
        var visual = ElementCompositionPreview.GetElementVisual(item.Content);
        var c = visual.Compositor;
        var (dx, dy) = Edge switch { DockEdge.Top => (0f, 1f), DockEdge.Left => (1f, 0f), DockEdge.Right => (-1f, 0f), _ => (0f, -1f) };
        // With glass over the whole window the hop stays inside the bar.
        float height = (float)(SeeThrough ? m.Icon * 0.4 : Math.Max(2, m.Pad - 2));
        var up = c.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.8f), new Vector2(0.4f, 1f));
        var down = c.CreateCubicBezierEasingFunction(new Vector2(0.6f, 0f), new Vector2(0.8f, 0.2f));
        var hop = c.CreateVector3KeyFrameAnimation();
        hop.InsertKeyFrame(0.35f, new Vector3(dx * height, dy * height, 0), up);
        hop.InsertKeyFrame(0.7f, Vector3.Zero, down);
        hop.InsertKeyFrame(0.85f, new Vector3(dx * height * 0.3f, dy * height * 0.3f, 0), up);
        hop.InsertKeyFrame(1f, Vector3.Zero, down);
        hop.Duration = duration;
        hop.IterationBehavior = AnimationIterationBehavior.Count;
        hop.IterationCount = times;
        visual.StartAnimation("Translation", hop);
    }

    /// <summary>Test: every icon hops four times while the UI thread sleeps for two seconds. The hops should not stop.</summary>
    public void HopWhileBlocked()
    {
        foreach (var item in _items.Where(i => i.Magnifies)) Hop(item, 4);
        var timer = _ui.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(300);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => Thread.Sleep(2000);
        timer.Start();
    }
}
