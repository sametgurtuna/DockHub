using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Feeds;
using DockHub.Core.Protocol;
using DockHub.Core.Settings;
using DockHub.Core.Sky;
using DockHub.Core.Start;

namespace DockHub.Widgets.BuiltIn;

/// <summary>A price with its change and recent history, for the market widgets.</summary>
public sealed record Quote(string Symbol, double Price, double? Change, IReadOnlyList<double> History);

internal static class Markets
{
    /// <summary>"BTC, ETH; sol" as BTC ETH SOL: upper case, in order, no repeats, at most eight.</summary>
    public static List<string> Split(string? text, Func<string, bool> valid)
        => [.. (text ?? "").Split([',', ';', ' ', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim().ToUpperInvariant()).Where(valid).Distinct().Take(8)];

    public static string Price(double value) => value switch
    {
        >= 1000 => value.ToString("#,0", CultureInfo.CurrentCulture),
        >= 1 => value.ToString("#,0.00", CultureInfo.CurrentCulture),
        _ => value.ToString("0.####", CultureInfo.CurrentCulture),
    };

    public static string Change(double? change) => change is double c ? (c >= 0 ? "▲ " : "▼ ") + Math.Abs(c).ToString("0.0", CultureInfo.CurrentCulture) + "%" : "";

    public static string Tone(double? change) => change switch { > 0 => "good", < 0 => "bad", _ => "dim" };

    /// <summary>History scaled between its own low and high.</summary>
    public static IEnumerable<double> Scaled(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return [];
        double low = values.Min(), high = values.Max(), span = high - low;
        return values.Select(v => span <= 0 ? 0.5 : (v - low) / span);
    }
}

/// <summary>
/// Quotes in a dock widget: one (the first) or a list. The panel lists them all and takes a new list typed in.
/// <see cref="Fetch"/> reads them; the subclasses say from where.
/// </summary>
public abstract class QuoteWidget : Widget
{
    private List<Quote> _quotes = [];
    private string? _error;

    protected abstract string Title { get; }
    protected abstract string ListKey { get; }
    protected abstract string DefaultList { get; }
    protected abstract string Hint { get; }
    protected abstract TimeSpan Every { get; }
    protected abstract bool Valid(string symbol);
    protected abstract Task<List<Quote>> Fetch(IReadOnlyList<string> symbols);
    protected virtual string Unit => "";
    protected virtual string Source => "";

    protected List<string> Symbols => Markets.Split(Context.Settings.GetString(ListKey) ?? DefaultList, Valid);

    public override void Start()
    {
        Render();
        Refresh();
        Context.Every(Every, Refresh);
    }

    private void Refresh()
    {
        var symbols = Symbols;
        if (symbols.Count == 0)
        {
            _quotes = [];
            Render();
            return;
        }
        Context.Run(() => Fetch(symbols), quotes =>
        {
            _quotes = quotes;
            _error = quotes.Count == 0 ? T("No prices", "Fiyat yok") : null;
            Render();
        }, e =>
        {
            _error = T("Offline", "Bağlantı yok");
            Context.Log(ListKey + ": " + e.Message);
            Render();
        });
    }

    public override void OnInput(string action, string text)
    {
        if (action != "list") return;
        var symbols = Markets.Split(text, Valid);
        if (symbols.Count == 0) return;
        Context.Settings[ListKey] = string.Join(", ", symbols);
        Context.SaveSettings();
        _quotes = [];
        Render();
        Refresh();
    }

