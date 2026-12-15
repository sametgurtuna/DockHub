using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Dock;

namespace CustomDock.Widgets;

public sealed class NewsSettings : ObservableObject
{
    private string _feeds = "";

    /// <summary>Feed or site addresses, one per line. A site's address is replaced by the feed it announces.</summary>
    public string Feeds { get => _feeds; set => Set(ref _feeds, value ?? ""); }

    public IReadOnlyList<string> FeedList => Feeds.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public void AddFeed(string url)
    {
        if (FeedList.Contains(url, StringComparer.OrdinalIgnoreCase)) return;
        Feeds = string.Join("\n", FeedList.Append(url));
    }
}

/// <summary>Reads the feeds, finding a site's feed when given a site, and keeps them for 20 minutes.</summary>
public static class NewsService
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly Dictionary<string, (DateTime At, List<FeedItem> Items)> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(20);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 4 * 1024 * 1024,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DockHub (+https://github.com/sametgurtuna/DockHub)");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/rss+xml, application/atom+xml, application/xml;q=0.9, text/html;q=0.8");
        return client;
    }

    /// <summary>The text of a feed or page, in the encoding the feed itself declares (see <see cref="FeedParser.Decode"/>).</summary>
    private static async Task<string> GetTextAsync(Uri uri)
    {
        using var response = await Http.GetAsync(uri);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync();
        return FeedParser.Decode(bytes, response.Content.Headers.ContentType?.CharSet, uri.Host);
    }

    /// <summary>The items of one address and, when it was a site, the feed address found there.</summary>
    public static async Task<(List<FeedItem> Items, string? Found)> ReadAsync(string url, bool force = false)
    {
        if (!force && Cache.TryGetValue(url, out var cached) && DateTime.Now - cached.At < CacheFor) return (cached.Items, null);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException(L.T("Not a web address: {0}", url));
        string text = await GetTextAsync(uri);
        string? found = null;
        if (!FeedParser.LooksLikeFeed(text))
        {
            found = FeedParser.Discover(text, uri).FirstOrDefault() ?? throw new InvalidOperationException(L.T("No feed found on {0}", uri.Host));
            text = await GetTextAsync(new Uri(found));
        }
        var parsed = FeedParser.Parse(text, uri.Host) ?? throw new InvalidOperationException(L.T("{0} isn't a feed", uri.Host));
        var items = parsed.Items.Select(i => string.IsNullOrEmpty(i.Source) ? i with { Source = uri.Host } : i).Take(30).ToList();
        Cache[found ?? url] = (DateTime.Now, items);
        return (items, found);
    }
}

/// <summary>Headlines from news sites and blogs (RSS and Atom): they take turns on the dock, the panel lists the last 20.</summary>
public sealed class NewsWidget : WidgetBase
{
    public const string Icon = "M4,5 H17 V19 H6 A2,2 0 0 1 4,17 Z M17,9 H20 V17 A2,2 0 0 1 18,19 H17 M7,8.5 H14 M7,12 H14 M7,15.5 H11";

    private readonly DispatcherTimer _rotate = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly DispatcherTimer _reload = new() { Interval = TimeSpan.FromMinutes(20) };
    private readonly StackPanel _tickerLayout;
    private readonly TextBlock _tickerSource;
    private readonly TextBlock _tickerTitle;
    private readonly Grid _iconLayout;
    private readonly Popup _popup;
    private readonly StackPanel _panel;
    private NewsSettings _settings = new();
    private List<FeedItem> _items = new();
    private readonly List<string> _errors = new();
    private int _index;
    private bool _loading;

