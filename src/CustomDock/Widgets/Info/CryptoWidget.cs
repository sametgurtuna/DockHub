using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Dock;
using CustomDock.Services;

namespace CustomDock.Widgets;

/// <summary>A price alarm: rings once when the price goes up through (or down through) the threshold.</summary>
public sealed class CryptoAlarm
{
    public string Coin { get; set; } = "BTC";
    public double Price { get; set; }
    public bool Above { get; set; } = true;
}

public sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

public sealed class CryptoSettings : ObservableObject
{
    private string _coins = "BTC, ETH, SOL";
    private string _currency = "USD";
    private List<CryptoAlarm> _alarms = new();

    /// <summary>Symbols separated by commas (BTC, ETH, SOL…).</summary>
    public string Coins { get => _coins; set => Set(ref _coins, value ?? ""); }

    public string Currency { get => _currency; set => Set(ref _currency, value is "TRY" or "EUR" or "USD" ? value : "USD"); }

    public List<CryptoAlarm> Alarms { get => _alarms; set => Set(ref _alarms, value ?? new()); }

    public IReadOnlyList<string> CoinList => Coins.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(c => c.ToUpperInvariant()).Where(CurrencyService.CryptoIds.ContainsKey).Distinct().Take(8).ToList();

    public static IReadOnlyList<Choice<string>> Currencies { get; } = new[] { new Choice<string>("USD", "US dollar ($)"), new Choice<string>("EUR", "Euro (€)"), new Choice<string>("TRY", "Turkish lira (₺)") };

    public void Changed() => OnPropertyChanged(nameof(Alarms));
}

public sealed record CoinMarket(string Symbol, string Name, double Price, double? Change24h, IReadOnlyList<double> Week);

/// <summary>Prices and when they were fetched. <paramref name="Busy"/>: CoinGecko asked to wait, so these are older.</summary>
public sealed record CryptoPrices(List<CoinMarket> Coins, DateTime FetchedAt, bool Busy);