    protected void Render()
    {
        bool list = Context.Variant == "list" && !Context.Globals.Compact;
        JsonObject view;
        double width;
        if (_quotes.Count == 0)
        {
            view = View.Button(View.OpenPanel, View.Column(0, View.Text(Symbols.FirstOrDefault() ?? Title, "caption", "dim"), View.Text(_error ?? "…", "body", "dim")));
            width = Context.Globals.Compact ? 48 : 80;
        }
        else if (Context.Globals.Compact)
        {
            var q = _quotes[0];
            view = View.Button(View.OpenPanel, View.Column(0, View.Text(Ui.Short(q.Symbol, 5), "caption", "dim"), View.Text(Markets.Change(q.Change).Replace(" ", ""), "caption", Markets.Tone(q.Change))));
            width = 48;
        }
        else if (list)
        {
            var shown = _quotes.Take(3).ToList();
            view = View.Button(View.OpenPanel, View.Row(12, [.. shown.Select(q => View.Column(0,
                View.Row(4, View.Text(Ui.Short(q.Symbol, 6), "caption", "dim"), View.Text(Markets.Change(q.Change), "caption", Markets.Tone(q.Change))),
                View.Text(Markets.Price(q.Price), "body")))]));
            width = 16 + shown.Count * 92;
        }
        else
        {
            var q = _quotes[0];
            view = View.Button(View.OpenPanel, View.Column(0,
                View.Row(4, View.Text(Ui.Short(q.Symbol, 8), "caption", "dim"), View.Text(Markets.Change(q.Change), "caption", Markets.Tone(q.Change))),
                View.Text(Markets.Price(q.Price) + Unit, "body")));
            width = Math.Max(96, 20 + (Markets.Price(q.Price) + Unit).Length * 8);
        }
        var rows = _quotes.Select(q => View.Row(10,
            View.Text(Ui.Short(q.Symbol, 10), "body"),
            View.Text(Markets.Price(q.Price) + Unit, "body"),
            View.Text(Markets.Change(q.Change), "caption", Markets.Tone(q.Change)),
            q.History.Count > 1 ? View.Spark(Markets.Scaled(q.History), Markets.Tone(q.Change)) : null));
        var panel = Ui.Panel(8, new JsonObject?[] { Ui.Header(Title, _error ?? Source) }
            .Concat(rows)
            .Append(View.Input("list", "", Hint)));
        Context.Show(view, width, panel);
    }
}

/// <summary>Coin prices from CoinGecko (1.x's "crypto": coins and currency in settings), every five minutes.</summary>
public sealed class CryptoWidget : QuoteWidget
{
    private string Currency => Context.Settings.GetString("currency") is "EUR" or "TRY" ? Context.Settings.GetString("currency")! : "USD";

    protected override string Title => T("Crypto", "Kripto");
    protected override string ListKey => "coins";
    protected override string DefaultList => "BTC, ETH, SOL";
    protected override string Hint => T("Coins, e.g. BTC, ETH, SOL", "Coinler, ör. BTC, ETH, SOL");
    protected override TimeSpan Every => TimeSpan.FromMinutes(5);
    protected override string Source => "CoinGecko, " + Currency;
    protected override string Unit => Currency switch { "EUR" => " €", "TRY" => " ₺", _ => " $" };

    protected override bool Valid(string symbol) => CurrencyRates.Coins.ContainsKey(symbol) && !symbol.StartsWith("USD", StringComparison.Ordinal);

    public override void OnAction(string action)
    {
        if (!action.StartsWith("currency:", StringComparison.Ordinal)) return;
        Context.Settings["currency"] = action[9..];
        Context.SaveSettings();
        Render();
    }

    protected override async Task<List<Quote>> Fetch(IReadOnlyList<string> symbols)
    {
        string ids = string.Join(",", symbols.Select(s => CurrencyRates.Coins[s]));
        string url = $"https://api.coingecko.com/api/v3/coins/markets?vs_currency={Currency.ToLowerInvariant()}&ids={ids}&sparkline=true&price_change_percentage=24h";
        return Parse(await Net.Json(url, TimeSpan.FromMinutes(4)).ConfigureAwait(false), symbols);
    }