    public NewsWidget()
    {
        Background = Brushes.Transparent;
        _tickerSource = WidgetUi.Text("CaptionText");
        _tickerSource.TextTrimming = TextTrimming.CharacterEllipsis;
        _tickerTitle = WidgetUi.Text("TitleText", L.T("News"), 12.5);
        _tickerTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        _tickerTitle.TextWrapping = TextWrapping.Wrap;
        _tickerTitle.MaxHeight = 34;
        _tickerTitle.RenderTransform = new TranslateTransform();
        _tickerLayout = new StackPanel { Name = "Layout_ticker", Width = 210, VerticalAlignment = VerticalAlignment.Center, Children = { _tickerSource, _tickerTitle } };

        var (disc, _) = WidgetUi.IconDisc("", "AccentOrangeBrush");
        _iconLayout = new Grid { Name = "Layout_icon", Children = { disc } };

        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Wide, L.T("News"), null);
        Content = new Grid { Background = Brushes.Transparent, Children = { _tickerLayout, _iconLayout, _popup } };
        Cursor = System.Windows.Input.Cursors.Hand;
        MouseLeftButtonUp += (_, e) =>
        {
            if (DockDragHelper.JustDragged) return;
            e.Handled = true;
            BuildPanel();
            OpenPopup(_popup);
        };
        _rotate.Tick += (_, _) => Next();
        _reload.Tick += (_, _) => _ = LoadAsync(false);
    }

    protected override void OnAttached()
    {
        if (IsPreview)
        {
            _items = new()
            {
                new(L.T("A new telescope sees the first galaxies"), "https://example.com/1", DateTime.UtcNow.AddMinutes(-12), "Phys.org", null),
                new(L.T("The best laptops of the year"), "https://example.com/2", DateTime.UtcNow.AddHours(-1), "The Verge", null),
            };
            Render();
            return;
        }
        _settings = GetSettings<NewsSettings>();
        _settings.PropertyChanged += OnSettingsChanged;
        _rotate.Start();
        _reload.Start();
        PauseWhileAway(_rotate);
        PauseWhileAway(_reload, () => _ = LoadAsync(false));
        _ = LoadAsync(false);
    }

    protected override void OnDetached()
    {
        _settings.PropertyChanged -= OnSettingsChanged;
        _rotate.Stop();
        _reload.Stop();
    }

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => _ = LoadAsync(false);

    protected override void OnVariantChanged()
    {
        ShowLayout(_tickerLayout, _iconLayout);
        Render();
    }

    /// <summary>The feeds to read: the user's, or the suggestions of the interface language when there are none.</summary>
    private IReadOnlyList<string> Feeds => _settings.FeedList.Count > 0
        ? _settings.FeedList
        : FeedParser.SuggestionsFor(L.Code).Where(s => s.Topic is "News" or "Technology").Take(2).Select(s => s.Url).ToList();

    private async Task LoadAsync(bool force)
    {
        if (IsPreview || _loading) return;
        _loading = true;
        var feeds = Feeds;
        var results = await Task.WhenAll(feeds.Select(async url =>
        {
            try
            {
                var (items, found) = await NewsService.ReadAsync(url, force);
                return (Url: url, Items: items, Found: found, Error: (string?)null);
            }
            catch (Exception ex)
            {
                Log.Warn($"News feed {url} failed: {ex.Message}");
                return (Url: url, Items: new List<FeedItem>(), Found: (string?)null, Error: (string?)(ex is InvalidOperationException ? ex.Message : L.T("{0} couldn't be loaded", HostOf(url))));
            }
        }));
        _loading = false;
        // A site's address becomes the feed found on it, so the next time reads the feed at once.
        var replaced = results.Where(r => r.Found is not null && _settings.FeedList.Contains(r.Url)).ToList();
        if (replaced.Count > 0)
        {
            _settings.PropertyChanged -= OnSettingsChanged;
            _settings.Feeds = string.Join("\n", _settings.FeedList.Select(f => replaced.FirstOrDefault(r => r.Url == f).Found ?? f));
            _settings.PropertyChanged += OnSettingsChanged;
        }
        _errors.Clear();
        _errors.AddRange(results.Select(r => r.Error).OfType<string>());
        _items = FeedParser.Merge(results.Select(r => r.Items), 20);
        _index = 0;
        Render();
    }

    private static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url;

    internal static string Ago(DateTime? published)
    {
        if (published is null) return "";
        var span = DateTime.UtcNow - published.Value;
        if (span.TotalMinutes < 1) return L.T("just now");
        if (span.TotalMinutes < 60) return L.T("{0} min ago", (int)span.TotalMinutes);
        if (span.TotalHours < 24) return L.T("{0} h ago", (int)span.TotalHours);
        return published.Value.ToLocalTime().ToString("d MMM", CultureInfo.CurrentCulture);
    }

    private void Next()
    {
        if (_items.Count < 2 || _popup.IsOpen) return;
        _index = (_index + 1) % Math.Min(_items.Count, 10);
        if (Motion.IsReduced)
        {
            Render();
            return;
        }
        var move = (TranslateTransform)_tickerTitle.RenderTransform;
        var outAnimation = new DoubleAnimation(0, -8, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(160));
        fadeOut.Completed += (_, _) =>
        {
            Render();
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase() });
            _tickerTitle.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
            _tickerSource.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
        };
        move.BeginAnimation(TranslateTransform.YProperty, outAnimation);
        _tickerSource.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(160)));
        _tickerTitle.BeginAnimation(OpacityProperty, fadeOut);
    }

    private void Render()
    {
        var item = _items.Count > 0 ? _items[Math.Min(_index, _items.Count - 1)] : null;
        _tickerSource.Text = item is null ? (_loading ? L.T("Loading…") : _errors.FirstOrDefault() ?? "") : $"{item.Source} · {Ago(item.Published)}";
        _tickerTitle.Text = item?.Title ?? L.T("News");
        ToolTip = item is null ? L.T("News") : $"{item.Title}\n{item.Source}";
        if (_popup.IsOpen) BuildPanel();
        RefreshLarge();
        RefreshCompact();
    }

    public override bool HasLargeView => true;

    /// <summary>Large on the desktop: the headlines themselves, each opening its story.</summary>
    public override FrameworkElement CreateLargeView() => PanelLargeView(L.T("News"), Fill);

    private void BuildPanel()
    {
        _panel.Children.Clear();
        Fill(_panel);
    }

    private void Fill(StackPanel panel)
    {
        if (_items.Count == 0)
            panel.Children.Add(WidgetUi.EmptyState("", _loading ? L.T("Loading…") : L.T("No news yet"),
                _errors.Count > 0 ? string.Join("\n", _errors) : L.T("Add news sites in the widget settings.")));
        foreach (var item in _items)
        {
            var text = new StackPanel();
            text.Children.Add(WidgetUi.Text("CaptionText", $"{item.Source} · {Ago(item.Published)}"));
            var title = WidgetUi.Text("TitleText", item.Title, 13);
            title.TextWrapping = TextWrapping.Wrap;
            title.MaxHeight = 36;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            text.Children.Add(title);
            string link = item.Link;
            var row = WidgetUi.HoverRow(text, () =>
            {
                ClosePopup(_popup);
                WidgetUi.Open(link);
            });
            if (item.Summary is { } summary) row.ToolTip = new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 };
            panel.Children.Add(row);
        }
        if (_items.Count > 0 && _errors.Count > 0) panel.Children.Add(WidgetUi.Note(string.Join("\n", _errors)));
        if (!IsPreview && _settings.FeedList.Count == 0)
            panel.Children.Add(WidgetUi.Note(L.T("Showing suggested sites. Choose your own in the widget settings.")));
        panel.Children.Add(WidgetUi.Buttons(
            (L.T("Refresh"), () => _ = LoadAsync(true)),
            (L.T("Choose sites…"), () =>
            {
                ClosePopup(_popup);
                WidgetItemView.RequestSettings(Item);
            })));
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        tile.ShowGlyph(Descriptor.Icon, "AccentOrangeBrush");
        tile.Text = _items.Count > 0 ? _items[0].Source : null;
    }

    /// <summary>The settings page: the addresses, and suggestions by topic to add with one click.</summary>
    public static FrameworkElement SettingsView(NewsSettings settings)
    {
        var panel = new StackPanel();
        var box = new TextBox { Width = 340, Height = 96, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        box.SetBinding(TextBox.TextProperty, new System.Windows.Data.Binding(nameof(NewsSettings.Feeds)) { Source = settings, UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.LostFocus });
        panel.Children.Add(new SettingRow
        {
            Header = L.T("News sites"),
            Description = L.T("One address per line: a feed (RSS or Atom) or just the site; its feed is found for you. Empty: the suggestions."),
            Content = box,
        });
        foreach (var topic in new[] { "Technology", "Science", "News", "Games" })
        {
            var suggestions = FeedParser.SuggestionsFor(L.Code).Where(s => s.Topic == topic).ToList();
            if (suggestions.Count == 0) continue;
            var chips = new WrapPanel();
            foreach (var suggestion in suggestions)
            {
                var button = new Button { Content = "+ " + suggestion.Name, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 6) };
                button.Click += (_, _) =>
                {
                    settings.AddFeed(suggestion.Url);
                    box.Text = settings.Feeds;
                };
                chips.Children.Add(button);
            }
            panel.Children.Add(new SettingRow { Header = L.T(topic), Content = chips });
        }
        return panel;
    }
}
