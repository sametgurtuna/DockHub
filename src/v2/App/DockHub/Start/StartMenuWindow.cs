using System.Numerics;
using DockHub.Core.Assistant;
using DockHub.Core.Design;
using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;
using DockHub.Core.Start;
using DockHub.Dock;
using DockHub.Platform;
using DockHub.UI.Design;
using DockHub.UI.Widgets;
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
internal sealed partial class StartMenuWindow
{
    private const double PanelWidth = 560, PanelHeight = 640, Pad = 16, FooterHeight = 56;
    private const int PinnedColumns = 6, CategoryColumns = 3, FrequentCount = 6, SuggestedCount = 4, RecentCount = 6;
    private static readonly TimeSpan FileSearchDelay = TimeSpan.FromMilliseconds(250);
    private static readonly FontFamily IconFont = new(Glyphs.FontFamily);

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
    private Kit _kit = new(Palette.Dark);
    private IReadOnlyList<RecentItem> _recent = [];
    private string? _openFolder;
    private StartCategory? _openCategory;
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
        _window.AppWindow.HideFromSwitchers();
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

        _recent = RecentFiles.Read(RecentCount);
        Build();
        _root.PreviewKeyDown += OnKey;
        _search.TextChanged += (_, _) => Fill();
        _window.Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated)
            {
                if (_activated && _holdOpen == 0) _host.Ui.TryEnqueue(CloseUnlessPluginStarts);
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

    /// <summary>Apps' names by their app id (a Store app's AUMID, a program's parsing name), for the notification center.</summary>
    public static Dictionary<string, string> AppNamesById()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in s_apps)
            if (app.Launch.StartsWith(DockHub.Core.Apps.AppKey.AppsFolderPrefix, StringComparison.OrdinalIgnoreCase))
                names.TryAdd(app.Launch[DockHub.Core.Apps.AppKey.AppsFolderPrefix.Length..], app.Name);
        return names;
    }

    public IReadOnlyList<string> Shown => _results.Select(r => r.Hit.Title).ToList();

    /// <summary>Measurement: the kinds of the rows shown, in order.</summary>
    public IReadOnlyList<string> ShownKinds => _results.Select(r => r.Hit.Kind.ToString()).ToList();

    /// <summary>The names in the Suggested section (measurement).</summary>
    public IReadOnlyList<string> Suggested { get; private set; } = [];

    public string Sections => string.Join(" ", _content.Children.OfType<TextBlock>().Select(t => t.Text));

    /// <summary>Measurement: types into the search box as the user would.</summary>
    public void Search(string text)
    {
        // The same text again still searches again (something may have changed, as the assistant turned on).
        if (_search.Text == text) Fill();
        else _search.Text = text;
    }

    // ---------------------------------------------------------------- Voice

    private Action? _stopVoice;

    public bool IsClosed => _closed;

    /// <summary>What the search box says when empty (the measurement reads it).</summary>
    public string VoiceLine => _search.PlaceholderText;

    public bool HasText => _search.Text.Length > 0;

    /// <summary>What the empty search box says while listening (and afterwards, when nothing came of it); null: as usual.</summary>
    public void SetVoice(string? line, Action? stop)
    {
        _stopVoice = stop;
        if (!_closed) _search.PlaceholderText = line ?? (_chat ? Strings.AskFollowUp : Strings.SearchApps);
    }

    /// <summary>The words so far, from the recognizer's own thread.</summary>
    public void Heard(string words) => _host.Ui.TryEnqueue(() =>
    {
        if (!_closed && _stopVoice is not null) _search.PlaceholderText = words + "…";
    });

    public void AskAloud(string question) => Ask(question);

    public void AddSpokenNote(string text) => AddNote(text);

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
        _stopVoice?.Invoke();
        _dock.PaletteChanged -= OnPaletteChanged;
        _fileTimer.Stop();
        _fileSearch?.Cancel();
        if (_chat) _host.Assistant.Changed -= OnChatChanged;
        LastClosed = DateTime.UtcNow;
        if (ReferenceEquals(Current, this)) Current = null;
    }

    /// <summary>Another window came to the front: the menu closes, unless it is the web view of the plugin being opened.</summary>
    private void CloseUnlessPluginStarts()
    {
        if (_closed) return;
        nint front = Win32.GetForegroundWindow();
        string name = front == 0 ? "none" : Win32.ClassOf(front);
        if (_plugin is not null && _view is null && (front == 0 || front == ScriptWindow.Current || name.StartsWith("Chrome_WidgetWin", StringComparison.Ordinal)))
        {
            Log.Info($"start menu: kept open while a plugin starts (front: {name})");
            WindowTracker.Activate(_hwnd);
            return;
        }
        if (_plugin is not null) Log.Info($"start menu: closed, another window came to the front ({name})");
        Close();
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
        var area = _dock.WorkArea;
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
        try
        {
            var from = _dock.EdgeOf switch { DockEdge.Top => new Vector2(0, -1), DockEdge.Bottom => new Vector2(0, 1), DockEdge.Left => new Vector2(-1, 0), _ => new Vector2(1, 0) };
            DockHub.UI.Motion.Appear.Rise(_root, _dock.Motion, from);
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
        _root.RequestedTheme = _dock.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        _kit = new Kit(_palette);
        _kit.Popup(_root, _acrylic);
        _kit.TintControls(_root);
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(FooterHeight) });

        // The search box, with the search icon inside it on the left.
        _search.PlaceholderText = Strings.SearchApps;
        _search.FontSize = 15;
        _search.MinHeight = 40;
        _search.Padding = new Thickness(38, 9, 12, 0);
        _search.CornerRadius = new CornerRadius(20);
        var searchIcon = _kit.Icon(Glyphs.Search, 15, _palette.TextDim);
        searchIcon.HorizontalAlignment = HorizontalAlignment.Left;
        searchIcon.Margin = new Thickness(14, 0, 0, 0);
        searchIcon.IsHitTestVisible = false;
        var searchBox = new Grid { Margin = new Thickness(Pad, Pad, Pad, Spacing.S) };
        if (_search.Parent is Grid old) old.Children.Remove(_search);
        searchBox.Children.Add(_search);
        searchBox.Children.Add(searchIcon);
        _searchIcon = searchIcon;
        _pluginChip = PluginChip();
        searchBox.Children.Add(_pluginChip);
        if (_host.V2.VoiceEnabled)
        {
            _search.Padding = new Thickness(38, 9, 44, 0);
            var microphone = new Button
            {
                Content = _kit.Icon(Glyphs.Microphone, 15, _palette.TextDim),
                Background = Brushes.Of(0),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 5, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTipService.SetToolTip(microphone, Strings.VoiceSpeak);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(microphone, Strings.VoiceSpeak);
            microphone.Click += (_, _) => _ = _host.Voice.ListenAsync();
            searchBox.Children.Add(microphone);
        }
        _root.Children.Add(searchBox);
        ShowChip();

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
        // A plugin's mode: what is typed is the plugin's.
        if (_plugin is not null)
        {
            PluginSearch(_search.Text.Trim());
            return;
        }
        if (!_chat && OpenByAlias(_search.Text)) return;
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
            _instant = StartQuery.Instant(query, s_apps, usage, Pages(), Commands(), Strings.Code);
            ShowHits(_instant);
            if (LauncherUnits.TryParseCurrency(query, CurrencyRates.Codes) is { } money) _ = ConvertCurrencyAsync(query, money);
            else if (query.Length >= WindowsSearchQuery.MinLength && !_instant.Any(h => h.Kind is StartHitKind.Calculation or StartHitKind.Conversion or StartHitKind.Emoji or StartHitKind.Note))
                _fileTimer.Start();
            return;
        }
        if (s_apps.Count == 0)
        {
            _content.Children.Add(Note(Strings.LoadingApps));
            return;
        }

        var byId = s_apps.ToDictionary(a => a.Id, a => a, StringComparer.Ordinal);
        var folders = _host.V2.StartFolders;
        if (_openFolder is not null && folders.FirstOrDefault(f => f.Id == _openFolder) is { } open)
        {
            ShowFolder(open, byId);
            return;
        }
        _openFolder = null;
        if (_openCategory is { } chosen && StartSearch.ByCategory(s_apps).FirstOrDefault(c => c.Category.Equals(chosen)) is { Apps.Count: > 0 } inCategory)
        {
            ShowCategory(Strings.Category(inCategory.Category), inCategory.Apps);
            return;
        }
        _openCategory = null;
        // Pinned apps and folders, in their order; an app no longer installed is left out (and stays pinned).
        var tiles = new List<Border>();
        foreach (string id in _host.V2.StartPinned)
        {
            if (StartFolders.Find(folders, id) is { } folder)
            {
                var inside = folder.Apps.Where(byId.ContainsKey).Select(a => byId[a]).ToList();
                if (inside.Count > 0) tiles.Add(FolderTile(folder, inside));
            }
            else if (byId.TryGetValue(id, out var app)) tiles.Add(Tile(app));
        }
        var pinned = _host.V2.StartPinned.Concat(folders.SelectMany(f => f.Apps)).Where(byId.ContainsKey).Select(id => byId[id]).ToList();
        if (tiles.Count > 0)
        {
            _content.Children.Add(Heading(Strings.Pinned));
            _content.Children.Add(TileGrid(tiles));
        }

        WidgetArea();

        var frequent = StartUsage.Frequent(usage, s_apps, FrequentCount);
        var skip = new HashSet<string>(pinned.Select(a => a.Id).Concat(frequent.Select(a => a.Id)), StringComparer.Ordinal);
        var suggested = StartSuggest.ForNow(_host.V2.StartOpens, s_apps, DateTimeOffset.Now, SuggestedCount, skip);
        if (suggested.Count + _recent.Count > 0)
        {
            // Suggested: the apps used at this time of day, then the files used lately; two to a line.
            _content.Children.Add(Heading(Strings.Suggested));
            Suggested = suggested.Select(a => a.Name).Concat(_recent.Select(r => r.Name)).ToList();
            var rows = suggested.Select(a => Row(a, 24, result: false)).Concat(_recent.Select(RecentRow)).ToList();
            var two = new Grid { ColumnSpacing = 4 };
            two.ColumnDefinitions.Add(new ColumnDefinition());
            two.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < rows.Count; i++)
            {
                if (i % 2 == 0) two.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(rows[i], i % 2);
                Grid.SetRow(rows[i], i / 2);
                two.Children.Add(rows[i]);
            }
            _content.Children.Add(two);
        }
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
        _content.Children.Add(CategoryGrid());
    }

    /// <summary>The rows of a search, the web search last; the first is chosen, so Enter opens it.</summary>
    private void ShowHits(IReadOnlyList<StartHit> hits)
    {
        _content.Children.Clear();
        _results.Clear();
        foreach (var hit in hits) _content.Children.Add(HitRow(hit));
        // Emoji and notes answer by themselves; anything else can still be looked up on the web.
        if (!hits.Any(h => h.Kind is StartHitKind.Emoji or StartHitKind.Note))
            _content.Children.Add(HitRow(new StartHit(StartHitKind.Web, string.Format(Strings.SearchTheWeb, _query), Strings.OpensYourBrowser,
            StartQuery.WebSearch(_query), 0)));
        Select(0);
    }

    private static readonly System.Net.Http.HttpClient s_http = CreateHttp();
    private static readonly CurrencyRates s_rates = new((url, cancel) => s_http.GetStringAsync(url, cancel));

    private static System.Net.Http.HttpClient CreateHttp()
    {
        var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DockHub/2 (+https://github.com/sametgurtuna/DockHub)");
        return http;
    }

    /// <summary>"100 usd to try": the rate is asked for (or taken from the last hour's), and the answer goes on top.</summary>
    private async Task ConvertCurrencyAsync(string query, (double Amount, string From, string To) money)
    {
        try
        {
            var rate = await s_rates.RateAsync(money.From, money.To);
            if (_closed || query != _query) return;
            string amount = LauncherUnits.Format(money.Amount);
            if (rate is not { } r)
            {
                ShowHits(StartQuery.Merge(_instant, new[] { new StartHit(StartHitKind.Conversion, $"{amount} {money.From} → {money.To}", Strings.RateUnavailable, "", 999) }));
                return;
            }
            string converted = LauncherUnits.Format(money.Amount * r);
            var hit = new StartHit(StartHitKind.Conversion, $"{amount} {money.From} = {converted} {money.To}", Strings.EnterCopies, converted, 1000);
            ShowHits(StartQuery.Merge(_instant, new[] { hit }));
        }
        catch (Exception e)
        {
            Log.Warn("start menu currency: " + e.Message);
        }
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
        new("windows", Strings.SettingsPage(Strings.L("Windows and scenes")), "windows scenes stage manager zones pencereler sahneler sahne yöneticisi bölgeler settings ayarlar dockhub"),
        new("automations", Strings.SettingsPage(Strings.L("Automations")), "automations rules when otomasyon kural settings ayarlar dockhub"),
        new("focus", Strings.SettingsPage(Strings.L("Focus and screen time")), "focus screen time statistics odak ekran süresi istatistik settings ayarlar dockhub"),
        new("plugins", Strings.SettingsPage(Strings.L("Plugins")), "plugins store extensions eklenti mağaza uzantı settings ayarlar dockhub"),
        new("about", Strings.SettingsPage(Strings.PageAbout), "about version update hakkında sürüm güncelleme dockhub"),
    ];

    /// <summary>A few things DockHub does, by name (1.x's launcher commands that 2.0 has).</summary>
    private IEnumerable<StartEntry> Commands()
    {
        foreach (var command in FixedCommands()) yield return command;
        // 1.x's launcher: scenes by name ("scene work"), and focus mode.
        foreach (var scene in _host.Shared.Scenes)
            yield return new("scene:" + scene.Id, Strings.L("Scene: {0}", scene.Name), "scene desktop windows sahne masaüstü pencereler " + scene.Name);
        bool focusing = _host.FocusIfStarted?.Manual == true;
        const string words = "focus mode concentrate do not disturb odak modu odaklan rahatsız etme";
        if (focusing) yield return new("focus:0", Strings.L("End focus"), words);
        else
        {
            yield return new("focus:-1", Strings.L("Start focus"), words);
            yield return new("focus:25", Strings.L("Start focus") + " · " + Strings.L("For {0} minutes", 25), words + " 25");
            yield return new("focus:50", Strings.L("Start focus") + " · " + Strings.L("For {0} minutes", 50), words + " 50");
        }
        if (_host.FocusIfStarted?.LastPaused is { } paused)
            yield return new("focus-allow", Strings.L("Allow {0} for 5 minutes", paused), words + " allow izin ver " + paused);
        yield return new("focus-sound", Strings.L("Focus sound"), words + " sound rain café forest noise ses yağmur kafe orman");
        yield return new("stage-manager", Strings.L("Stage manager"), "stage manager windows strip sahne yöneticisi pencereler şerit");
        foreach (var command in PluginCommands()) yield return command;
    }

    private static StartEntry[] FixedCommands() =>
    [
        new("control-center", Strings.ControlCenter, "quick settings wifi bluetooth kontrol merkezi hızlı ayarlar"),
        new("task-manager", Strings.TaskManager, "processes task manager görev yöneticisi işlemler"),
        new("lock", Strings.LockComputer, "lock kilitle"),
        new("open-notes", Strings.QuickNotes, "notes quick note notlar hızlı not"),
        new("draw", Strings.L("Draw on the screen"), "draw çiz annotate pen kalem zeichnen dibujar"),
    ];

    /// <summary>A search row: the app's icon or a glyph for its kind, its title, and a second line where it has one.</summary>
    private Border HitRow(StartHit hit)
    {
        var plugin = FindPlugin(hit);
        UIElement icon = plugin is { } p ? PluginIcon(p.Command.Icon ?? p.Plugin.Icon) : hit.App is { } app ? Icon(app, 28) : hit.Kind == StartHitKind.File ? FileIcon(hit)
            : hit.Kind == StartHitKind.Emoji ? new TextBlock { Text = hit.Target, FontSize = 20, Width = 28, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            : _kit.Disc(hit.Kind switch
            {
                StartHitKind.Calculation => Glyphs.Calculator,
                StartHitKind.Conversion => Glyphs.Convert,
                StartHitKind.WindowsSetting => Glyphs.Settings,
                StartHitKind.DockHubPage => Glyphs.Dock,
                StartHitKind.Command => Glyphs.Command,
                StartHitKind.Assistant => Glyphs.Assistant,
                StartHitKind.Note => Glyphs.Note,
                _ => Glyphs.Web,
            }, 28, hit.Kind == StartHitKind.Assistant ? _palette.Accent : _palette.Track, hit.Kind == StartHitKind.Assistant ? null : _palette.Text);
        var title = _kit.Text(hit.Title);
        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title } };
        string? detail = plugin is { } q ? DetailOf(q.Plugin, q.Command) : hit.Detail ?? hit.Kind switch
        {
            StartHitKind.App => Strings.App,
            StartHitKind.Calculation or StartHitKind.Conversion or StartHitKind.Emoji => Strings.EnterCopies,
            StartHitKind.Note => Strings.EnterAddsNote,
            StartHitKind.WindowsSetting => Strings.WindowsSettingsPage,
            StartHitKind.DockHubPage or StartHitKind.Command => "DockHub",
            _ => null,
        };
        if (detail is not null)
        {
            lines.Children.Add(_kit.Text(detail, TypeRamp.Caption, _palette.TextDim));
        }
        var row = _kit.Row(new StackPanel { Orientation = Orientation.Horizontal, Spacing = Spacing.M, Children = { icon, lines } });
        ToolTipService.SetToolTip(row, hit.Kind == StartHitKind.File ? hit.Target : hit.Title);
        _results.Add((hit, row));
        _kit.Hover(row, () => Run(hit, reveal: false), () => RestOf(row));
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
        var image = new Image { Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Center };
        _ = SetIconAsync(image, hit.Target, (int)Math.Ceiling(28 * _dock.DpiScale));
        return image;
    }

    /// <summary>What a row does: opens it, copies it or runs it. Ctrl+Enter shows a file in its folder.</summary>
    private void Run(StartHit hit, bool reveal)
    {
        if (_plugin is not null)
        {
            RunItem(hit, second: reveal);
            return;
        }
        if (FindPlugin(hit) is { } found)
        {
            RunPlugin(found.Plugin, found.Command);
            return;
        }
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
                case StartHitKind.Note:
                    AddNote(hit.Target);
                    break;
                case StartHitKind.Calculation or StartHitKind.Conversion or StartHitKind.Emoji:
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
            case "draw":
                DockHub.Drawing.ScreenDrawing.Toggle(_host);
                break;
            case "stage-manager":
                _host.Shared.StageManager = !_host.Shared.StageManager;
                break;
            case "focus-sound":
                _host.Focus.Sounds.Toggle();
                break;
            case "focus-allow" when _host.FocusIfStarted?.LastPaused is { } paused:
                _host.Focus.Allow(paused);
                break;
            case var scene when scene.StartsWith("scene:", StringComparison.Ordinal):
                _host.Scenes.Open(scene["scene:".Length..]);
                break;
            case var focus when focus.StartsWith("focus:", StringComparison.Ordinal):
                int minutes = int.Parse(focus["focus:".Length..], System.Globalization.CultureInfo.InvariantCulture);
                if (minutes == 0) _host.Focus.End();
                else _host.Focus.Begin(minutes > 0 ? TimeSpan.FromMinutes(minutes) : null);
                break;
            case "open-notes":
                if (!File.Exists(NotesFile)) AddNote(null);
                ShellLaunch.Start(NotesFile);
                break;
        }
    }

    /// <summary>DockHub's notes: a Markdown file in its data folder, one line a note, the newest last.</summary>
    private string NotesFile => Path.Combine(_host.Store.Paths.Data, "notes.md");

    private void AddNote(string? text)
    {
        Directory.CreateDirectory(_host.Store.Paths.Data);
        if (!File.Exists(NotesFile)) File.WriteAllText(NotesFile, "# DockHub " + Strings.QuickNotes + Environment.NewLine + Environment.NewLine);
        if (text is not null) File.AppendAllText(NotesFile, QuickNote.Line(text, DateTime.Now) + Environment.NewLine);
    }

    private TextBlock Heading(string text) => _kit.Heading(text, first: _content.Children.Count == 0);

    // ---------------------------------------------------------------- Widgets

    private readonly Dictionary<string, WidgetView> _widgetViews = [];
    private bool _editingWidgets;

    /// <summary>The widget types offered for the Start menu: those with a panel worth reading, the most useful first.</summary>
    private static readonly string[] StartWidgetTypes =
    [
        "weather", "calendar", "reminders", "todo", "notes", "system", "news", "crypto", "currency", "stocks", "sports",
        "meetings", "habits", "world-clock", "github", "home-assistant", "ai-usage", "media", "clipboard", "battery-devices",
    ];

    /// <summary>
    /// The widget area: each widget's panel (or, without one, its dock view) in a card, two to a line. "Edit" adds and
    /// removes widgets; they run in the widget process as the dock's do.
    /// </summary>
    private void WidgetArea()
    {
        var widgets = _host.V2.StartWidgets;
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Heading(Strings.WidgetsHeading));
        var edit = _kit.Pill(_editingWidgets ? Strings.Done : Strings.Edit, () =>
        {
            _editingWidgets = !_editingWidgets;
            Fill();
        }, _editingWidgets);
        edit.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(edit, 1);
        head.Children.Add(edit);
        _content.Children.Add(head);
        _widgetViews.Clear();
        if (widgets.Count == 0 && !_editingWidgets)
        {
            _content.Children.Add(Note(Strings.StartWidgetsEmpty));
            return;
        }
        var cards = new List<FrameworkElement>();
        foreach (var w in widgets.ToArray())
        {
            var view = new WidgetView(interactive: true);
            string id = w.Id;
            view.Pressed += (action, text) =>
            {
                if (action != DockHub.Core.Protocol.View.OpenPanel) _host.PressWidget(id, action, text);
            };
            _widgetViews[id] = view;
            ShowWidget(id);
            var body = new Grid { MinHeight = 60 };
            body.Children.Add(view.Element);
            if (_editingWidgets)
            {
                var remove = _kit.IconButton(Glyphs.Close, Strings.Remove, () =>
                {
                    _host.RemoveStartWidget(id);
                    Fill();
                }, 28);
                remove.HorizontalAlignment = HorizontalAlignment.Right;
                remove.VerticalAlignment = VerticalAlignment.Top;
                body.Children.Add(remove);
            }
            var card = _kit.Card(new ScrollViewer { Content = body, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Spacing.S);
            cards.Add(card);
        }
        if (cards.Count > 0)
        {
            var two = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
            two.ColumnDefinitions.Add(new ColumnDefinition());
            two.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < cards.Count; i++)
            {
                if (i % 2 == 0) two.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(cards[i], i % 2);
                Grid.SetRow(cards[i], i / 2);
                two.Children.Add(cards[i]);
            }
            _content.Children.Add(two);
        }
        if (_editingWidgets)
        {
            var have = _host.WidgetTypes.ToHashSet();
            var offer = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 132, ItemHeight = 36 };
            foreach (string type in StartWidgetTypes.Where(have.Contains))
                offer.Children.Add(_kit.Pill("+ " + Strings.Widget(type), () =>
                {
                    _host.AddStartWidget(type);
                    Fill();
                }));
            _content.Children.Add(offer);
        }
    }

    private void ShowWidget(string id)
    {
        if (!_widgetViews.TryGetValue(id, out var view)) return;
        var tree = _host.LastWidgetPanel(id) ?? _host.LastWidgetView(id)?.Root;
        if (tree is null) return;
        view.Show(tree, _palette);
        view.Element.HorizontalAlignment = (string?)tree["align"] == "start" ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        view.Element.Margin = new Thickness(6);
    }

    /// <summary>A widget drew again: its card follows, if the menu shows it.</summary>
    public void WidgetChanged(string id)
    {
        if (!_closed) ShowWidget(id);
    }

    /// <summary>Measurement: the Start widgets' texts.</summary>
    public string WidgetSummary => string.Join(" | ", _widgetViews.Values.SelectMany(v => Texts(v.Element)).Where(t => t.Length > 0).Take(16));

    private static IEnumerable<string> Texts(DependencyObject root)
    {
        if (root is TextBlock t) yield return t.Text;
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
            foreach (string s in Texts(VisualTreeHelper.GetChild(root, i))) yield return s;
    }

    private TextBlock Note(string text) => _kit.Note(text);

    /// <summary>A row's color without the pointer: lit while the arrow keys have chosen it.</summary>
    private uint RestOf(Border row)
    {
        int index = _results.FindIndex(r => ReferenceEquals(r.Row, row));
        return index >= 0 && index == _selected ? _palette.Highlight : 0x00000000;
    }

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
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Spacing.M - 2, Children = { Icon(app, icon), _kit.Text(app.Name) } };
        var row = _kit.Row(line, new Thickness(Spacing.S, result ? 6 : 4, Spacing.S, result ? 6 : 4));
        ToolTipService.SetToolTip(row, app.Name);
        Clickable(row, app);
        return row;
    }

    private static Grid TileGrid(IReadOnlyList<Border> tiles)
    {
        var grid = new Grid { ColumnSpacing = 4, RowSpacing = 4 };
        for (int c = 0; c < PinnedColumns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < tiles.Count; i++)
        {
            if (i % PinnedColumns == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(tiles[i], i % PinnedColumns);
            Grid.SetRow(tiles[i], i / PinnedColumns);
            grid.Children.Add(tiles[i]);
        }
        return grid;
    }

    /// <summary>A folder among the pinned apps: up to four of its apps small in a square, its name under it.</summary>
    private Border FolderTile(StartFolder folder, IReadOnlyList<StartApp> apps)
    {
        var minis = new Grid { Width = 40, Height = 40, Padding = new Thickness(4), RowSpacing = 2, ColumnSpacing = 2 };
        minis.ColumnDefinitions.Add(new ColumnDefinition());
        minis.ColumnDefinitions.Add(new ColumnDefinition());
        minis.RowDefinitions.Add(new RowDefinition());
        minis.RowDefinitions.Add(new RowDefinition());
        for (int i = 0; i < Math.Min(4, apps.Count); i++)
        {
            var mini = Icon(apps[i], 14);
            Grid.SetColumn(mini, i % 2);
            Grid.SetRow(mini, i / 2);
            minis.Children.Add(mini);
        }
        var square = new Border { CornerRadius = new CornerRadius(Radius.Item), Background = Brushes.Of(_palette.Track), Child = minis, HorizontalAlignment = HorizontalAlignment.Center };
        var name = _kit.Text(folder.Name, TypeRamp.Caption + 0.5);
        name.HorizontalAlignment = HorizontalAlignment.Center;
        var tile = _kit.Row(new StackPanel { Spacing = 2, Children = { square, name } }, new Thickness(Spacing.XS, Spacing.S, Spacing.XS, Spacing.S));
        tile.CornerRadius = new CornerRadius(Radius.Item);
        ToolTipService.SetToolTip(tile, folder.Name);
        _kit.Hover(tile, () =>
        {
            _openFolder = folder.Id;
            Fill();
        });
        return tile;
    }

    /// <summary>An open folder: back, its name to rename, and its apps.</summary>
    private void ShowFolder(StartFolder folder, IReadOnlyDictionary<string, StartApp> byId)
    {
        var back = _kit.IconButton(Glyphs.ChevronLeft, Strings.Back, CloseFolder);
        var name = new TextBox { Text = folder.Name, FontSize = TypeRamp.Title, MinWidth = 200, BorderThickness = new Thickness(0), Background = Brushes.Of(0x00000000) };
        void Rename()
        {
            string text = name.Text.Trim();
            if (text.Length == 0 || text == folder.Name) return;
            folder.Name = text;
            _host.Store.NotifyV2Changed();
        }
        name.LostFocus += (_, _) => Rename();
        name.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            Rename();
            _search.Focus(FocusState.Programmatic);
        };
        _content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = Spacing.S, Margin = new Thickness(0, 0, 0, Spacing.S), Children = { back, name } });
        var apps = folder.Apps.Where(byId.ContainsKey).Select(id => Tile(byId[id])).ToList();
        _content.Children.Add(TileGrid(apps));
        FolderName = folder.Name;
    }

    /// <summary>Every app by category, 1.x's boxes three to a line: the first apps open from the box, its last corner opens the rest.</summary>
    private Grid CategoryGrid()
    {
        var grid = new Grid { ColumnSpacing = 14, RowSpacing = 14, Margin = new Thickness(0, Spacing.S, 0, Spacing.S) };
        for (int c = 0; c < CategoryColumns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        int i = 0;
        foreach (var (category, apps) in StartSearch.ByCategory(s_apps))
        {
            var box = CategoryBox(category, apps);
            if (i % CategoryColumns == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(box, i % CategoryColumns);
            Grid.SetRow(box, i / CategoryColumns);
            grid.Children.Add(box);
            i++;
        }
        return grid;
    }

    private StackPanel CategoryBox(StartCategory category, IReadOnlyList<StartApp> apps)
    {
        var cells = new Grid();
        for (int n = 0; n < 2; n++)
        {
            cells.ColumnDefinitions.Add(new ColumnDefinition());
            cells.RowDefinitions.Add(new RowDefinition());
        }
        void Open()
        {
            _openCategory = category;
            Fill();
        }
        int alone = apps.Count > 4 ? 3 : apps.Count;
        for (int n = 0; n < alone; n++)
        {
            var app = apps[n];
            var icon = Icon(app, 32);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            Put(_kit.Row(icon), n, app.Name, cell => Clickable(cell, app));
        }
        if (apps.Count > 4)
        {
            var more = new Grid { Width = 34, Height = 34, RowSpacing = 4, ColumnSpacing = 4, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            for (int n = 0; n < 2; n++)
            {
                more.ColumnDefinitions.Add(new ColumnDefinition());
                more.RowDefinitions.Add(new RowDefinition());
            }
            for (int n = 0; n < Math.Min(4, apps.Count - 3); n++)
            {
                var mini = Icon(apps[n + 3], 15);
                Grid.SetColumn(mini, n % 2);
                Grid.SetRow(mini, n / 2);
                more.Children.Add(mini);
            }
            Put(_kit.Row(more), 3, Strings.Category(category), cell => _kit.Hover(cell, Open));
        }
        var box = _kit.Card(cells, Spacing.S);
        box.Height = 138;
        var name = _kit.Text(Strings.Category(category), TypeRamp.Body - 0.5);
        name.HorizontalAlignment = HorizontalAlignment.Center;
        return new StackPanel { Spacing = 8, Children = { box, name } };

        void Put(Border cell, int at, string tip, Action<Border> wire)
        {
            cell.CornerRadius = new CornerRadius(Radius.Item);
            ToolTipService.SetToolTip(cell, tip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cell, tip);
            wire(cell);
            Grid.SetColumn(cell, at % 2);
            Grid.SetRow(cell, at / 2);
            cells.Children.Add(cell);
        }
    }

    /// <summary>An open category: back, its name, and all its apps as tiles.</summary>
    private void ShowCategory(string title, IReadOnlyList<StartApp> apps)
    {
        var back = _kit.IconButton(Glyphs.ChevronLeft, Strings.Back, CloseFolder);
        _content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = Spacing.S, Margin = new Thickness(0, 0, 0, Spacing.S), Children = { back, _kit.Text(title, TypeRamp.Title, strong: true) } });
        _content.Children.Add(TileGrid(apps.Select(Tile).ToList()));
        FolderName = title;
    }

    private void CloseFolder()
    {
        _openFolder = null;
        _openCategory = null;
        FolderName = null;
        Fill();
        _search.Focus(FocusState.Programmatic);
    }

    /// <summary>Shows the category boxes at the end of the list (measurement).</summary>
    public void ShowAll() => _scroll.ChangeView(null, _scroll.ScrollableHeight, null, true);

    /// <summary>The name of the folder open now (measurement).</summary>
    public string? FolderName { get; private set; }

    /// <summary>Puts an app in a new folder, or opens one (measurement).</summary>
    public void FolderTest(string appName)
    {
        if (s_apps.FirstOrDefault(a => a.Name.Equals(appName, StringComparison.OrdinalIgnoreCase)) is not { } app) return;
        if (!StartFolders.IsPinned(_host.V2.StartPinned, _host.V2.StartFolders, app.Id)) _host.V2.StartPinned.Add(app.Id);
        var folder = StartFolders.Create(_host.V2.StartPinned, _host.V2.StartFolders, app.Id, Strings.NewFolderName);
        _openFolder = folder.Id;
        Fill();
    }

    /// <summary>A file or folder used lately: its icon and name, and when it was used as the tooltip.</summary>
    private Border RecentRow(RecentItem item)
    {
        var image = new Image { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center };
        _ = SetIconAsync(image, item.Shortcut, (int)Math.Ceiling(24 * _dock.DpiScale));
        var row = _kit.Row(new StackPanel { Orientation = Orientation.Horizontal, Spacing = Spacing.M - 2, Children = { image, _kit.Text(item.Name) } },
            new Thickness(Spacing.S, 4, Spacing.S, 4));
        ToolTipService.SetToolTip(row, $"{item.Name}\n{item.Used:g}");
        _kit.Hover(row, () =>
        {
            Close();
            ShellLaunch.Start(item.Shortcut);
        });
        return row;
    }

    /// <summary>A pinned app: its icon over its name.</summary>
    private Border Tile(StartApp app)
    {
        var name = _kit.Text(app.Name, TypeRamp.Caption + 0.5);
        name.TextAlignment = TextAlignment.Center;
        name.HorizontalAlignment = HorizontalAlignment.Center;
        var icon = Icon(app, 32);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        var tile = _kit.Row(new StackPanel { Spacing = 6, Children = { icon, name } }, new Thickness(Spacing.XS, Spacing.M - 2, Spacing.XS, Spacing.S));
        tile.CornerRadius = new CornerRadius(Radius.Item);
        ToolTipService.SetToolTip(tile, app.Name);
        Clickable(tile, app);
        return tile;
    }

    /// <summary>Hover shows it; a tap opens the app; a right click pins it, unpins it or puts it on the dock.</summary>
    private void Clickable(Border element, StartApp app)
    {
        _kit.Hover(element, () => Launch(app), () => RestOf(element));
        element.RightTapped += (_, e) =>
        {
            e.Handled = true;
            Menu(app).ShowAt(element, new FlyoutShowOptions { Position = e.GetPosition(element) });
        };
    }

    private MenuFlyout Menu(StartApp app)
    {
        var menu = new MenuFlyout();
        var v2 = _host.V2;
        bool pinned = StartFolders.IsPinned(v2.StartPinned, v2.StartFolders, app.Id);
        var inFolder = v2.StartFolders.FirstOrDefault(f => f.Apps.Contains(app.Id));
        void Changed()
        {
            _host.Store.NotifyV2Changed();
            Fill();
        }
        var pin = new MenuFlyoutItem { Text = pinned ? Strings.UnpinFromStart : Strings.PinToStart, Icon = new FontIcon { Glyph = pinned ? Glyphs.Unpin : Glyphs.Pin } };
        pin.Click += (_, _) =>
        {
            if (pinned) StartFolders.Unpin(v2.StartPinned, v2.StartFolders, app.Id);
            else v2.StartPinned.Add(app.Id);
            Changed();
        };
        menu.Items.Add(pin);
        if (inFolder is not null)
        {
            var take = new MenuFlyoutItem { Text = Strings.TakeOutOfFolder, Icon = new FontIcon { Glyph = Glyphs.Up } };
            take.Click += (_, _) =>
            {
                StartFolders.TakeOut(v2.StartPinned, v2.StartFolders, app.Id);
                if (!v2.StartFolders.Contains(inFolder)) _openFolder = null;
                Changed();
            };
            menu.Items.Add(take);
        }
        // Into a folder: a new one, or one there is.
        var into = new MenuFlyoutSubItem { Text = Strings.MoveToFolder, Icon = new FontIcon { Glyph = Glyphs.Folder } };
        var create = new MenuFlyoutItem { Text = Strings.NewFolder };
        create.Click += (_, _) =>
        {
            StartFolders.Create(v2.StartPinned, v2.StartFolders, app.Id, Strings.NewFolderName);
            Changed();
        };
        into.Items.Add(create);
        foreach (var folder in v2.StartFolders.Where(f => f != inFolder))
        {
            var item = new MenuFlyoutItem { Text = folder.Name };
            item.Click += (_, _) =>
            {
                StartFolders.MoveTo(v2.StartPinned, v2.StartFolders, app.Id, folder);
                Changed();
            };
            into.Items.Add(item);
        }
        menu.Items.Add(into);
        var dock = new MenuFlyoutItem { Text = Strings.AddToDock, Icon = new FontIcon { Glyph = Glyphs.Add } };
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
        StartSuggest.Record(_host.V2.StartOpens, app.Id, DateTimeOffset.Now);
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
        if (OnPluginKey(e)) return;
        switch (e.Key)
        {
            case VirtualKey.Escape:
                e.Handled = true;
                if (_search.Text.Length > 0) _search.Text = "";
                else if (_chat) LeaveChat();
                else if (_openFolder is not null || _openCategory is not null) CloseFolder();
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
            card.Children.Add(_kit.Text(Strings.AssistantWantsTo, strong: true));
            foreach (string line in pending.Lines) card.Children.Add(_kit.Text("• " + line));
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
            buttons.Children.Add(ChatButton(Strings.Allow, () => chat.Decide(true), accent: true));
            buttons.Children.Add(ChatButton(Strings.DontAllow, () => chat.Decide(false)));
            card.Children.Add(buttons);
            _content.Children.Add(_kit.Card(card));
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
            Foreground = Brushes.Of(user ? Accents.TextOn(_palette.Accent) : _palette.Text),
        };
        return new Border
        {
            CornerRadius = new CornerRadius(Radius.Panel),
            Padding = new Thickness(Spacing.M, Spacing.S, Spacing.M, Spacing.S),
            MaxWidth = PanelWidth * 0.8,
            HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Background = Brushes.Of(user ? _palette.Accent : _palette.Highlight),
            Child = block,
        };
    }

    private Button ChatButton(string text, Action click, bool accent = false) => _kit.Pill(text, () =>
    {
        click();
        _search.Focus(FocusState.Programmatic);
    }, accent);

    // ---------------------------------------------------------------- Footer

    /// <summary>The user's name on the left; lock, sleep and the power choices on the right.</summary>
    private Grid Footer()
    {
        var footer = new Grid { Padding = new Thickness(Pad, 0, Pad, 0), BorderBrush = Brushes.Of(_palette.Separator), BorderThickness = new Thickness(0, 0.5, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition());
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var disc = _kit.Disc(Glyphs.User, 30, _palette.Track, _palette.Text);
        var name = _kit.Text(SessionActions.UserName);
        var profile = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Spacing.M - 2, VerticalAlignment = VerticalAlignment.Center, Children = { disc, name } };
        // DockHub's profiles are its workspaces: the one in use beside the name, a click to switch.
        var workspaces = _host.Workspaces;
        if (workspaces.Active is { } active)
        {
            profile.Children.Add(_kit.Text("· " + active.Name, TypeRamp.Caption, _palette.TextDim));
            var choose = new MenuFlyout();
            foreach (var w in workspaces.All)
            {
                var item = new ToggleMenuFlyoutItem { Text = w.Name, IsChecked = w.Id == active.Id };
                string id = w.Id;
                item.Click += (_, _) =>
                {
                    Close();
                    workspaces.Switch(id);
                };
                choose.Items.Add(item);
            }
            choose.Items.Add(new MenuFlyoutSeparator());
            var manage = new MenuFlyoutItem { Text = Strings.PageWorkspaces + "…" };
            manage.Click += (_, _) =>
            {
                Close();
                DockHub.Settings.SettingsWindow.Open(_host, "workspaces");
            };
            choose.Items.Add(manage);
            choose.Opened += (_, _) => _holdOpen++;
            choose.Closed += (_, _) => _holdOpen = Math.Max(0, _holdOpen - 1);
            var button = new Button { Content = profile, Background = Brushes.Of(0), BorderThickness = new Thickness(0), Padding = new Thickness(4, 2, 8, 2), VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(button, Strings.Workspace);
            button.Click += (_, _) => choose.ShowAt(button);
            footer.Children.Add(button);
        }
        else footer.Children.Add(profile);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(FooterButton(Glyphs.Lock, Strings.Lock, () => Do(SessionActions.Lock)));
        actions.Children.Add(FooterButton(Glyphs.Sleep, Strings.Sleep, () => Do(SessionActions.Sleep)));
        // Restart, shut down and sign out sit one click further, so a stray click can't end the session.
        var power = FooterButton(Glyphs.Power, Strings.ShutDown, null);
        var menu = new MenuFlyout();
        foreach (var (glyph, text, action) in new (string, string, Action)[]
                 {
                     (Glyphs.Power, Strings.ShutDown, SessionActions.ShutDown),
                     (Glyphs.Restart, Strings.Restart, SessionActions.Restart),
                     (Glyphs.SignOut, Strings.SignOut, SessionActions.SignOut),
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

    private Button FooterButton(string glyph, string tip, Action? click) => _kit.IconButton(glyph, tip, click);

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