    public static List<Quote> Parse(JsonNode? root, IReadOnlyList<string> order)
    {
        var found = new Dictionary<string, Quote>(StringComparer.OrdinalIgnoreCase);
        if (root is JsonArray coins)
            foreach (var coin in coins.OfType<JsonObject>())
            {
                string symbol = (Net.Str(coin["symbol"]) ?? "").ToUpperInvariant();
                if (Net.Num(coin["current_price"]) is not double price) continue;
                var history = coin["sparkline_in_7d"]?["price"] is JsonArray points ? points.Select(Net.Num).OfType<double>().TakeLast(56).ToList() : [];
                found[symbol] = new(symbol, price, Net.Num(coin["price_change_percentage_24h"]), history);
            }
        return [.. order.Where(found.ContainsKey).Select(s => found[s])];
    }
}

/// <summary>Exchange rates from the ECB through Frankfurter (1.x's "currency": base and targets), with two weeks of history.</summary>
public sealed class CurrencyWidget : QuoteWidget
{
    private string Base => Context.Settings.GetString("base") is { Length: 3 } b && CurrencyRates.Fiat.Contains(b) ? b.ToUpperInvariant() : "USD";

    protected override string Title => T("Exchange rates", "Döviz kurları");
    protected override string ListKey => "targets";
    protected override string DefaultList => "TRY, EUR";
    protected override string Hint => T("Currencies, e.g. TRY, EUR, GBP", "Para birimleri, ör. TRY, EUR, GBP");
    protected override TimeSpan Every => TimeSpan.FromHours(1);
    protected override string Source => T("1 ", "1 ") + Base + ", ECB";

    protected override bool Valid(string symbol) => CurrencyRates.Fiat.Contains(symbol) && symbol != Base;

    public override void OnAction(string action)
    {
        if (!action.StartsWith("base:", StringComparison.Ordinal)) return;
        Context.Settings["base"] = action[5..];
        Context.SaveSettings();
        Render();
    }

    protected override async Task<List<Quote>> Fetch(IReadOnlyList<string> symbols)
    {
        string from = DateTime.Today.AddDays(-14).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string url = $"https://api.frankfurter.dev/v1/{from}..?base={Base}&symbols={string.Join(",", symbols)}";
        return Parse(await Net.Json(url, TimeSpan.FromMinutes(50)).ConfigureAwait(false), Base, symbols);
    }

    /// <summary>Frankfurter's series ({ rates: { "2026-12-01": { "TRY": 34.1 } } }): the last day, its change from the day before.</summary>
    public static List<Quote> Parse(JsonNode? root, string from, IReadOnlyList<string> order)
    {
        if (root?["rates"] is not JsonObject days) return [];
        var ordered = days.OrderBy(d => d.Key, StringComparer.Ordinal).ToList();
        var quotes = new List<Quote>();
        foreach (string symbol in order)
        {
            var history = ordered.Select(d => Net.Num(d.Value?[symbol])).OfType<double>().ToList();
            if (history.Count == 0) continue;
            double? change = history.Count > 1 && history[^2] != 0 ? (history[^1] - history[^2]) / history[^2] * 100 : null;
            quotes.Add(new($"{from}/{symbol}", history[^1], change, history));
        }
        return quotes;
    }
}

/// <summary>Daily stock prices from Stooq (1.x's "stocks": symbols), delayed, every fifteen minutes.</summary>
public sealed class StocksWidget : QuoteWidget
{
    protected override string Title => T("Stocks", "Hisseler");
    protected override string ListKey => "symbols";
    protected override string DefaultList => "AAPL, MSFT";
    protected override string Hint => T("Symbols, e.g. AAPL, MSFT, ^SPX", "Semboller, ör. AAPL, MSFT, ^SPX");
    protected override TimeSpan Every => TimeSpan.FromMinutes(15);
    protected override string Source => T("Stooq, delayed", "Stooq, gecikmeli");

    protected override bool Valid(string symbol) => StooqSymbol(symbol) is not null;

    /// <summary>Stooq's name for a symbol ("AAPL" is "aapl.us"); null for text that isn't one.</summary>
    public static string? StooqSymbol(string symbol)
    {
        string s = symbol.Trim().ToLowerInvariant();
        if (s.Length is 0 or > 20 || !s.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '^' or '-' or '_')) return null;
        return s.StartsWith('^') || s.Contains('.') ? s : s + ".us";
    }