/// <summary>Prices from CoinGecko's markets list (no key): every coin in one request, with a seven-day line.</summary>
public static class CryptoMarkets
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly Dictionary<string, (DateTime At, List<CoinMarket> Coins)> Cache = new();
    private static readonly Dictionary<string, Task<CryptoPrices>> InFlight = new();

    /// <summary>After CoinGecko says "too many requests", no widget asks again before this time.</summary>
    private static DateTime s_busyUntil = DateTime.MinValue;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DockHub (+https://github.com/sametgurtuna/DockHub)");
        return client;
    }

    /// <summary>
    /// The prices, shared by every crypto widget that shows the same coins in the same currency: one request at a time
    /// and kept for four minutes. CoinGecko's free list allows only a few requests a minute; when it is busy the last
    /// prices are given back marked <see cref="CryptoPrices.Busy"/>, and nobody asks again for a minute.
    /// </summary>
    public static Task<CryptoPrices> GetAsync(IReadOnlyList<string> coins, string currency)
    {
        string key = currency + ":" + string.Join(",", coins);
        Cache.TryGetValue(key, out var cached);
        if (cached.Coins is not null && DateTime.Now - cached.At < TimeSpan.FromMinutes(4)) return Task.FromResult(new CryptoPrices(cached.Coins, cached.At, false));
        if (DateTime.Now < s_busyUntil)
            return cached.Coins is not null ? Task.FromResult(new CryptoPrices(cached.Coins, cached.At, true)) : Task.FromResult(new CryptoPrices(new(), DateTime.MinValue, true));
        if (InFlight.TryGetValue(key, out var running)) return running;
        var task = FetchAsync(key, coins, currency, cached);
        InFlight[key] = task;
        task.ContinueWith(_ => InFlight.Remove(key), TaskScheduler.FromCurrentSynchronizationContext());
        return task;
    }

    private static async Task<CryptoPrices> FetchAsync(string key, IReadOnlyList<string> coins, string currency, (DateTime At, List<CoinMarket>? Coins) cached)
    {
        string ids = string.Join(",", coins.Select(c => CurrencyService.CryptoIds[c]));
        string url = $"https://api.coingecko.com/api/v3/coins/markets?vs_currency={currency.ToLowerInvariant()}&ids={ids}&sparkline=true&price_change_percentage=24h";
        using var response = await Http.GetAsync(url);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1);
            s_busyUntil = DateTime.Now + (wait < TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : wait > TimeSpan.FromMinutes(5) ? TimeSpan.FromMinutes(5) : wait);
            return new CryptoPrices(cached.Coins ?? new(), cached.Coins is null ? DateTime.MinValue : cached.At, true);
        }
        response.EnsureSuccessStatusCode();
        var list = Parse(await response.Content.ReadAsStringAsync(), coins);
        var now = DateTime.Now;
        Cache[key] = (now, list);
        return new CryptoPrices(list, now, false);
    }

    internal static List<CoinMarket> Parse(string json, IReadOnlyList<string> order)
    {
        using var document = JsonDocument.Parse(json);
        var byId = new Dictionary<string, CoinMarket>();
        if (document.RootElement.ValueKind != JsonValueKind.Array) return new();
        foreach (var coin in document.RootElement.EnumerateArray())
        {
            if (!coin.TryGetProperty("id", out var id) || !coin.TryGetProperty("current_price", out var price) || price.ValueKind != JsonValueKind.Number) continue;
            double? change = coin.TryGetProperty("price_change_percentage_24h", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDouble() : null;
            var week = new List<double>();
            if (coin.TryGetProperty("sparkline_in_7d", out var spark) && spark.TryGetProperty("price", out var prices))
                foreach (var p in prices.EnumerateArray())
                    if (p.ValueKind == JsonValueKind.Number) week.Add(p.GetDouble());
            string symbol = coin.TryGetProperty("symbol", out var s) ? s.GetString()?.ToUpperInvariant() ?? "" : "";
            string name = coin.TryGetProperty("name", out var n) ? n.GetString() ?? symbol : symbol;
            byId[id.GetString() ?? ""] = new CoinMarket(symbol, name, price.GetDouble(), change, week);
        }
        return order.Select(c => byId.TryGetValue(CurrencyService.CryptoIds[c], out var m) ? m with { Symbol = c } : null).OfType<CoinMarket>().ToList();
    }

    public static string Format(double price, string currency)
    {
        string symbol = currency switch { "EUR" => "€", "TRY" => "₺", _ => "$" };
        string number = price >= 1000 ? price.ToString("N0", CultureInfo.CurrentCulture)
            : price >= 1 ? price.ToString("N2", CultureInfo.CurrentCulture)
            : price.ToString("0.0000##", CultureInfo.CurrentCulture);
        return currency == "TRY" ? $"{number} {symbol}" : $"{symbol}{number}";
    }
}

