using System.Numerics;
using DockHub.Core.Assistant;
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
    private const int PinnedColumns = 6, FrequentCount = 6;
    private static readonly TimeSpan FileSearchDelay = TimeSpan.FromMilliseconds(250);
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
    private readonly List<(StartHit Hit, Border Row)> _results = [];
    private const char AssistantPrefix = '?';
    private bool _chat;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _fileTimer;
    private CancellationTokenSource? _fileSearch;
    private IReadOnlyList<StartHit> _instant = [];
    private string _query = "";
    private Palette _palette;
    private bool _acrylic, _activated, _closed;
    private int _holdOpen, _selected;

    private StartMenuWindow(AppHost host, DockWindow dock, RectInt32? anchor)
    {
        _host = host;
        _dock = dock;
        _anchor = anchor;
        _palette = dock.Palette;
        // Before Build: the list's first fill stops it.
        _fileTimer = host.Ui.CreateTimer();
        _fileTimer.Interval = FileSearchDelay;
        _fileTimer.IsRepeating = false;
        _fileTimer.Tick += (_, _) => _ = SearchFilesAsync();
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

    public IReadOnlyList<string> Shown => _results.Select(r => r.Hit.Title).ToList();

    /// <summary>Measurement: the kinds of the rows shown, in order.</summary>
    public IReadOnlyList<string> ShownKinds => _results.Select(r => r.Hit.Kind.ToString()).ToList();

    public string Sections => string.Join(" ", _content.Children.OfType<TextBlock>().Select(t => t.Text));

    /// <summary>Measurement: types into the search box as the user would.</summary>
    public void Search(string text)
    {
        // The same text again still searches again (something may have changed, as the assistant turned on).
        if (_search.Text == text) Fill();
        else _search.Text = text;
    }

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
        _fileTimer.Stop();
        _fileSearch?.Cancel();
        if (_chat) _host.Assistant.Changed -= OnChatChanged;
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
        _fileTimer.Stop();
        _fileSearch?.Cancel();
        string query = _search.Text.Trim();
        _query = query;
        var usage = _host.V2.StartUsage;
        if (_chat)
        {
            ShowChat();
            return;
        }
        if (query.StartsWith(AssistantPrefix))
        {
            ShowAsk(query[1..].Trim());
            return;
        }
        if (query.Length > 0)
        {
            _instant = StartQuery.Instant(query, s_apps, usage, Pages(), Commands(), Strings.IsTurkish);
            ShowHits(_instant);
            if (query.Length >= WindowsSearchQuery.MinLength && !_instant.Any(h => h.Kind is StartHitKind.Calculation or StartHitKind.Conversion))
                _fileTimer.Start();
            return;
        }
        if (s_apps.Count == 0)
        {
            _content.Children.Add(Note(Strings.LoadingApps));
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

    /// <summary>The rows of a search, the web search last; the first is chosen, so Enter opens it.</summary>
    private void ShowHits(IReadOnlyList<StartHit> hits)
    {
        _content.Children.Clear();
        _results.Clear();
        foreach (var hit in hits) _content.Children.Add(HitRow(hit));
        _content.Children.Add(HitRow(new StartHit(StartHitKind.Web, string.Format(Strings.SearchTheWeb, _query), Strings.OpensYourBrowser,
            StartQuery.WebSearch(_query), 0)));
        Select(0);
    }

    /// <summary>A pause in typing asks the Windows Search index; what it finds joins the rows by how well it matched.</summary>
    private async Task SearchFilesAsync()
    {
        var search = new CancellationTokenSource();
        _fileSearch = search;
        string query = _query;
        try
        {
            var found = await FileSearch.SearchAsync(query, search.Token);
            if (_closed || search.IsCancellationRequested || query != _query || found.Count == 0) return;
            var files = found.Select(f => new StartHit(StartHitKind.File, f.Name,
                f.Modified is { } date ? $"{System.IO.Path.GetDirectoryName(f.Path)} · {date:g}" : System.IO.Path.GetDirectoryName(f.Path),
                f.Path, Math.Max(StartMatch.Score(f.Name, null, query), 25) - 20) { IsFolder = f.IsFolder });
            var chosen = _results.Count > 0 ? _results[_selected].Hit : null;
            ShowHits(StartQuery.Merge(_instant, files));
            if (chosen is not null && _results.FindIndex(r => r.Hit == chosen) is var index and > 0) Select(index);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            Log.Warn("start menu files: " + e.Message);
        }
    }

    /// <summary>DockHub's settings pages, as the search finds them.</summary>
    private static StartEntry[] Pages() =>
    [
        new("dock", Strings.SettingsPage(Strings.PageDock), "dock edge display position size kenar ekran konum boyut settings ayarlar dockhub"),
        new("items", Strings.SettingsPage(Strings.PageItems), "items apps widgets separator öğeler uygulama widget ayraç settings ayarlar dockhub"),
        new("look", Strings.SettingsPage(Strings.PageLook), "look glass theme color görünüm cam tema renk settings ayarlar dockhub"),
        new("behavior", Strings.SettingsPage(Strings.PageBehavior), "behavior startup taskbar language battery davranış başlangıç görev çubuğu dil pil settings ayarlar dockhub"),
        new("keyboard", Strings.SettingsPage(Strings.PageKeyboard), "keyboard hotkeys shortcuts klavye kısayol settings ayarlar dockhub"),
        new("about", Strings.SettingsPage(Strings.PageAbout), "about version update hakkında sürüm güncelleme dockhub"),
    ];

    /// <summary>A few things DockHub does, by name (1.x's launcher commands that 2.0 has).</summary>
    private static StartEntry[] Commands() =>
    [
        new("control-center", Strings.ControlCenter, "quick settings wifi bluetooth kontrol merkezi hızlı ayarlar"),
        new("task-manager", Strings.TaskManager, "processes task manager görev yöneticisi işlemler"),
        new("lock", Strings.LockComputer, "lock kilitle"),
    ];

    /// <summary>A search row: the app's icon or a glyph for its kind, its title, and a second line where it has one.</summary>
    private Border HitRow(StartHit hit)
    {
        UIElement icon = hit.App is { } app ? Icon(app, 24) : hit.Kind == StartHitKind.File ? FileIcon(hit) : new FontIcon
        {
            Glyph = hit.Kind switch
            {
                StartHitKind.Calculation => "\uE8EF",
                StartHitKind.Conversion => "\uE8AB",
                StartHitKind.WindowsSetting => "\uE713",
                StartHitKind.DockHubPage => "\uE8A9",
                StartHitKind.Command => "\uE756",
                StartHitKind.Assistant => "\uE99A",
                _ => "\uE774",
            },
            FontFamily = Glyphs,
            FontSize = 18,
            Width = 24,
            Foreground = Brushes.Of(_palette.TextDim),
        };
        var title = Text(13, _palette.Text);
        title.Text = hit.Title;
        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title } };
        string? detail = hit.Detail ?? hit.Kind switch
        {
            StartHitKind.App => Strings.App,
            StartHitKind.Calculation or StartHitKind.Conversion => Strings.EnterCopies,
            StartHitKind.WindowsSetting => Strings.WindowsSettingsPage,
            StartHitKind.DockHubPage or StartHitKind.Command => "DockHub",
            _ => null,
        };
        if (detail is not null)
        {
            var second = Text(11, _palette.TextDim);
            second.Text = detail;
            lines.Children.Add(second);
        }
        var row = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 5, 8, 5),
            Background = Brushes.Of(0x00000000),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { icon, lines } },
        };
        ToolTipService.SetToolTip(row, hit.Kind == StartHitKind.File ? hit.Target : hit.Title);
        _results.Add((hit, row));
        row.PointerEntered += (_, _) => row.Background = Brushes.Of(_palette.Highlight);
        row.PointerExited += (_, _) =>
        {
            int index = _results.FindIndex(r => ReferenceEquals(r.Row, row));
            row.Background = Brushes.Of(index >= 0 && index == _selected ? _palette.Highlight : 0x00000000);
        };
        row.Tapped += (_, e) =>
        {
            e.Handled = true;
            Run(hit, reveal: false);
        };
        if (hit.App is { } rightApp)
            row.RightTapped += (_, e) =>
            {
                e.Handled = true;
                Menu(rightApp).ShowAt(row, new FlyoutShowOptions { Position = e.GetPosition(row) });
            };
        return row;
    }

    private Image FileIcon(StartHit hit)
    {
        var image = new Image { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center };
        _ = SetIconAsync(image, hit.Target, (int)Math.Ceiling(24 * _dock.DpiScale));
        return image;
    }

    /// <summary>What a row does: opens it, copies it or runs it. Ctrl+Enter shows a file in its folder.</summary>
    private void Run(StartHit hit, bool reveal)
    {
        if (hit.App is { } app)
        {
            Launch(app);
            return;
        }
        if (hit.Kind == StartHitKind.Assistant)
        {
            if (_host.Assistant.NotReady() is not null)
            {
                Close();
                DockHub.Settings.SettingsWindow.Open(_host, "assistant");
            }
            else Ask(hit.Target);
            return;
        }
        Close();
        try
        {
            switch (hit.Kind)
            {
                case StartHitKind.Calculation or StartHitKind.Conversion:
                    var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                    package.SetText(hit.Target);
                    Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
                    break;
                case StartHitKind.DockHubPage:
                    DockHub.Settings.SettingsWindow.Open(_host, hit.Target);
                    break;
                case StartHitKind.Command:
                    RunCommand(hit.Target);
                    break;
                case StartHitKind.File when reveal:
                    ShellLaunch.Start("explorer.exe", $"/select,\"{hit.Target}\"");
                    break;
                default:
                    ShellLaunch.Start(hit.Target);
                    break;
            }
        }
        catch (Exception e)
        {
            Log.Warn("start menu: " + e.Message);
        }
    }

    private void RunCommand(string id)
    {
        switch (id)
        {
            case "control-center":
                DockHub.ControlCenter.ControlCenterWindow.Open(_host);
                break;
            case "task-manager":
                ShellLaunch.Start("taskmgr.exe");
                break;
            case "lock":
                SessionActions.Lock();
                break;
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

    private static bool IsDown(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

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
                else if (_chat) LeaveChat();
                else Close();
                break;
            case VirtualKey.Enter when _chat:
                e.Handled = true;
                Ask(_search.Text);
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
                Run(_results[_selected].Hit, reveal: IsDown(VirtualKey.Control));
                break;
        }
    }

    // ---------------------------------------------------------------- Assistant

    /// <summary>Measurement: whether the chat is shown, and what it shows.</summary>
    public bool InChat => _chat;

    public string ChatText => string.Join(" / ", _content.Children.OfType<FrameworkElement>().Select(Words).Where(t => t.Length > 0));

    private static string Words(FrameworkElement element) => element switch
    {
        TextBlock t => t.Text,
        Border { Child: FrameworkElement child } => Words(child),
        Panel panel => string.Join(" ", panel.Children.OfType<FrameworkElement>().Select(Words).Where(t => t.Length > 0)),
        Button { Content: string text } => "[" + text + "]",
        _ => "",
    };

    /// <summary>Measurement: answers the waiting question as the card's buttons do.</summary>
    public void Decide(bool allow) => _host.Assistant.Decide(allow);

    public void Undo() => _host.Assistant.UndoLast();

    /// <summary>"?" and a question: one row that asks it (or says what is missing: the assistant is off by default).</summary>
    private void ShowAsk(string question)
    {
        string? problem = _host.Assistant.NotReady();
        var hit = problem is not null
            ? new StartHit(StartHitKind.Assistant, Strings.AskAssistant, problem, "", 2000)
            : new StartHit(StartHitKind.Assistant, question.Length == 0 ? Strings.AskAssistant : string.Format(Strings.AskThis, question),
                question.Length == 0 ? Strings.TypeAfterQuestionMark : Strings.AssistantAnswersHere, question, 2000);
        _content.Children.Add(HitRow(hit));
        Select(0);
    }

    /// <summary>Sends a question and shows the conversation in the menu; the search box asks the next one.</summary>
    private void Ask(string text)
    {
        string question = text.Trim().TrimStart(AssistantPrefix).Trim();
        if (question.Length == 0 || _host.Assistant.NotReady() is not null) return;
        if (!_chat)
        {
            _chat = true;
            _host.Assistant.Changed += OnChatChanged;
            _search.PlaceholderText = Strings.AskFollowUp;
        }
        _search.Text = "";
        // The question waits for a change only the user can allow: the menu stays open meanwhile.
        _ = _host.Assistant.AskAsync(question);
        ShowChat();
    }

    private void LeaveChat()
    {
        _chat = false;
        _host.Assistant.Changed -= OnChatChanged;
        _search.PlaceholderText = Strings.SearchApps;
        Fill();
    }

    private void OnChatChanged()
    {
        if (!_closed && _chat) ShowChat();
    }

    private void ShowChat()
    {
        var chat = _host.Assistant;
        _content.Children.Clear();
        _results.Clear();
        foreach (var message in chat.Messages.TakeLast(20))
        {
            if (message.Role == ChatRole.Tool || message.Text.Length == 0) continue;
            _content.Children.Add(Bubble(message.Text, message.Role == ChatRole.User));
        }
        if (chat.Streaming.Length > 0) _content.Children.Add(Bubble(chat.Streaming, user: false));
        else if (chat.IsBusy && chat.Pending is null) _content.Children.Add(Note(Strings.AssistantThinking));
        if (chat.Error is { } error) _content.Children.Add(Note(error));
        if (chat.Pending is { } pending)
        {
            var card = new StackPanel { Spacing = 6 };
            var head = Text(13, _palette.Text, bold: true);
            head.Text = Strings.AssistantWantsTo;
            card.Children.Add(head);
            foreach (string line in pending.Lines)
            {
                var item = Text(13, _palette.Text);
                item.Text = "• " + line;
                card.Children.Add(item);
            }
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
            buttons.Children.Add(ChatButton(Strings.Allow, () => chat.Decide(true), accent: true));
            buttons.Children.Add(ChatButton(Strings.DontAllow, () => chat.Decide(false)));
            card.Children.Add(buttons);
            _content.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12),
                Background = Brushes.Of(_palette.Highlight),
                BorderBrush = Brushes.Of(_palette.Separator),
                BorderThickness = new Thickness(0.5),
                Child = card,
            });
        }
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        if (chat.IsBusy) tools.Children.Add(ChatButton(Strings.Stop, chat.Stop));
        if (chat.CanUndo) tools.Children.Add(ChatButton(Strings.Undo, chat.UndoLast));
        if (!chat.IsBusy && chat.Messages.Count > 0) tools.Children.Add(ChatButton(Strings.ClearChat, chat.Clear));
        if (tools.Children.Count > 0) _content.Children.Add(tools);
        _scroll.UpdateLayout();
        _scroll.ChangeView(null, _scroll.ScrollableHeight, null, true);
    }

    private Border Bubble(string text, bool user)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Foreground = Brushes.Of(user ? 0xFFFFFFFF : _palette.Text),
        };
        return new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 8, 12, 8),
            MaxWidth = PanelWidth * 0.8,
            HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Background = Brushes.Of(user ? _palette.Accent : _palette.Highlight),
            Child = block,
        };
    }

    private Button ChatButton(string text, Action click, bool accent = false)
    {
        var button = new Button { Content = text, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 5, 12, 6) };
        if (accent)
        {
            button.Background = Brushes.Of(_palette.Accent);
            button.Foreground = Brushes.Of(0xFFFFFFFF);
        }
        button.Click += (_, _) =>
        {
            click();
            _search.Focus(FocusState.Programmatic);
        };
        return button;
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