    protected override async Task<List<Quote>> Fetch(IReadOnlyList<string> symbols)
    {
        var quotes = new List<Quote>();
        foreach (string symbol in symbols)
        {
            string from = DateTime.Today.AddDays(-30).ToString("yyyyMMdd", CultureInfo.InvariantCulture), to = DateTime.Today.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            string url = $"https://stooq.com/q/d/l/?s={Uri.EscapeDataString(StooqSymbol(symbol)!)}&i=d&d1={from}&d2={to}";
            try
            {
                if (Parse(symbol, await Net.Text(url, TimeSpan.FromMinutes(14)).ConfigureAwait(false)) is { } quote) quotes.Add(quote);
            }
            catch (HttpRequestException) when (quotes.Count > 0 || symbol != symbols[^1]) { }
        }
        return quotes;
    }

    /// <summary>A quote from Stooq's daily CSV (Date,Open,High,Low,Close,Volume); null for "No data".</summary>
    public static Quote? Parse(string symbol, string csv)
    {
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 2) return null;
        var header = lines[0].Split(',');
        int date = Array.FindIndex(header, h => h.Equals("Date", StringComparison.OrdinalIgnoreCase));
        int close = Array.FindIndex(header, h => h.Equals("Close", StringComparison.OrdinalIgnoreCase));
        if (date < 0 || close < 0) return null;
        var days = new List<(string Date, double Close)>();
        foreach (var line in lines.Skip(1))
        {
            var f = line.Split(',');
            if (f.Length > Math.Max(date, close) && double.TryParse(f[close], NumberStyles.Float, CultureInfo.InvariantCulture, out double c) && c > 0) days.Add((f[date], c));
        }
        if (days.Count == 0) return null;
        days.Sort((a, b) => string.CompareOrdinal(a.Date, b.Date));
        double? change = days.Count > 1 ? (days[^1].Close - days[^2].Close) / days[^2].Close * 100 : null;
        return new(symbol.ToUpperInvariant(), days[^1].Close, change, [.. days.Select(d => d.Close)]);
    }
}

/// <summary>
/// Headlines from news feeds (1.x's "news": feeds, one per line; the language's suggestions when there are none). The
/// dock shows one at a time; the panel lists them and opens one in the browser.
/// </summary>
public sealed class NewsWidget : Widget
{
    private List<FeedItem> _items = [];
    private int _shown;
    private string? _error;

