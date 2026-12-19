using System.Numerics;
using DockHub.Core.Design;
using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;
using DockHub.Core.Start;
using DockHub.Dock;
using DockHub.Platform;
using DockHub.UI.Design;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using VirtualKey = Windows.System.VirtualKey;

namespace DockHub.Start;

/// <summary>
/// DockHub's own Start menu (2.0, Faz 4): a search box over the installed apps, the pinned apps, the ones used often
/// lately, every app by category, and the user's name with lock, sleep and the power choices. Opens from the dock's
/// Start button by the button, and closes when it loses the focus or on Esc, as a popup does.
/// <para>
/// The app list is read from Windows' own Apps folder (the same list Windows' Start shows) on a thread of its own, kept
/// for the run and read again each time the menu opens, so an app installed meanwhile turns up.
/// </para>
/// </summary>
internal sealed class StartMenuWindow
{
    private const double PanelWidth = 560, PanelHeight = 640, Pad = 16, FooterHeight = 56;
    private const int PinnedColumns = 6, FrequentCount = 6, ResultCount = 12;
    private static readonly FontFamily Glyphs = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private static IReadOnlyList<StartApp> s_apps = [];
    private static Task<IReadOnlyList<StartApp>>? s_loading;

    private readonly AppHost _host;
    private readonly DockWindow _dock;
    private readonly RectInt32? _anchor;
    private readonly Window _window = new();
    private readonly Grid _root = new();
    private readonly TextBox _search = new();
    private readonly StackPanel _content = new() { Spacing = 6 };
    private readonly ScrollViewer _scroll = new();
    private readonly nint _hwnd;
    private readonly Win32.SubclassProc _subclass;
    private readonly List<(StartApp App, Border Row)> _results = [];
    private Palette _palette;
    private bool _acrylic, _activated, _closed;
    private int _holdOpen, _selected;

    private StartMenuWindow(AppHost host, DockWindow dock, RectInt32? anchor)
    {
        _host = host;
        _dock = dock;
        _anchor = anchor;
        _palette = dock.Palette;
        _window.Content = _root;
        _window.AppWindow.Title = "DockHub " + Strings.Start;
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
        _subclass = WndProc;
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
            Log.Warn("start menu backdrop: " + e.Message);
        }

