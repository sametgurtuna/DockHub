using CustomDock.Widgets;

namespace CustomDock.Tests;

/// <summary>The 1.4.3 widgets read these answers from the web: Open-Meteo air quality, CoinGecko markets, Nager.Date.</summary>
public class InfoServicesTests
{
    [Fact]
    public void Air_quality_reads_the_current_values_pollen_and_the_next_hours()
    {
        const string json = """
            {"current":{"time":"2026-05-10T14:00","european_aqi":34,"us_aqi":61,"pm2_5":9.5,"pm10":17.2,"ozone":88,"nitrogen_dioxide":12.1,
                        "grass_pollen":24.5,"birch_pollen":0.4,"olive_pollen":null},
             "hourly":{"time":["2026-05-10T12:00","2026-05-10T13:00","2026-05-10T14:00","2026-05-10T15:00"],
                       "european_aqi":[30,31,34,null],"us_aqi":[55,58,61,63]}}
            """;
        var data = AirQualityService.Parse(json, new DateTime(2026, 5, 10, 14, 0, 0));

        Assert.Equal(34, data.European);
        Assert.Equal(61, data.Us);
        Assert.Equal(9.5, data.Pm25);
        Assert.Equal(24.5, data.Pollen["Grass"]);
        Assert.Equal(0.4, data.Pollen["Birch"]);
        Assert.False(data.Pollen.ContainsKey("Olive"));
        // From an hour ago on; the empty value is skipped.
        Assert.Equal(new double[] { 31, 34 }, data.NextHours);
    }

    [Fact]
    public void Air_quality_without_current_values_has_nothing()
    {
        var data = AirQualityService.Parse("{}", DateTime.Now);
        Assert.Null(data.European);
        Assert.Empty(data.Pollen);
        Assert.Empty(data.NextHours);
    }

    [Fact]
    public void Crypto_markets_keep_the_chosen_order_and_the_week()
    {
        const string json = """
            [{"id":"ethereum","symbol":"eth","name":"Ethereum","current_price":3120.5,"price_change_percentage_24h":-1.25,"sparkline_in_7d":{"price":[3000,3050.5,3120.5]}},
             {"id":"bitcoin","symbol":"btc","name":"Bitcoin","current_price":64000,"price_change_percentage_24h":null},
             {"id":"broken","symbol":"x","name":"No price"}]
            """;
        var list = CryptoMarkets.Parse(json, new[] { "BTC", "ETH" });

        Assert.Equal(new[] { "BTC", "ETH" }, list.Select(c => c.Symbol));
        Assert.Equal(64000, list[0].Price);
        Assert.Null(list[0].Change24h);
        Assert.Empty(list[0].Week);
        Assert.Equal(-1.25, list[1].Change24h);
        Assert.Equal(3, list[1].Week.Count);
        Assert.Equal("Ethereum", list[1].Name);
    }

    [Fact]
    public void Crypto_markets_skip_an_error_answer()
    {
        Assert.Empty(CryptoMarkets.Parse("""{"status":{"error_code":429}}""", new[] { "BTC" }));
    }

    [Fact]
    public void Holidays_read_the_local_and_english_names()
    {
        const string json = """
            [{"date":"2026-04-23","localName":"Ulusal Egemenlik ve Çocuk Bayramı","name":"National Sovereignty and Children's Day","countryCode":"TR"},
             {"date":"not a date","localName":"x","name":"x"},
             {"date":"2026-05-01","name":"Labour Day"}]
            """;
        var list = HolidayService.Parse(json);

        Assert.Equal(2, list.Count);
        Assert.Equal(new DateOnly(2026, 4, 23), list[0].Date);
        Assert.Equal("Ulusal Egemenlik ve Çocuk Bayramı", list[0].LocalName);
        Assert.Equal("National Sovereignty and Children's Day", list[0].Name);
        Assert.Equal("Labour Day", list[1].LocalName);
    }

    [Fact]
    public void An_answer_with_every_value_zero_is_no_reading()
    {
        var zeros = AirQualityService.Parse("""
            {"current":{"european_aqi":0,"us_aqi":0,"pm2_5":0.0,"pm10":0.0,"ozone":0.0,"nitrogen_dioxide":0.0}}
            """, new DateTime(2026, 12, 14, 12, 0, 0));
        Assert.True(zeros.IsEmpty);
        Assert.True(AirQualityService.Parse("""{"current":{}}""", DateTime.Now).IsEmpty);
        var clean = AirQualityService.Parse("""
            {"current":{"european_aqi":3,"pm2_5":0.0,"ozone":5.0}}
            """, DateTime.Now);
        Assert.False(clean.IsEmpty);
    }

    [Fact]
    public void Holiday_names_follow_the_interface_language()
    {
        var day = new Holiday(new DateOnly(2026, 1, 1), "Yılbaşı", "New Year's Day");
        Assert.Equal("Yılbaşı", day.NameFor("TR", "tr"));
        Assert.Equal("New Year's Day", day.NameFor("TR", "en"));
        Assert.Equal("New Year's Day", day.NameFor("TR", "de"));
        var french = new Holiday(new DateOnly(2026, 7, 14), "Fête nationale", "Bastille Day");
        Assert.Equal("Bastille Day", french.NameFor("FR", "en"));
        Assert.Equal("Fête nationale", new Holiday(new DateOnly(2026, 7, 14), "Fête nationale", "").NameFor("FR", "en"));
        Assert.Equal("Neujahr", new Holiday(new DateOnly(2026, 1, 1), "Neujahr", "New Year's Day").NameFor("AT", "de"));
    }

    [Fact]
    public void Ink_survives_a_round_trip_and_bad_data_is_empty()
    {
        Assert.Null(DrawTools.Serialize(new System.Windows.Ink.StrokeCollection()));
        Assert.Empty(DrawTools.Deserialize("not base64!"));
        Assert.Empty(DrawTools.Deserialize(null));
    }

    [Fact]
    public void Settings_clamp_their_values()
    {
        var sports = new SportsSettings { League = "cricket/ipl", Teams = " Galatasaray ,, Real Madrid " };
        Assert.Equal("soccer/tur.1", sports.League);
        Assert.Equal(new[] { "Galatasaray", "Real Madrid" }, sports.TeamList);

        var pet = new PetSettings { Kind = "parrot", Color = "blue", Name = "  Pamuk " };
        Assert.Equal("cat", pet.Kind);
        Assert.Equal("ginger", pet.Color);
        Assert.Equal("Pamuk", pet.DisplayName);

        Assert.Equal(3, new ChanceSettings { Dice = 9 }.Dice);
    }
}
