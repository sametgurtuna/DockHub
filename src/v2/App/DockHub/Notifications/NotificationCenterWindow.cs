using System.Numerics;
using DockHub.Core.Diagnostics;
using DockHub.Core.Design;
using DockHub.Core.Notifications;
using DockHub.Core.Settings;
using DockHub.Platform;
using DockHub.UI.Design;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using VirtualKey = Windows.System.VirtualKey;

namespace DockHub.Notifications;

/// <summary>
/// DockHub's notification center: Windows' notifications grouped by app (newest first), the ones DockHub showed itself,
/// and Do Not Disturb. Opens from the clock (dock or top bar) and the Do Not Disturb widget, by the same corner as the
/// control center, and closes when it loses the focus or on Esc. Windows' notifications are only read here; the button
/// at the top opens Windows' own center to clear them or to switch Do Not Disturb, which Windows lets no app do.
/// </summary>
internal sealed class NotificationCenterWindow
{
    private const double PanelWidth = 380, Pad = 12, MaxHeight = 600, ShownPerGroup = 3;

    private readonly AppHost _host;
    private readonly Window _window = new();
    private readonly Grid _root = new();
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly ContentControl _keySink = new() { IsTabStop = true, Width = 1, Height = 1, Opacity = 0, UseSystemFocusVisuals = false };
    private readonly nint _hwnd;
    private readonly Win32.SubclassProc _subclass;
    private readonly HashSet<string> _expanded = [];
    private Palette _palette;
    private Kit _kit = new(Palette.Dark);
    private bool _acrylic, _activated, _closed;