/// <summary>Cryptocurrency prices with the 24-hour change and a seven-day line, and price alarms that ring in the notch.</summary>
public sealed class CryptoWidget : WidgetBase
{
    public const string Icon = "M12,3 A9,9 0 1 1 12,21 A9,9 0 1 1 12,3 Z M10,7.5 V16.5 M13,7.5 V16.5 M9,8.5 H13.5 A2,2 0 0 1 13.5,12 H9 M9,12 H14 A2.2,2.2 0 0 1 14,15.5 H9";

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(5) };
    private readonly StackPanel _singleLayout;
    private readonly TextBlock _singleSymbol;
    private readonly TextBlock _singlePrice;
    private readonly TextBlock _singleChange;
    private readonly Sparkline _singleChart;
    private readonly StackPanel _listLayout;
    private readonly Popup _popup;
    private readonly StackPanel _panel;
    private CryptoSettings _settings = new();
    private List<CoinMarket> _coins = new();
    private readonly Dictionary<string, double> _last = new();
    private string? _error;
    private DateTime _fetchedAt;
    private bool _busy;

    public CryptoWidget()
    {
        Background = Brushes.Transparent;
        _singleSymbol = WidgetUi.Text("CaptionText", "BTC");
        _singlePrice = WidgetUi.Text("TitleText", "-", 14);
        _singleChange = WidgetUi.Text("CaptionText");
        _singleChart = new Sparkline { Width = 56, Height = 24, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, SecondaryStroke = Brushes.Transparent };
        _singleLayout = new StackPanel
        {
            Name = "Layout_single",
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new StackPanel { Orientation = Orientation.Horizontal, Children = { _singleSymbol, _singleChange } }, _singlePrice } },
                _singleChart,
            },
        };
        _singleChange.Margin = new Thickness(6, 0, 0, 0);
        _listLayout = new StackPanel { Name = "Layout_list", Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Standard, L.T("Crypto"), null);
        Content = new Grid { Background = Brushes.Transparent, Children = { _singleLayout, _listLayout, _popup } };
        Cursor = System.Windows.Input.Cursors.Hand;
        MouseLeftButtonUp += (_, e) =>
        {
            if (DockDragHelper.JustDragged) return;
            e.Handled = true;
            BuildPanel();
            OpenPopup(_popup);
        };
        _timer.Tick += (_, _) => _ = LoadAsync();
    }

    protected override void OnAttached()
    {
        if (IsPreview)
        {
            var random = new Random(3);
            double Walk(double start, int i) => start * (1 + Math.Sin(i / 9.0) * 0.03 + random.NextDouble() * 0.01);
            _coins = new()
            {
                new("BTC", "Bitcoin", 97450, 2.4, Enumerable.Range(0, 60).Select(i => Walk(94000, i)).ToList()),
                new("ETH", "Ethereum", 3620, -1.2, Enumerable.Range(0, 60).Select(i => Walk(3700, i)).ToList()),
            };
            Render();
            return;
        }
        _settings = GetSettings<CryptoSettings>();
        _settings.PropertyChanged += OnSettingsChanged;
        _timer.Start();
        // Price alarms ring in the notch, so the prices keep coming while the dock is hidden when there are alarms.
        PauseWhileAway(_timer, () => _ = LoadAsync());
        _ = LoadAsync();
    }

    protected override bool KeepRunningWhileHidden => !IsPreview && _settings.Alarms.Count > 0;

    protected override void OnDetached()
    {
        _settings.PropertyChanged -= OnSettingsChanged;
        _timer.Stop();
    }

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        RefreshAway();
        if (e.PropertyName == nameof(CryptoSettings.Alarms)) return;
        _last.Clear();
        _ = LoadAsync();
    }

    protected override void OnVariantChanged()
    {
        ShowLayout(_singleLayout, _listLayout);
        Render();
    }

    private string Currency => _settings.Currency;

    private async Task LoadAsync()
    {
        var coins = _settings.CoinList;
        if (coins.Count == 0)
        {
            _coins = new();
            _error = L.T("Add coins in the widget settings (BTC, ETH, SOL…).");
            Render();
            return;
        }
        try
        {
            var prices = await CryptoMarkets.GetAsync(coins, Currency);
            _busy = prices.Busy;
            if (prices.Coins.Count > 0)
            {
                bool fresh = prices.FetchedAt != _fetchedAt;
                _coins = prices.Coins;
                _fetchedAt = prices.FetchedAt;
                if (fresh) CheckAlarms();
            }
            _error = _coins.Count == 0 && _busy ? L.T("CoinGecko is busy right now. Trying again in a minute.") : null;
            // While CoinGecko is busy, try again in a minute rather than in five.
            _timer.Interval = _busy ? TimeSpan.FromMinutes(1) : TimeSpan.FromMinutes(5);
        }
        catch (Exception ex)
        {
            _error = _coins.Count > 0 ? null : L.T("Prices couldn't be loaded.");
            Log.Warn($"Crypto prices failed: {ex.Message}");
        }
        Render();
    }

    private void CheckAlarms()
    {
        foreach (var coin in _coins)
        {
            _last.TryGetValue(coin.Symbol, out double before);
            double? previous = _last.ContainsKey(coin.Symbol) ? before : null;
            foreach (var alarm in _settings.Alarms.Where(a => a.Coin == coin.Symbol))
            {
                if (!PriceAlarm.Crossed(previous, coin.Price, alarm.Price, alarm.Above)) continue;
                string title = alarm.Above ? L.T("{0} is above {1}", coin.Symbol, CryptoMarkets.Format(alarm.Price, Currency))
                                           : L.T("{0} is below {1}", coin.Symbol, CryptoMarkets.Format(alarm.Price, Currency));
                string detail = L.T("Now {0}", CryptoMarkets.Format(coin.Price, Currency));
                LiveActivities.Raise(new LiveAlert(alarm.Above ? "" : "", title, detail, TimeSpan.FromSeconds(10), Array.Empty<LiveAction>()));
                AppServices.Notifications.Show(title, detail, "crypto-" + Item.Id);
            }
            _last[coin.Symbol] = coin.Price;
        }
    }

    private static string Change(double? change) => change is { } c ? $"{(c >= 0 ? "+" : "")}{c.ToString("0.0", CultureInfo.CurrentCulture)}%" : "";

    private static string ChangeBrush(double? change) => change is null ? "TextSecondaryBrush" : change >= 0 ? "AccentGreenBrush" : "AccentRedBrush";

    private void Render()
    {
        var first = _coins.FirstOrDefault();
        _singleSymbol.Text = first?.Symbol ?? (_settings.CoinList.FirstOrDefault() ?? "BTC");
        _singlePrice.Text = first is null ? "-" : CryptoMarkets.Format(first.Price, IsPreview ? "USD" : Currency);
        _singleChange.Text = Change(first?.Change24h);
        _singleChange.SetResourceReference(TextBlock.ForegroundProperty, ChangeBrush(first?.Change24h));
        _singleChart.SetResourceReference(Sparkline.PrimaryStrokeProperty, ChangeBrush(first?.Change24h));
        _singleChart.SetData(first?.Week ?? (IReadOnlyList<double>)Array.Empty<double>(), Array.Empty<double>());

        _listLayout.Children.Clear();
        foreach (var coin in _coins.Take(3))
        {
            var column = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(WidgetUi.Text("CaptionText", coin.Symbol));
            var change = WidgetUi.Text("CaptionText", Change(coin.Change24h));
            change.Margin = new Thickness(5, 0, 0, 0);
            change.SetResourceReference(TextBlock.ForegroundProperty, ChangeBrush(coin.Change24h));
            head.Children.Add(change);
            column.Children.Add(head);
            column.Children.Add(WidgetUi.Text("TitleText", CryptoMarkets.Format(coin.Price, IsPreview ? "USD" : Currency), 13));
            _listLayout.Children.Add(column);
        }
        if (_listLayout.Children.Count == 0) _listLayout.Children.Add(WidgetUi.Text("CaptionText", _error ?? L.T("Loading…")));
        else ((FrameworkElement)_listLayout.Children[^1]).Margin = new Thickness(0);

        ToolTip = _coins.Count == 0 ? _error ?? L.T("Crypto")
            : string.Join("\n", _coins.Select(c => $"{c.Symbol}  {CryptoMarkets.Format(c.Price, IsPreview ? "USD" : Currency)}  {Change(c.Change24h)}"));
        if (_popup.IsOpen) BuildPanel();
        RefreshLarge();
        RefreshCompact();
    }

    private void BuildPanel()
    {
        _panel.Children.Clear();
        Fill(_panel);
    }

    public override bool HasLargeView => true;

    /// <summary>Large on the desktop: what the panel shows, right on the card.</summary>
    public override FrameworkElement CreateLargeView() => PanelLargeView(L.T("Crypto"), Fill);

    private void Fill(StackPanel panel)
    {
        string currency = IsPreview ? "USD" : Currency;
        if (_coins.Count == 0) panel.Children.Add(WidgetUi.EmptyState("", _error ?? L.T("Loading…")));
        foreach (var coin in _coins)
        {
            var grid = new Grid { Margin = new Thickness(4, 4, 4, 4) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            name.Children.Add(WidgetUi.Text("TitleText", coin.Symbol, 13));
            name.Children.Add(WidgetUi.Text("CaptionText", coin.Name));
            grid.Children.Add(name);
            var chart = new Sparkline { Width = 70, Height = 24, Margin = new Thickness(8, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, SecondaryStroke = Brushes.Transparent };
            chart.SetResourceReference(Sparkline.PrimaryStrokeProperty, ChangeBrush(coin.Change24h));
            chart.SetData(coin.Week, Array.Empty<double>());
            Grid.SetColumn(chart, 1);
            grid.Children.Add(chart);
            var price = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            var value = WidgetUi.Text("TitleText", CryptoMarkets.Format(coin.Price, currency), 13);
            value.HorizontalAlignment = HorizontalAlignment.Right;
            price.Children.Add(value);
            var change = WidgetUi.Text("CaptionText", Change(coin.Change24h));
            change.HorizontalAlignment = HorizontalAlignment.Right;
            change.SetResourceReference(TextBlock.ForegroundProperty, ChangeBrush(coin.Change24h));
            price.Children.Add(change);
            Grid.SetColumn(price, 2);
            grid.Children.Add(price);
            panel.Children.Add(grid);
        }

        if (_busy && _coins.Count > 0)
            panel.Children.Add(WidgetUi.Note(L.T("Prices from {0}. CoinGecko is busy, so they'll be updated in a minute.", _fetchedAt.ToString("t", CultureInfo.CurrentCulture))));
        if (!IsPreview && _coins.Count > 0) panel.Children.Add(AlarmEditor());
        panel.Children.Add(WidgetUi.Note(L.T("Prices from CoinGecko, every 5 minutes. The line shows the last seven days.")));
    }

    /// <summary>The alarms, and a row to add one: coin, above or below, price.</summary>
    private UIElement AlarmEditor()
    {
        var box = new StackPanel();
        var header = WidgetUi.Text("CaptionText", L.T("Price alarms"));
        header.Margin = new Thickness(4, 10, 0, 4);
        header.FontWeight = FontWeights.SemiBold;
        box.Children.Add(header);
        foreach (var alarm in _settings.Alarms.ToList())
        {
            var row = new Grid { Margin = new Thickness(4, 2, 4, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = WidgetUi.Text("TitleText", $"{alarm.Coin} {(alarm.Above ? "≥" : "≤")} {CryptoMarkets.Format(alarm.Price, Currency)}", 12.5);
            text.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(text);
            var remove = WidgetUi.IconButton("", L.T("Remove"), 24, 10);
            remove.Click += (_, _) =>
            {
                _settings.Alarms.Remove(alarm);
                _settings.Changed();
                BuildPanel();
            };
            Grid.SetColumn(remove, 1);
            row.Children.Add(remove);
            box.Children.Add(row);
        }

        var add = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 4, 4, 0) };
        var coin = new ComboBox { Width = 72, ItemsSource = _coins.Select(c => c.Symbol).ToList(), SelectedIndex = 0, Margin = new Thickness(0, 0, 6, 0) };
        var direction = new ComboBox
        {
            Width = 90,
            ItemsSource = new[] { new Choice<bool>(true, L.T("above")), new Choice<bool>(false, L.T("below")) },
            SelectedIndex = 0,
            Margin = new Thickness(0, 0, 6, 0),
        };
        var price = new TextBox { Width = 90, Margin = new Thickness(0, 0, 6, 0), VerticalContentAlignment = VerticalAlignment.Center };
        var button = new Button { Content = L.T("Add"), Padding = new Thickness(10, 3, 10, 3) };
        void Add()
        {
            if (coin.SelectedItem is not string symbol || direction.SelectedItem is not Choice<bool> above) return;
            if (!double.TryParse(price.Text.Replace(" ", ""), NumberStyles.Float, CultureInfo.CurrentCulture, out double value)
                && !double.TryParse(price.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || value <= 0) return;
            _settings.Alarms.Add(new CryptoAlarm { Coin = symbol, Above = above.Value, Price = value });
            _settings.Changed();
            BuildPanel();
        }
        button.Click += (_, _) => Add();
        price.KeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            e.Handled = true;
            Add();
        };
        // Start from the current price, so a small change makes an alarm.
        coin.SelectionChanged += (_, _) =>
        {
            if (coin.SelectedItem is string s && _coins.FirstOrDefault(c => c.Symbol == s) is { } market)
                price.Text = Math.Round(market.Price, market.Price >= 1 ? 0 : 4).ToString(CultureInfo.CurrentCulture);
        };
        if (_coins.Count > 0) price.Text = Math.Round(_coins[0].Price, _coins[0].Price >= 1 ? 0 : 4).ToString(CultureInfo.CurrentCulture);
        add.Children.Add(coin);
        add.Children.Add(direction);
        add.Children.Add(price);
        add.Children.Add(button);
        box.Children.Add(add);
        return box;
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        var first = _coins.FirstOrDefault();
        tile.ShowGlyph(Descriptor.Icon, ChangeBrush(first?.Change24h));
        tile.Text = first is null ? null : Change(first.Change24h);
    }
}
