using DockHub.Core.Start;

namespace DockHub.Core.Tests;

public class CurrencyRatesTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static (CurrencyRates Rates, List<string> Asked) Make(Clock? clock = null)
    {
        var asked = new List<string>();
        var rates = new CurrencyRates((url, _) =>
        {
            asked.Add(url);
            string json = url switch
            {
                _ when url.Contains("frankfurter") && url.Contains("from=USD&to=TRY") => """{"amount":1,"base":"USD","rates":{"TRY":34.5}}""",
                _ when url.Contains("ids=bitcoin&vs_currencies=usd") => """{"bitcoin":{"usd":60000}}""",
                _ when url.Contains("ids=bitcoin&vs_currencies=try") => """{"bitcoin":{"try":2070000}}""",
                _ when url.Contains("ids=ethereum&vs_currencies=usd") => """{"ethereum":{"usd":3000}}""",
                _ => "{}",
            };
            return Task.FromResult(json);
        }, clock);
        return (rates, asked);
    }

    [Fact]
    public async Task Currencies_coins_and_both()
    {
        var (rates, _) = Make();
        Assert.Equal(34.5, await rates.RateAsync("usd", "try"));
        Assert.Equal(2070000, await rates.RateAsync("BTC", "TRY"));
        Assert.Equal(1.0 / 60000, await rates.RateAsync("USD", "BTC"));
        Assert.Equal(20, await rates.RateAsync("BTC", "ETH"));
        Assert.Null(await rates.RateAsync("EUR", "JPY"));
    }

    [Fact]
    public async Task A_rate_is_kept_for_an_hour()
    {
        var clock = new Clock();
        var (rates, asked) = Make(clock);
        await rates.RateAsync("USD", "TRY");
        await rates.RateAsync("USD", "TRY");
        Assert.Single(asked);
        clock.Now = clock.Now.AddMinutes(61);
        await rates.RateAsync("USD", "TRY");
        Assert.Equal(2, asked.Count);
    }

    [Fact]
    public void Typed_conversions_parse_with_1x_names()
    {
        Assert.Equal((100.0, "USD", "TRY"), LauncherUnits.TryParseCurrency("100 usd to try", CurrencyRates.Codes));
        Assert.Equal((50.0, "EUR", "TRY"), LauncherUnits.TryParseCurrency("50 euro kaç tl", CurrencyRates.Codes));
        Assert.Null(LauncherUnits.TryParseCurrency("10 km to mi", CurrencyRates.Codes));
    }
}
