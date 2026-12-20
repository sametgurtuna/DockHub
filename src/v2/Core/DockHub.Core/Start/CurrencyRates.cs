using System.Text.Json;
using DockHub.Core.Diagnostics;

namespace DockHub.Core.Start;

/// <summary>
/// "100 usd to try" in the Start menu: 1.x's sources, asked only when such a conversion is typed. Currencies come from
/// the European Central Bank through Frankfurter (api.frankfurter.dev), coins from CoinGecko (api.coingecko.com); both
/// are free and need no key. Only the two codes are sent. A rate is kept for an hour.
/// </summary>
public sealed class CurrencyRates(Func<string, CancellationToken, Task<string>> get, TimeProvider? time = null)
{
    public static readonly IReadOnlySet<string> Fiat = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "AUD", "BGN", "BRL", "CAD", "CHF", "CNY", "CZK", "DKK", "EUR", "GBP", "HKD", "HUF", "IDR", "ILS", "INR", "ISK",
        "JPY", "KRW", "MXN", "MYR", "NOK", "NZD", "PHP", "PLN", "RON", "SEK", "SGD", "THB", "TRY", "USD", "ZAR",
    };

    /// <summary>Coins by symbol, with their CoinGecko ids (1.x's list).</summary>
    public static readonly IReadOnlyDictionary<string, string> Coins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["BTC"] = "bitcoin", ["ETH"] = "ethereum", ["SOL"] = "solana", ["BNB"] = "binancecoin", ["XRP"] = "ripple",
        ["ADA"] = "cardano", ["DOGE"] = "dogecoin", ["TRX"] = "tron", ["TON"] = "the-open-network", ["DOT"] = "polkadot",
        ["AVAX"] = "avalanche-2", ["LTC"] = "litecoin", ["LINK"] = "chainlink", ["BCH"] = "bitcoin-cash", ["XLM"] = "stellar",
        ["ATOM"] = "cosmos", ["SHIB"] = "shiba-inu", ["USDT"] = "tether", ["USDC"] = "usd-coin",
    };

    public static readonly IReadOnlySet<string> Codes = new HashSet<string>(Fiat.Concat(Coins.Keys), StringComparer.OrdinalIgnoreCase);

    private static readonly TimeSpan KeepFor = TimeSpan.FromHours(1);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<string, (DateTimeOffset At, double Rate)> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many <paramref name="to"/> one <paramref name="from"/> is; null when a source didn't say.</summary>
    public async Task<double?> RateAsync(string from, string to, CancellationToken cancel = default)
    {
        from = from.ToUpperInvariant();
        to = to.ToUpperInvariant();
        if (from == to) return 1;
        string key = from + ">" + to;
        if (_cache.TryGetValue(key, out var kept) && _time.GetUtcNow() - kept.At < KeepFor) return kept.Rate;
        double? rate;
        try
        {
            rate = (Coins.ContainsKey(from), Coins.ContainsKey(to)) switch
            {
                (false, false) => await FiatAsync(from, to, cancel),
                (true, false) => await CoinAsync(from, to, cancel),
                (false, true) => await CoinAsync(to, from, cancel) is > 0 and var price ? 1 / price : null,
                _ => await CoinAsync(from, "USD", cancel) is { } a && await CoinAsync(to, "USD", cancel) is > 0 and var b ? a / b : null,
            };
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (cancel.IsCancellationRequested) throw;
            Log.Warn($"currency {from} to {to}: {e.Message}");
            return null;
        }
        if (rate is > 0) _cache[key] = (_time.GetUtcNow(), rate.Value);
        return rate is > 0 ? rate : null;
    }

    private async Task<double?> FiatAsync(string from, string to, CancellationToken cancel) =>
        ParseFrankfurter(await get($"https://api.frankfurter.dev/v1/latest?from={from}&to={to}", cancel), to);

    private async Task<double?> CoinAsync(string coin, string currency, CancellationToken cancel)
    {
        string id = Coins[coin], vs = currency.ToLowerInvariant();
        return ParseCoinGecko(await get($"https://api.coingecko.com/api/v3/simple/price?ids={id}&vs_currencies={vs}", cancel), id, vs);
    }

    /// <summary>Frankfurter's {"rates":{"TRY":34.1}}.</summary>
    public static double? ParseFrankfurter(string json, string to)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("rates", out var rates) && rates.TryGetProperty(to.ToUpperInvariant(), out var rate)
            && rate.TryGetDouble(out double value) ? value : null;
    }

    /// <summary>CoinGecko's {"bitcoin":{"usd":65000}}.</summary>
    public static double? ParseCoinGecko(string json, string id, string vs)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty(id, out var coin) && coin.TryGetProperty(vs, out var price)
            && price.TryGetDouble(out double value) ? value : null;
    }
}
