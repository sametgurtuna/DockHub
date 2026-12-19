using DockHub.Core.Design;
using System.Globalization;
using DockHub.Core.Motion;
using DockHub.Core.Settings;
using DockHub.Core.Shell;
using DockHub.Platform;
using DockHub.UI.Design;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DockHub.Dock;

/// <summary>
/// What only the top bar has: the control center's button and the clock at its far end, a clock that wakes once a
/// minute, and its own menu. The rest (glass, widgets, auto-hide, the reserved strip) is the dock's own code.
/// </summary>
internal sealed partial class DockWindow
{
    private const string ClockId = "dockhub-clock";
    private const string ControlCenterId = "dockhub-control-center";
    private static readonly FontFamily IconFont = new(Glyphs.FontFamily);

    private DispatcherQueueTimer? _clockTimer;

    /// <summary>What the clock shows now (measurement).</summary>
    public string? ClockText => _items.Find(i => i.Kind == ItemKind.Clock)?.Content is TextBlock text ? text.Text : null;

    /// <summary>Where an item rests, in physical pixels on the screen (measurement: the bar's buttons).</summary>
    public Windows.Graphics.RectInt32? ScreenRectOf(string id)
    {
        if (_items.Find(i => i.Id == id) is not { } item || double.IsNaN(item.Pos.Value)) return null;
        var m = Metrics;
        var (w, h) = WindowDip;
        var (ax, ay) = DockGeometry.Anchor(Edge, w, h);
        var box = DockGeometry.Place(Edge, item.Pos.Value, item.Length, BarCross + (m.Thickness - item.Depth) / 2, item.Depth).Offset(ax, ay);
        return new Windows.Graphics.RectInt32(
            WindowRect.X + (int)Math.Round(box.X * DpiScale), WindowRect.Y + (int)Math.Round(box.Y * DpiScale),
            (int)Math.Round(box.Width * DpiScale), (int)Math.Round(box.Height * DpiScale));
    }

    public static string ControlCenterItem => ControlCenterId;
    public static string ClockItem => ClockId;
    public static string StartItem => StartId;

    /// <summary>The ids of what the window shows, in order (measurement).</summary>
    public IReadOnlyList<string> ItemIds => _items.Select(i => i.Kind switch
    {
        ItemKind.Widget => "widget:" + i.Node?.Widget,
        ItemKind.Clock => "clock",
        ItemKind.ControlCenter => "control-center",
        _ => i.Kind.ToString().ToLowerInvariant(),
    }).ToArray();

    /// <summary>Presses an item as a click would (measurement).</summary>
    public bool SimulatePress(string id)
    {
        if (_items.Find(i => i.Id == id) is not { } item) return false;
        Press(item, new Windows.Foundation.Point(0, 0));
        return true;
    }

    // ---------------------------------------------------------------- The clock

    private FrameworkElement ClockContent()
    {
        var m = Metrics;
        var now = DateTime.Now;
        var culture = CultureInfo.CurrentCulture;
        string time = BarClock.Time(now, Shared.TimeFormat, culture);
        if (Vertical)
        {
            // On a side edge: the time over the weekday, small.
            return new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = time, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.Of(_palette.Text), HorizontalAlignment = HorizontalAlignment.Center },
                    new TextBlock { Text = now.ToString("ddd", culture), FontSize = 10.5, Foreground = Brushes.Of(_palette.TextDim), HorizontalAlignment = HorizontalAlignment.Center },
                },
            };
        }
        return new TextBlock
        {
            Text = BarClock.Date(now, culture) + "   " + time,
            FontSize = Math.Round(m.Icon * 0.32),
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.Of(_palette.Text),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
        };
    }

    /// <summary>The clock's length along the bar: its text, measured, with room on both sides.</summary>
    private double ClockLength(DockItemView item)
    {
        if (Vertical) return Math.Round(Metrics.Icon * 0.9);
        if (item.Content is not TextBlock text) return 120;
        text.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = text.DesiredSize.Width;
        if (width <= 0) width = text.Text.Length * text.FontSize * 0.55;
        return Math.Ceiling(width) + 16;
    }

    private FrameworkElement ControlCenterMark() => new FontIcon
    {
        Glyph = "\uE9E9",
        FontFamily = IconFont,
        FontSize = Math.Round(Metrics.Icon * 0.4),
        Foreground = Brushes.Of(_palette.Text),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>Wakes just after each minute starts while the bar shows a clock; nothing runs between.</summary>
    private void SyncClock()
    {
        bool want = _items.Exists(i => i.Kind == ItemKind.Clock);
        if (!want)
        {
            StopClock();
            return;
        }
        if (_clockTimer is null)
        {
            _clockTimer = _ui.CreateTimer();
            _clockTimer.IsRepeating = false;
            _clockTimer.Tick += (_, _) => TickClock();
        }
        _clockTimer.Interval = BarClock.UntilNextMinute(DateTime.Now);
        _clockTimer.Start();
    }

    private void StopClock() => _clockTimer?.Stop();

    private void TickClock()
    {
        if (_items.Find(i => i.Kind == ItemKind.Clock) is { } clock)
        {
            double before = clock.Length;
            SizeItem(clock);
            if (Math.Abs(clock.Length - before) > 0.5) Relayout(snap: true);
        }
        SyncClock();
    }

    // ---------------------------------------------------------------- The bar's menu

    /// <summary>The top bar's menu: widgets to add to it, its clock, hiding, edge and size, and turning it off.</summary>
    private void AddBarMenu(MenuFlyout menu)
    {
        var bar = Shared.TopBar;
        var types = _host.Widgets.Types;
        if (types.Count > 0)
        {
            var add = new MenuFlyoutSubItem { Text = Strings.AddWidget };
            foreach (string type in types.Order())
                add.Items.Add(Item(Strings.Widget(type), () =>
                {
                    var widget = DockItemNode.NewWidget(type, _host.Widgets.VariantsOf(type).FirstOrDefault());
                    widget.Surface = WidgetPlacement.BarSurface;
                    Shared.AddItem(widget);
                }));
            menu.Items.Add(add);
        }
        menu.Items.Add(Toggle(Strings.ShowClock, bar.ShowClock, on => bar.ShowClock = on));
        menu.Items.Add(Toggle(Strings.AutoHide, bar.AutoHide, on => bar.AutoHide = on));
        menu.Items.Add(Choice(Strings.Edge, bar.Edge is DockEdge.Bottom ? DockEdge.Bottom : DockEdge.Top, [
            (DockEdge.Top, Strings.Top), (DockEdge.Bottom, Strings.Bottom)], v => bar.Edge = v));
        menu.Items.Add(Choice(Strings.Size, bar.Size, [
            (DockSize.Small, Strings.Small), (DockSize.Medium, Strings.Medium), (DockSize.Large, Strings.Large)], v => bar.Size = v));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item(Strings.TurnOffTopBar, () => bar.Enabled = false));
        menu.Items.Add(Item(Strings.SettingsMenu, () => DockHub.Settings.SettingsWindow.Open(_host, "look")));
        menu.Items.Add(Item(Strings.ExitDockHub, () => _host.Exit("chosen from the menu")));
    }
}