    private List<string> Feeds()
    {
        var mine = (Context.Settings.GetString("feeds") ?? "").Split(['\n', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https").Take(6).ToList();
        if (mine.Count > 0) return mine;
        string language = Context.Globals.Turkish ? "tr" : "en";
        return [.. FeedParser.SuggestionsFor(language).Where(s => s.Topic is "News" or "Technology").Take(2).Select(s => s.Url)];
    }

    public override void Start()
    {
        Render();
        Refresh();
        Context.Every(TimeSpan.FromMinutes(20), Refresh);
        Context.Every(TimeSpan.FromSeconds(12), () =>
        {
            if (_items.Count < 2) return;
            _shown = (_shown + 1) % Math.Min(_items.Count, 8);
            Render();
        });
    }

    private void Refresh()
    {
        var feeds = Feeds();
        Context.Run(async () =>
        {
            var lists = new List<List<FeedItem>>();
            foreach (string url in feeds)
            {
                try
                {
                    var bytes = await Net.Bytes(url, TimeSpan.FromMinutes(18)).ConfigureAwait(false);
                    if (FeedParser.Parse(FeedParser.Decode(bytes, null, new Uri(url).Host), new Uri(url).Host) is { } feed) lists.Add(feed.Items);
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Xml.XmlException) { }
            }
            return FeedParser.Merge(lists, 12);
        }, items =>
        {
            _items = items;
            _error = items.Count == 0 ? T("No headlines", "Başlık yok") : null;
            _shown = 0;
            Render();
        });
    }

    public override void OnAction(string action)
    {
        if (!action.StartsWith("open:", StringComparison.Ordinal) || !int.TryParse(action[5..], CultureInfo.InvariantCulture, out int i) || i < 0 || i >= _items.Count) return;
        // Only web pages, never a file or a program a feed might name.
        if (!Uri.TryCreate(_items[i].Link, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Context.Log("open a headline: " + e.Message); }
    }

    public override void OnInput(string action, string text)
    {
        if (action != "feed" || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
        var mine = (Context.Settings.GetString("feeds") ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (!mine.Contains(uri.AbsoluteUri)) mine.Add(uri.AbsoluteUri);
        Context.Settings["feeds"] = string.Join("\n", mine.TakeLast(6));
        Context.SaveSettings();
        Refresh();
    }

    private string Age(DateTime? published)
    {
        if (published is not { } p) return "";
        var age = DateTime.UtcNow - p.ToUniversalTime();
        return age.TotalMinutes < 60 ? T($"{Math.Max(1, (int)age.TotalMinutes)} min", $"{Math.Max(1, (int)age.TotalMinutes)} dk")
            : age.TotalHours < 24 ? T($"{(int)age.TotalHours} h", $"{(int)age.TotalHours} sa") : T($"{(int)age.TotalDays} d", $"{(int)age.TotalDays} g");
    }

    private void Render()
    {
        var item = _items.Count > 0 ? _items[Math.Min(_shown, _items.Count - 1)] : null;
        JsonObject view = Context.Variant == "icon" || Context.Globals.Compact
            ? View.Button(View.OpenPanel, View.Glyph(0xE789, 18, item is null ? "dim" : "accent"))
            : View.Button(View.OpenPanel, View.Row(8, View.Glyph(0xE789, 14, "accent"),
                View.Column(0, View.Text(item is null ? _error ?? "…" : Ui.Short(item.Title, 34), "body"), View.Text(item is null ? T("News", "Haberler") : item.Source + (Age(item.Published) is { Length: > 0 } a ? " · " + a : ""), "caption", "dim"))));
        var rows = _items.Take(10).Select((it, i) => View.Button("open:" + i, Ui.Panel(1,
            View.Wrap(Ui.Short(it.Title, 140)),
            View.Text(it.Source + (Age(it.Published) is { Length: > 0 } a ? " · " + a : ""), "caption", "dim"))));
        var panel = Ui.Panel(8, new JsonObject?[] { Ui.Header(T("News", "Haberler"), _error) }
            .Concat(rows)
            .Append(View.Input("feed", "", T("Add a feed address", "Bir besleme adresi ekleyin"))));
        Context.Show(view, Context.Variant == "icon" || Context.Globals.Compact ? 44 : 260, panel);
    }
}

/// <summary>
/// The next public holidays of a country (1.x's "holidays": country, the PC's region by default) from Nager.Date, kept
/// for twelve hours.
/// </summary>
public sealed class HolidaysWidget : Widget
{
    private List<(DateOnly Day, string Name)> _days = [];
    private string? _error;

    private string Country => Context.Settings.GetString("country") is { Length: 2 } c && c.All(char.IsAsciiLetter) ? c.ToUpperInvariant()
        : RegionInfo.CurrentRegion.TwoLetterISORegionName is { Length: 2 } r && r.All(char.IsAsciiLetter) ? r.ToUpperInvariant() : "TR";

    public override void Start()
    {
        Render();
        Refresh();
        Context.Every(TimeSpan.FromHours(12), Refresh);
        Context.Every(TimeSpan.FromMinutes(30), Render);
    }

    private void Refresh()
    {
        string country = Country;
        int year = DateTime.Today.Year;
        Context.Run(async () =>
        {
            var all = new List<(DateOnly, string)>();
            foreach (int y in new[] { year, year + 1 })
                all.AddRange(Parse(await Net.Json($"https://date.nager.at/api/v3/PublicHolidays/{y}/{country}", TimeSpan.FromHours(11)).ConfigureAwait(false)));
            return all;
        }, days =>
        {
            _days = days;
            _error = days.Count == 0 ? T("No holidays found", "Tatil bulunamadı") : null;
            Render();
        }, _ =>
        {
            _error = T("Offline", "Bağlantı yok");
            Render();
        });
    }

    /// <summary>Nager.Date's list: [{ date, localName, name }], each day once.</summary>
    public static List<(DateOnly Day, string Name)> Parse(JsonNode? root)
    {
        var list = new List<(DateOnly, string)>();
        if (root is not JsonArray days) return list;
        foreach (var day in days.OfType<JsonObject>())
            if (DateOnly.TryParseExact(Net.Str(day["date"]), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                && list.All(d => d.Item1 != date))
                list.Add((date, Net.Str(day["localName"]) ?? Net.Str(day["name"]) ?? "?"));
        return list;
    }

    public override void OnInput(string action, string text)
    {
        text = text.Trim().ToUpperInvariant();
        if (action != "country" || text.Length != 2 || !text.All(char.IsAsciiLetter)) return;
        Context.Settings["country"] = text;
        Context.SaveSettings();
        _days = [];
        Render();
        Refresh();
    }

    private void Render()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var next = _days.Where(d => d.Day >= today).OrderBy(d => d.Day).ToList();
        string Left(DateOnly day) => (day.DayNumber - today.DayNumber) switch
        {
            0 => T("Today", "Bugün"),
            1 => T("Tomorrow", "Yarın"),
            int n => T($"In {n} days", $"{n} gün sonra"),
        };
        JsonObject view;
        if (next.Count == 0)
            view = View.Button(View.OpenPanel, View.Column(0, View.Text("🎉", "body"), View.Text(_error ?? "…", "caption", "dim")));
        else if (Context.Variant == "compact" || Context.Globals.Compact)
            view = View.Button(View.OpenPanel, View.Column(0, View.Text((next[0].Day.DayNumber - today.DayNumber).ToString(CultureInfo.InvariantCulture), "title", "accent"), View.Text(T("days", "gün"), "caption", "dim")));
        else
            view = View.Button(View.OpenPanel, View.Row(6, View.Text("🎉", "title"), View.Column(0, View.Text(Ui.Short(next[0].Name, 18), "body"), View.Text(Left(next[0].Day), "caption", "dim"))));
        var rows = next.Take(8).Select(d => View.Row(10, View.Text(d.Day.ToString("d MMM ddd", CultureInfo.CurrentCulture), "caption", "dim"), View.Text(Ui.Short(d.Name, 36), "body"), View.Text(Left(d.Day), "caption", "accent")));
        var panel = Ui.Panel(8, new JsonObject?[] { Ui.Header(T("Holidays", "Resmî tatiller"), Country + (_error is null ? "" : ", " + _error)) }
            .Concat(rows)
            .Append(View.Input("country", "", T("Country code, e.g. TR, DE, US", "Ülke kodu, ör. TR, DE, US"))));
        Context.Show(view, next.Count == 0 ? 56 : Context.Variant == "compact" || Context.Globals.Compact ? 48 : 150, panel);
    }
}

/// <summary>
/// Prayer times where the Weather widget is (1.x's "prayer": method, school), worked out on this PC (no internet):
/// the next time with a countdown, the day's six in the panel.
/// </summary>
public sealed class PrayerWidget : Widget
{
    public override void Start()
    {
        Render();
        Context.Every(TimeSpan.FromSeconds(30), Render, followsPower: false);
    }

    private PrayerMethod Method => Enum.TryParse<PrayerMethod>(Context.Settings.GetString("method"), out var m) ? m : PrayerMethod.Auto;
    private AsrSchool School => Enum.TryParse<AsrSchool>(Context.Settings.GetString("school"), out var s) ? s : AsrSchool.Auto;

    public override void OnAction(string action)
    {
        if (action.StartsWith("method:", StringComparison.Ordinal) && Enum.TryParse<PrayerMethod>(action[7..], out var method)) Context.Settings["method"] = method.ToString();
        else if (action.StartsWith("school:", StringComparison.Ordinal) && Enum.TryParse<AsrSchool>(action[7..], out var school)) Context.Settings["school"] = school.ToString();
        else return;
        Context.SaveSettings();
        Render();
    }

    private string Name(Prayer prayer) => prayer switch
    {
        Prayer.Fajr => T("Fajr", "İmsak"),
        Prayer.Sunrise => T("Sunrise", "Güneş"),
        Prayer.Dhuhr => T("Dhuhr", "Öğle"),
        Prayer.Asr => T("Asr", "İkindi"),
        Prayer.Maghrib => T("Maghrib", "Akşam"),
        _ => T("Isha", "Yatsı"),
    };

    private void Render()
    {
        var place = Place.For(Context);
        string country = RegionInfo.CurrentRegion.TwoLetterISORegionName;
        var method = PrayerTimes.Resolve(Method, country);
        var school = PrayerTimes.Resolve(School, country);
        var now = DateTime.Now;
        var day = PrayerTimes.Day(DateOnly.FromDateTime(now), place.Latitude, place.Longitude, method, school, Place.Zone);
        var (next, at) = PrayerTimes.Next(now, place.Latitude, place.Longitude, method, school, Place.Zone);
        var left = at - now;
        string countdown = left.TotalHours >= 1 ? $"{(int)left.TotalHours}:{left.Minutes:00}" : T($"{Math.Max(0, (int)Math.Ceiling(left.TotalMinutes))} min", $"{Math.Max(0, (int)Math.Ceiling(left.TotalMinutes))} dk");
        string tone = left.TotalMinutes <= 15 ? "warn" : "accent";
        JsonObject view = Context.Variant == "countdown" || Context.Globals.Compact
            ? View.Button(View.OpenPanel, View.Column(0, View.Text(countdown, "body", tone), View.Text(Ui.Short(Name(next), 6), "caption", "dim")))
            : View.Button(View.OpenPanel, View.Row(6, View.Glyph(0xE708, 14, tone),
                View.Column(0, View.Text(Name(next) + " " + at.ToString("HH:mm", CultureInfo.CurrentCulture), "body"), View.Text(countdown, "caption", tone))));
        var current = PrayerTimes.Current(now, day);
        var rows = day.All.Select(p => View.Row(14,
            View.Text(Name(p.Prayer), "body", p.Prayer == next ? "accent" : p.Prayer == current ? "default" : "dim"),
            View.Text(p.Time.ToString("HH:mm", CultureInfo.CurrentCulture), "body", p.Prayer == next ? "accent" : "default")));
        PrayerMethod[] methods = [PrayerMethod.Auto, PrayerMethod.Turkey, PrayerMethod.MuslimWorldLeague, PrayerMethod.Egyptian, PrayerMethod.UmmAlQura, PrayerMethod.NorthAmerica];
        var panel = Ui.Panel(8, new JsonObject?[] { Ui.Header(T("Prayer times", "Namaz vakitleri"), place.Name + ", " + now.ToString("d MMM", CultureInfo.CurrentCulture)) }
            .Concat(rows)
            .Append(View.Text(T($"{Name(next)} in {countdown}", $"{Name(next)} vaktine {countdown}"), "body", tone))
            .Append(View.Text(T("Method", "Yöntem"), "caption", "dim"))
            .Append(Ui.Chips(methods.Select(m => Ui.Chip("method:" + m, m switch
            {
                PrayerMethod.Auto => T("Auto", "Otomatik"),
                PrayerMethod.Turkey => T("Diyanet", "Diyanet"),
                PrayerMethod.MuslimWorldLeague => "MWL",
                PrayerMethod.Egyptian => T("Egypt", "Mısır"),
                PrayerMethod.UmmAlQura => "Umm al-Qura",
                _ => "ISNA",
            }, m == Method))))
            .Append(Ui.Chips(new[] { AsrSchool.Auto, AsrSchool.Standard, AsrSchool.Hanafi }.Select(s => Ui.Chip("school:" + s, s switch
            {
                AsrSchool.Auto => T("Asr: auto", "İkindi: otomatik"),
                AsrSchool.Standard => T("Standard", "Standart"),
                _ => T("Hanafi", "Hanefi"),
            }, s == School)))));
        Context.Show(view, Context.Variant == "countdown" || Context.Globals.Compact ? 52 : 112, panel);
    }
}