        Build();
        _root.PreviewKeyDown += OnKey;
        _search.TextChanged += (_, _) => Fill();
        _window.Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated)
            {
                if (_activated && _holdOpen == 0) _host.Ui.TryEnqueue(Close);
                return;
            }
            _activated = true;
            _search.Focus(FocusState.Programmatic);
        };
        _window.Closed += (_, _) => Closed();
        dock.PaletteChanged += OnPaletteChanged;
    }

    /// <summary>The menu open now, if any.</summary>
    public static StartMenuWindow? Current { get; private set; }

    public static DateTime LastClosed { get; private set; }

    public RectInt32 Rect { get; private set; }

    public bool Active => Win32.GetForegroundWindow() == _hwnd;

    public bool Acrylic => _acrylic;

    /// <summary>Measurement: how many apps are known, and what the list shows now.</summary>
    public int AppCount => s_apps.Count;

    public IReadOnlyList<string> Shown => _results.Select(r => r.App.Name).ToList();

    public string Sections => string.Join(" ", _content.Children.OfType<TextBlock>().Select(t => t.Text));

    /// <summary>Measurement: types into the search box as the user would.</summary>
    public void Search(string text) => _search.Text = text;

    /// <summary>The apps once read (the measurement waits for them).</summary>
    public static Task<IReadOnlyList<StartApp>> AppsAsync() => s_loading ?? Load();

    /// <summary>Opens the menu, or closes it when it is open (the Start button and the Windows key's place).</summary>
    public static void Toggle(AppHost host, DockWindow dock, RectInt32? anchor)
    {
        if (Current is { } open)
        {
            open.Close();
            return;
        }
        if (DateTime.UtcNow - LastClosed < TimeSpan.FromMilliseconds(250)) return;
        Open(host, dock, anchor);
    }

    public static StartMenuWindow? Open(AppHost host, DockWindow dock, RectInt32? anchor)
    {
        if (Current is { } open)
        {
            WindowTracker.Activate(open._hwnd);
            return open;
        }
        try
        {
            Current = new StartMenuWindow(host, dock, anchor);
        }
        catch (Exception e)
        {
            Log.Error("start menu", e);
            return null;
        }
        Current.ShowNow();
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
            Log.Warn($"start menu didn't close: {e.Message}");
            Closed();
        }
    }

    private void Closed()
    {
        if (_closed) return;
        _closed = true;
        _dock.PaletteChanged -= OnPaletteChanged;
        LastClosed = DateTime.UtcNow;
        if (ReferenceEquals(Current, this)) Current = null;
    }

    private void ShowNow()
    {
        Place();
        _window.Activate();
        if (!Active) WindowTracker.Activate(_hwnd);
        Appear();
        _ = RefreshAppsAsync();
    }

    private static Task<IReadOnlyList<StartApp>> Load()
    {
        var task = InstalledApps.ListAsync();
        s_loading = task;
        return task;
    }

    /// <summary>Shows what is known at once, then reads the list again and shows it if it changed.</summary>
    private async Task RefreshAppsAsync()
    {
        try
        {
            var before = s_apps;
            var apps = await Load();
            if (apps.Count > 0) s_apps = apps;
            if (_closed) return;
            if (before.Count != s_apps.Count || !before.Select(a => a.Id).SequenceEqual(s_apps.Select(a => a.Id))) Fill();
        }
        catch (Exception e)
        {
            Log.Warn("start menu apps: " + e.Message);
        }
    }

    private nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint data)
    {
        if (msg == Win32.WM_NCCALCSIZE && wParam != 0) return 0;
        return Win32.DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    private void OnPaletteChanged()
    {
        if (_closed) return;
        _palette = _dock.Palette;
        string query = _search.Text;
        Build();
        _search.Text = query;
    }

    // ---------------------------------------------------------------- Place

    /// <summary>Beside the Start button, off the dock's edge, inside the dock's work area.</summary>
    private void Place()
    {
        double scale = Win32.GetDpiForWindow(_hwnd) is var dpi and > 0 ? dpi / 96.0 : 1;
        var area = _dock.Display.WorkArea;
        int m = (int)(12 * scale);
        int w = Math.Min((int)Math.Ceiling(PanelWidth * scale), area.Width - 2 * m);
        int h = Math.Min((int)Math.Ceiling(PanelHeight * scale), area.Height - 2 * m);
        var edge = _dock.EdgeOf;
        var a = _anchor ?? new RectInt32(area.X + area.Width / 2, area.Y + area.Height, 0, 0);
        int x, y;
        if (edge is DockEdge.Left or DockEdge.Right)
        {
            x = edge == DockEdge.Left ? area.X + m : area.X + area.Width - w - m;
            y = a.Y + a.Height / 2 - h / 2;
        }
        else
        {
            x = a.X + a.Width / 2 - w / 2;
            y = edge == DockEdge.Top ? area.Y + m : area.Y + area.Height - h - m;
        }
        x = Math.Clamp(x, area.X + m, area.X + area.Width - w - m);
        y = Math.Clamp(y, area.Y + m, area.Y + area.Height - h - m);
        Rect = new RectInt32(x, y, w, h);
        _window.AppWindow.MoveAndResize(Rect);
    }

    private void Appear()
    {
        if (_dock.MotionOff) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(_root);
            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.9f), new Vector2(0.3f, 1f));
            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0, 0);
            fade.InsertKeyFrame(1, 1, ease);
            fade.Duration = TimeSpan.FromMilliseconds(160);
            var rise = compositor.CreateVector3KeyFrameAnimation();
            float offset = _dock.EdgeOf switch { DockEdge.Top => -16, DockEdge.Bottom => 16, _ => 0 };
            float side = _dock.EdgeOf switch { DockEdge.Left => -16, DockEdge.Right => 16, _ => 0 };
            rise.InsertKeyFrame(0, new Vector3(side, offset, 0));
            rise.InsertKeyFrame(1, Vector3.Zero, ease);
            rise.Duration = TimeSpan.FromMilliseconds(_dock.MotionReduced ? 1 : 220);
            visual.StartAnimation("Opacity", fade);
            visual.StartAnimation("Offset", rise);
        }
        catch (Exception e)
        {
            Log.Warn("start menu motion: " + e.Message);
        }
    }

    // ---------------------------------------------------------------- Build

    private void Build()
    {
        _root.Children.Clear();
        _root.RowDefinitions.Clear();
        uint tint = _palette.Surface;
        _root.Background = Brushes.Of(_acrylic ? (tint & 0x00FFFFFF) | 0xC8000000 : tint | 0xFF000000);
        _root.RequestedTheme = _dock.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(FooterHeight) });

        _search.PlaceholderText = Strings.SearchApps;
        _search.Margin = new Thickness(Pad, Pad, Pad, 8);
        _search.FontSize = 15;
        _search.CornerRadius = new CornerRadius(10);
        _root.Children.Add(_search);

        _scroll.Content = _content;
        _scroll.Padding = new Thickness(Pad, 0, Pad, 8);
        _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Grid.SetRow(_scroll, 1);
        _root.Children.Add(_scroll);

        var footer = Footer();
        Grid.SetRow(footer, 2);
        _root.Children.Add(footer);
        Fill();
    }

    /// <summary>The list under the search box: the matches while something is typed, else pinned, often used and all.</summary>
    private void Fill()
    {
        if (_closed) return;
        _content.Children.Clear();
        _results.Clear();
        _selected = 0;
        _scroll.ChangeView(null, 0, null, true);
        string query = _search.Text.Trim();
        var usage = _host.V2.StartUsage;
        if (s_apps.Count == 0)
        {
            _content.Children.Add(Note(Strings.LoadingApps));
            return;
        }
        if (query.Length > 0)
        {
            var found = StartSearch.Apps(query, s_apps, usage, ResultCount);
            if (found.Count == 0) _content.Children.Add(Note(Strings.NoResults));
            foreach (var app in found) _content.Children.Add(Row(app, 32, result: true));
            Select(0);
            return;
        }

        var byId = s_apps.ToDictionary(a => a.Id, a => a, StringComparer.Ordinal);
        var pinned = _host.V2.StartPinned.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
        if (pinned.Count > 0)
        {
            _content.Children.Add(Heading(Strings.Pinned));
            var grid = new Grid { ColumnSpacing = 4, RowSpacing = 4 };
            for (int c = 0; c < PinnedColumns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < pinned.Count; i++)
            {
                if (i % PinnedColumns == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var tile = Tile(pinned[i]);
                Grid.SetColumn(tile, i % PinnedColumns);
                Grid.SetRow(tile, i / PinnedColumns);
                grid.Children.Add(tile);
            }
            _content.Children.Add(grid);
        }

        var frequent = StartUsage.Frequent(usage, s_apps, FrequentCount);
        if (frequent.Count > 0)
        {
            _content.Children.Add(Heading(Strings.Frequent));
            var two = new Grid { ColumnSpacing = 4 };
            two.ColumnDefinitions.Add(new ColumnDefinition());
            two.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < frequent.Count; i++)
            {
                if (i % 2 == 0) two.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var row = Row(frequent[i], 24, result: false);
                Grid.SetColumn(row, i % 2);
                Grid.SetRow(row, i / 2);
                two.Children.Add(row);
            }
            _content.Children.Add(two);
        }

        _content.Children.Add(Heading(Strings.AllApps));
        foreach (var (category, apps) in StartSearch.ByCategory(s_apps))
        {
            var label = Text(12, _palette.TextDim, bold: true);
            label.Text = Strings.Category(category);
            label.Margin = new Thickness(6, 6, 0, 0);
            _content.Children.Add(label);
            foreach (var app in apps) _content.Children.Add(Row(app, 24, result: false));
        }
    }

    private TextBlock Heading(string text)
    {
        var heading = Text(14, _palette.Text, bold: true);
        heading.Text = text;
        heading.Margin = new Thickness(4, 10, 0, 2);
        return heading;
    }

    private TextBlock Note(string text)
    {
        var note = Text(13, _palette.TextDim);
        note.Text = text;
        note.Margin = new Thickness(6, 16, 0, 0);
        return note;
    }

    private TextBlock Text(double size, uint color, bool bold = false) => new()
    {
        FontSize = size,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = Brushes.Of(color),
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.NoWrap,
        MaxLines = 1,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private Image Icon(StartApp app, double size)
    {
        var image = new Image { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        int pixels = (int)Math.Ceiling(size * _dock.DpiScale);
        _ = SetIconAsync(image, app.Launch, pixels);
        return image;
    }

    private static async Task SetIconAsync(Image image, string launch, int pixels)
    {
        try
        {
            image.Source = await Icons.GetAsync(launch, pixels);
        }
        catch (Exception e)
        {
            Log.Warn("start menu icon: " + e.Message);
        }
    }

    /// <summary>An app on one line: its icon and its name. A result row can be chosen with the arrow keys.</summary>
    private Border Row(StartApp app, double icon, bool result)
    {
        var name = Text(13, _palette.Text);
        name.Text = app.Name;
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { Icon(app, icon), name } };
        var row = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, result ? 6 : 4, 8, result ? 6 : 4),
            Background = Brushes.Of(0x00000000),
            Child = line,
        };
        ToolTipService.SetToolTip(row, app.Name);
        if (result) _results.Add((app, row));
        Clickable(row, app);
        return row;
    }

    /// <summary>A pinned app: its icon over its name.</summary>
    private Border Tile(StartApp app)
    {
        var name = Text(11, _palette.Text);
        name.Text = app.Name;
        name.TextAlignment = TextAlignment.Center;
        name.HorizontalAlignment = HorizontalAlignment.Center;
        var icon = Icon(app, 32);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        var tile = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(4, 10, 4, 8),
            Background = Brushes.Of(0x00000000),
            Child = new StackPanel { Spacing = 6, Children = { icon, name } },
        };
        ToolTipService.SetToolTip(tile, app.Name);
        Clickable(tile, app);
        return tile;
    }

    /// <summary>Hover shows it; a tap opens the app; a right click pins it, unpins it or puts it on the dock.</summary>
    private void Clickable(Border element, StartApp app)
    {
        element.PointerEntered += (_, _) => element.Background = Brushes.Of(_palette.Highlight);
        element.PointerExited += (_, _) =>
        {
            int index = _results.FindIndex(r => ReferenceEquals(r.Row, element));
            element.Background = Brushes.Of(index >= 0 && index == _selected ? _palette.Highlight : 0x00000000);
        };
        element.Tapped += (_, e) =>
        {
            e.Handled = true;
            Launch(app);
        };
        element.RightTapped += (_, e) =>
        {
            e.Handled = true;
            Menu(app).ShowAt(element, new FlyoutShowOptions { Position = e.GetPosition(element) });
        };
    }

    private MenuFlyout Menu(StartApp app)
    {
        var menu = new MenuFlyout();
        bool pinned = _host.V2.StartPinned.Contains(app.Id);
        var pin = new MenuFlyoutItem { Text = pinned ? Strings.UnpinFromStart : Strings.PinToStart, Icon = new FontIcon { Glyph = pinned ? "\uE77A" : "\uE718" } };
        pin.Click += (_, _) =>
        {
            if (pinned) _host.V2.StartPinned.Remove(app.Id);
            else _host.V2.StartPinned.Add(app.Id);
            _host.Store.NotifyV2Changed();
            Fill();
        };
        menu.Items.Add(pin);
        var dock = new MenuFlyoutItem { Text = Strings.AddToDock, Icon = new FontIcon { Glyph = "\uE710" } };
        dock.Click += (_, _) => _host.Shared.AddItem(DockItemNode.App(app.Launch, app.Name));
        menu.Items.Add(dock);
        menu.Opened += (_, _) => _holdOpen++;
        menu.Closed += (_, _) => _holdOpen = Math.Max(0, _holdOpen - 1);
        return menu;
    }

    /// <summary>Opens the app, counts the opening for "used often", and closes the menu so the app comes to the front.</summary>
    private void Launch(StartApp app)
    {
        Close();
        if (!ShellLaunch.Start(app.Launch)) return;
        var at = _host.V2.StartUsageAt;
        StartUsage.Opened(_host.V2.StartUsage, app.Id, DateTimeOffset.UtcNow, ref at);
        _host.V2.StartUsageAt = at;
        _host.Store.NotifyV2Changed();
    }

    private void Select(int index)
    {
        if (_results.Count == 0) return;
        _selected = Math.Clamp(index, 0, _results.Count - 1);
        for (int i = 0; i < _results.Count; i++) _results[i].Row.Background = Brushes.Of(i == _selected ? _palette.Highlight : 0x00000000);
        _results[_selected].Row.StartBringIntoView();
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Escape:
                e.Handled = true;
                if (_search.Text.Length > 0) _search.Text = "";
                else Close();
                break;
            case VirtualKey.Down when _results.Count > 0:
                e.Handled = true;
                Select(_selected + 1);
                break;
            case VirtualKey.Up when _results.Count > 0:
                e.Handled = true;
                Select(_selected - 1);
                break;
            case VirtualKey.Enter when _results.Count > 0:
                e.Handled = true;
                Launch(_results[_selected].App);
                break;
        }
    }

    // ---------------------------------------------------------------- Footer

    /// <summary>The user's name on the left; lock, sleep and the power choices on the right.</summary>
    private Grid Footer()
    {
        var footer = new Grid { Padding = new Thickness(Pad, 0, Pad, 0), BorderBrush = Brushes.Of(_palette.Separator), BorderThickness = new Thickness(0, 0.5, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition());
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var disc = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(15),
            Background = Brushes.Of(_palette.Track),
            Child = new FontIcon { Glyph = "\uE77B", FontFamily = Glyphs, FontSize = 14, Foreground = Brushes.Of(_palette.Text) },
        };
        var name = Text(13, _palette.Text);
        name.Text = SessionActions.UserName;
        footer.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { disc, name } });

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(FooterButton("\uE72E", Strings.Lock, () => Do(SessionActions.Lock)));
        actions.Children.Add(FooterButton("\uE708", Strings.Sleep, () => Do(SessionActions.Sleep)));
        // Restart, shut down and sign out sit one click further, so a stray click can't end the session.
        var power = FooterButton("\uE7E8", Strings.ShutDown, null);
        var menu = new MenuFlyout();
        foreach (var (glyph, text, action) in new (string, string, Action)[]
                 {
                     ("\uE7E8", Strings.ShutDown, SessionActions.ShutDown),
                     ("\uE777", Strings.Restart, SessionActions.Restart),
                     ("\uF3B1", Strings.SignOut, SessionActions.SignOut),
                 })
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) => Do(action);
            menu.Items.Add(item);
        }
        menu.Opened += (_, _) => _holdOpen++;
        menu.Closed += (_, _) => _holdOpen = Math.Max(0, _holdOpen - 1);
        power.Click += (_, _) => menu.ShowAt(power);
        actions.Children.Add(power);
        Grid.SetColumn(actions, 1);
        footer.Children.Add(actions);
        return footer;
    }

    private Button FooterButton(string glyph, string tip, Action? click)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontFamily = Glyphs, FontSize = 15 },
            Width = 38,
            Height = 34,
            Padding = new Thickness(0),
            Background = Brushes.Of(0x00000000),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
        };
        ToolTipService.SetToolTip(button, tip);
        if (click is not null) button.Click += (_, _) => click();
        return button;
    }

    private void Do(Action action)
    {
        Close();
        try
        {
            action();
        }
        catch (Exception e)
        {
            Log.Warn("start menu power: " + e.Message);
        }
    }
}