    private NotificationCenterWindow(AppHost host)
    {
        _host = host;
        _palette = host.Dock.Palette;
        _window.Content = _root;
        _window.AppWindow.Title = "DockHub " + Strings.NotificationCenter;
        _hwnd = Win32Interop.GetWindowFromWindowId(_window.AppWindow.Id);
        var presenter = OverlappedPresenter.Create();
        presenter.IsAlwaysOnTop = true;
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.SetBorderAndTitleBar(false, false);
        _window.AppWindow.SetPresenter(presenter);
        _window.AppWindow.IsShownInSwitchers = false;
        WindowStyles.MakeToolWindow(_hwnd);
        WindowStyles.SetActivatable(_hwnd, true);
        _subclass = (hwnd, msg, wParam, lParam, id, data) => msg == Win32.WM_NCCALCSIZE && wParam != 0 ? 0 : Win32.DefSubclassProc(hwnd, msg, wParam, lParam);
        Win32.SetWindowSubclass(_hwnd, _subclass, 1, 0);
        WindowStyles.MakeFrameless(_hwnd);
        WindowStyles.SetCorners(_hwnd, rounded: true);
        try
        {
            _window.SystemBackdrop = new DesktopAcrylicBackdrop();
            _acrylic = true;
        }
        catch (Exception e)
        {
            Log.Warn("notification center backdrop: " + e.Message);
        }
        _root.Children.Add(_keySink);
        _keySink.KeyDown += OnKey;
        _root.KeyDown += OnKey;
        _window.Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated)
            {
                if (_activated) _host.Ui.TryEnqueue(Close);
                return;
            }
            _activated = true;
            _keySink.Focus(FocusState.Programmatic);
        };
        _window.Closed += (_, _) => Closed();
        _host.Notifications.Changed += Build;
        _host.Dock.PaletteChanged += OnPaletteChanged;
        Build();
    }

    public static NotificationCenterWindow? Current { get; private set; }

    public static DateTime LastClosed { get; private set; }

    public RectInt32 Rect { get; private set; }

    public bool Acrylic => _acrylic;

    public bool Active => Win32.GetForegroundWindow() == _hwnd;

    /// <summary>What the panel lists, for the measurement.</summary>
    public string Summary => _host.Notifications.Summary + $", cards {_cards}";

    private int _cards;

    public static void Toggle(AppHost host)
    {
        if (Current is { } open)
        {
            open.Close();
            return;
        }
        if (DateTime.UtcNow - LastClosed < TimeSpan.FromMilliseconds(250)) return;
        Open(host);
    }

    public static NotificationCenterWindow? Open(AppHost host)
    {
        if (Current is { } open)
        {
            WindowTracker.Activate(open._hwnd);
            return open;
        }
        try
        {
            Current = new NotificationCenterWindow(host);
        }
        catch (Exception e)
        {
            Log.Error("notification center", e);
            return null;
        }
        Current.Place();
        Current._window.Activate();
        if (!Current.Active) WindowTracker.Activate(Current._hwnd);
        try
        {
            var edge = Current.Edge;
            DockHub.UI.Motion.Appear.Grow(Current._root, host.Dock.Motion, new Vector2(edge == DockEdge.Left ? 0 : (float)PanelWidth, edge == DockEdge.Top ? 0 : (float)Current.Height));
        }
        catch (Exception e)
        {
            Log.Warn("notification center motion: " + e.Message);
        }
        return Current;
    }

    public void Close()
    {
        if (_closed) return;
        try
        {
            _window.Close();
        }
        catch (Exception e)
        {
            Log.Warn($"notification center didn't close: {e.Message}");
            Closed();
        }
    }

    private void Closed()
    {
        if (_closed) return;
        _closed = true;
        _host.Notifications.Changed -= Build;
        _host.Dock.PaletteChanged -= OnPaletteChanged;
        LastClosed = DateTime.UtcNow;
        if (ReferenceEquals(Current, this)) Current = null;
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        e.Handled = true;
        Close();
    }

    private void OnPaletteChanged()
    {
        if (_closed) return;
        _palette = _host.Dock.Palette;
        Build();
    }

    private DockEdge Edge => _host.Bar?.EdgeOf ?? _host.Shared.Edge;

    private double Height => Math.Min(MaxHeight, _host.Dock.Display.WorkArea.Height / Math.Max(1, Scale) - 24);

    private double Scale => Win32.GetDpiForWindow(_hwnd) is var dpi and > 0 ? dpi / 96.0 : 1;

    private void Place()
    {
        double scale = Scale;
        var area = _host.Dock.Display.WorkArea;
        int w = (int)Math.Ceiling(PanelWidth * scale), h = (int)Math.Ceiling(Height * scale), m = (int)(12 * scale);
        var edge = Edge;
        int x = edge == DockEdge.Left ? area.X + m : area.X + area.Width - w - m;
        int y = edge == DockEdge.Top ? area.Y + m : area.Y + area.Height - h - m;
        Rect = new RectInt32(x, Math.Max(area.Y, y), w, Math.Min(h, area.Height));
        _window.AppWindow.MoveAndResize(Rect);
    }

    // ---------------------------------------------------------------- Build

    private void Build()
    {
        if (_closed) return;
        var center = _host.Notifications;
        _root.Background = Brushes.Of(_acrylic ? (_palette.Surface & 0x00FFFFFF) | 0xB4000000 : _palette.Surface | 0xFF000000);
        _root.RequestedTheme = _host.Dock.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        _kit = new Kit(_palette);
        _kit.TintControls(_root);

        var page = new Grid { Padding = new Thickness(Pad, 8, Pad, Pad), RowSpacing = 8 };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock
        {
            Text = Strings.NotificationCenter,
            FontSize = TypeRamp.Title,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.Of(_palette.Text),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var windows = _kit.IconButton(Glyphs.Settings, Strings.WindowsNotificationCenter, () =>
        {
            Close();
            Win32.PressWindowsKeyWith(0x4E /* N */);
        }, 32);
        Grid.SetColumn(windows, 1);
        header.Children.Add(windows);
        page.Children.Add(header);

        // Do Not Disturb as Windows has it: Windows lets no app switch it, so the line says where.
        var dnd = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        dnd.Children.Add(_kit.Icon("\uE708", 14, center.DoNotDisturb ? _palette.Accent : _palette.TextDim));
        dnd.Children.Add(_kit.Text(center.DoNotDisturb ? Strings.DoNotDisturbOn : Strings.DoNotDisturbOff, TypeRamp.Caption, _palette.TextDim));
        Grid.SetRow(dnd, 1);
        page.Children.Add(dnd);

        _list.Children.Clear();
        _cards = 0;
        var groups = center.Groups();
        if (groups.Count == 0)
            _list.Children.Add(_kit.Text(center.Readable ? Strings.NoNotifications : Strings.NotificationsUnreadable, TypeRamp.Body, _palette.TextDim));
        foreach (var group in groups)
        {
            var card = new StackPanel { Spacing = 6 };
            var title = new Grid();
            title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            title.Children.Add(_kit.Text($"{group.App}  ·  {group.Items.Count}", TypeRamp.Caption, _palette.TextDim, strong: true));
            if (group.AppId == NotificationFeed.DockHubId)
            {
                var clear = _kit.IconButton(Glyphs.Close, Strings.Clear, () => _host.Notifications.ClearOwn(), 24);
                Grid.SetColumn(clear, 1);
                title.Children.Add(clear);
            }
            card.Children.Add(title);
            bool open = _expanded.Contains(group.AppId);
            foreach (var item in group.Items.Take(open ? group.Items.Count : (int)ShownPerGroup))
            {
                var line = new StackPanel { Spacing = 1 };
                var top = new Grid();
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var head = _kit.Text(item.Title, TypeRamp.Body, _palette.Text, strong: true);
                head.TextTrimming = TextTrimming.CharacterEllipsis;
                top.Children.Add(head);
                var when = _kit.Text(NotificationFeed.When(item.At, DateTime.Now, Strings.IsTurkish), TypeRamp.Caption, _palette.TextDim);
                Grid.SetColumn(when, 1);
                top.Children.Add(when);
                line.Children.Add(top);
                if (item.Body.Length > 0)
                {
                    var body = _kit.Paragraph(item.Body, TypeRamp.Caption, _palette.TextDim);
                    body.MaxLines = 3;
                    line.Children.Add(body);
                }
                card.Children.Add(line);
            }
            if (group.Items.Count > ShownPerGroup)
                card.Children.Add(_kit.Pill(open ? Strings.ShowLess : Strings.ShowMore(group.Items.Count - (int)ShownPerGroup), () =>
                {
                    if (!_expanded.Remove(group.AppId)) _expanded.Add(group.AppId);
                    Build();
                }));
            _list.Children.Add(_kit.Card(card, 12));
            _cards++;
        }
        var scroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled };
        Grid.SetRow(scroll, 2);
        page.Children.Add(scroll);

        _root.Children.Clear();
        _root.Children.Add(_keySink);
        _root.Children.Add(page);
    }
}
