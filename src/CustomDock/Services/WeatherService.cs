using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using CustomDock.Core;
using Windows.Devices.Geolocation;

namespace CustomDock.Services;

public enum WeatherKind { Clear, PartlyCloudy, Cloudy, Fog, Drizzle, Rain, Snow, Thunder }

public sealed class WeatherData
{
    public double Temperature { get; set; }
    public double ApparentTemperature { get; set; }
    public double High { get; set; }
    public double Low { get; set; }
    public int WeatherCode { get; set; }
    public bool IsDay { get; set; } = true;
    public double Humidity { get; set; }
    public double WindSpeed { get; set; }
    public string Unit { get; set; } = "°C";
    public string LocationName { get; set; } = "";
    public DateTime FetchedAt { get; set; }
    public List<HourlyForecast> Hours { get; set; } = new();

    /// <summary>Today and the next six days (empty in a forecast cached by an older version).</summary>
    public List<DailyForecast> Days { get; set; } = new();

    /// <summary>Sunrise and sunset for each forecast day at the location (UTC), today first.</summary>
    public List<SunDay> Sun { get; set; } = new();

    /// <summary>Rain in 15-minute slots from now to two hours ahead (UTC).</summary>
    public List<RainSlot> Rain { get; set; } = new();

    [JsonIgnore]
    public WeatherKind Kind => WeatherService.KindFromCode(WeatherCode);

    [JsonIgnore]
    public string Description => WeatherService.DescribeCode(WeatherCode);
}

public sealed class HourlyForecast
{
    public DateTime Time { get; set; }
    public double Temperature { get; set; }
    public int WeatherCode { get; set; }
    public bool IsDay { get; set; } = true;

    [JsonIgnore]
    public WeatherKind Kind => WeatherService.KindFromCode(WeatherCode);
}

public sealed class DailyForecast
{
    public DateTime Date { get; set; }
    public double High { get; set; }
    public double Low { get; set; }
    public int WeatherCode { get; set; }

    /// <summary>The highest chance of rain or snow in the day, 0 to 100; null when not given.</summary>
    public int? PrecipitationChance { get; set; }

    [JsonIgnore]
    public WeatherKind Kind => WeatherService.KindFromCode(WeatherCode);
}

public sealed record GeoResult(string Name, string Region, string Country, double Latitude, double Longitude)
{
    public string DisplayName =>
        string.Join(", ", new[] { Name, Region, Country }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
}

/// <summary>Weather forecast and city search via Open-Meteo (no API key required).</summary>
public sealed class WeatherService
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CustomDock/1.0 (+https://open-meteo.com)");
        return client;
    }

    public async Task<WeatherData> GetForecastAsync(double latitude, double longitude, bool fahrenheit, CancellationToken ct = default)
    {
        var inv = CultureInfo.InvariantCulture;
        var url = "https://api.open-meteo.com/v1/forecast" +
                  $"?latitude={latitude.ToString("0.####", inv)}&longitude={longitude.ToString("0.####", inv)}" +
                  "&current=temperature_2m,apparent_temperature,weather_code,is_day,relative_humidity_2m,wind_speed_10m" +
                  "&daily=temperature_2m_max,temperature_2m_min,sunrise,sunset,weather_code,precipitation_probability_max&forecast_days=7&timezone=auto" +
                  "&minutely_15=precipitation&forecast_minutely_15=9&past_minutely_15=1" +
                  "&hourly=temperature_2m,weather_code,is_day&forecast_hours=13" +
                  (fahrenheit ? "&temperature_unit=fahrenheit" : "");

        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, ct));
        var current = doc.RootElement.GetProperty("current");
        var daily = doc.RootElement.GetProperty("daily");

        var hours = new List<HourlyForecast>();
        if (doc.RootElement.TryGetProperty("hourly", out var hourly))
        {
            var times = hourly.GetProperty("time");
            var temps = hourly.GetProperty("temperature_2m");
            var codes = hourly.GetProperty("weather_code");
            var days = hourly.GetProperty("is_day");
            for (int i = 0; i < times.GetArrayLength(); i++)
            {
                if (!DateTime.TryParse(times[i].GetString(), inv, DateTimeStyles.None, out var time)) continue;
                hours.Add(new HourlyForecast
                {
                    Time = time,
                    Temperature = temps[i].ValueKind == JsonValueKind.Number ? temps[i].GetDouble() : double.NaN,
                    WeatherCode = codes[i].ValueKind == JsonValueKind.Number ? codes[i].GetInt32() : 3,
                    IsDay = days[i].ValueKind != JsonValueKind.Number || days[i].GetInt32() == 1,
                });
            }
        }

        // Times come in the location's own time zone; the offset turns them into UTC.
        var offset = TimeSpan.FromSeconds(doc.RootElement.TryGetProperty("utc_offset_seconds", out var off) && off.ValueKind == JsonValueKind.Number
            ? off.GetInt32() : 0);
        DateTime? Utc(JsonElement value)
            => value.ValueKind == JsonValueKind.String && DateTime.TryParse(value.GetString(), inv, DateTimeStyles.None, out var t)
                ? DateTime.SpecifyKind(t - offset, DateTimeKind.Utc) : null;

        var sun = new List<SunDay>();
        if (daily.TryGetProperty("sunrise", out var rises) && daily.TryGetProperty("sunset", out var sets))
            for (int i = 0; i < Math.Min(rises.GetArrayLength(), sets.GetArrayLength()); i++)
                if (Utc(rises[i]) is { } rise && Utc(sets[i]) is { } set) sun.Add(new SunDay(rise, set));

        var forecastDays = new List<DailyForecast>();
        if (daily.TryGetProperty("time", out var dayTimes) && daily.TryGetProperty("temperature_2m_max", out var highs)
            && daily.TryGetProperty("temperature_2m_min", out var lows))
        {
            daily.TryGetProperty("weather_code", out var dayCodes);
            daily.TryGetProperty("precipitation_probability_max", out var chances);
            for (int i = 0; i < dayTimes.GetArrayLength(); i++)
            {
                if (!DateTime.TryParse(dayTimes[i].GetString(), inv, DateTimeStyles.None, out var date)) continue;
                if (i >= highs.GetArrayLength() || i >= lows.GetArrayLength() || highs[i].ValueKind != JsonValueKind.Number || lows[i].ValueKind != JsonValueKind.Number) continue;
                forecastDays.Add(new DailyForecast
                {
                    Date = date.Date,
                    High = highs[i].GetDouble(),
                    Low = lows[i].GetDouble(),
                    WeatherCode = dayCodes.ValueKind == JsonValueKind.Array && i < dayCodes.GetArrayLength() && dayCodes[i].ValueKind == JsonValueKind.Number ? dayCodes[i].GetInt32() : 3,
                    PrecipitationChance = chances.ValueKind == JsonValueKind.Array && i < chances.GetArrayLength() && chances[i].ValueKind == JsonValueKind.Number ? chances[i].GetInt32() : null,
                });
            }
        }

        var rain = new List<RainSlot>();
        if (doc.RootElement.TryGetProperty("minutely_15", out var minutely) &&
            minutely.TryGetProperty("time", out var slotTimes) && minutely.TryGetProperty("precipitation", out var amounts))
            for (int i = 0; i < Math.Min(slotTimes.GetArrayLength(), amounts.GetArrayLength()); i++)
                if (Utc(slotTimes[i]) is { } time)
                    rain.Add(new RainSlot(time, amounts[i].ValueKind == JsonValueKind.Number ? amounts[i].GetDouble() : 0));

        return new WeatherData
        {
            Hours = hours,
            Days = forecastDays,
            Sun = sun,
            Rain = rain,
            Temperature = current.GetProperty("temperature_2m").GetDouble(),
            ApparentTemperature = current.GetProperty("apparent_temperature").GetDouble(),
            WeatherCode = current.GetProperty("weather_code").GetInt32(),
            IsDay = current.GetProperty("is_day").GetInt32() == 1,
            Humidity = current.GetProperty("relative_humidity_2m").GetDouble(),
            WindSpeed = current.GetProperty("wind_speed_10m").GetDouble(),
            High = daily.GetProperty("temperature_2m_max")[0].GetDouble(),
            Low = daily.GetProperty("temperature_2m_min")[0].GetDouble(),
            Unit = fahrenheit ? "°F" : "°C",
            FetchedAt = DateTime.Now,
        };
    }

    public async Task<IReadOnlyList<GeoResult>> SearchCityAsync(string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<GeoResult>();
        var language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        var url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(query.Trim())}&count=8&language={language}&format=json";

        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, ct));
        if (!doc.RootElement.TryGetProperty("results", out var results)) return Array.Empty<GeoResult>();

        return results.EnumerateArray().Select(r => new GeoResult(
            r.GetProperty("name").GetString() ?? "",
            r.TryGetProperty("admin1", out var admin) ? admin.GetString() ?? "" : "",
            r.TryGetProperty("country", out var country) ? country.GetString() ?? "" : "",
            r.GetProperty("latitude").GetDouble(),
            r.GetProperty("longitude").GetDouble())).ToList();
    }

    /// <summary>
    /// Gets location from Windows location service. Under Settings &gt; Privacy &gt; Location,
    /// "Allow desktop apps to access your location" must be turned on.
    /// </summary>
    public async Task<(double Latitude, double Longitude)?> GetDeviceLocationAsync()
    {
        try
        {
            var access = await Geolocator.RequestAccessAsync();
            if (access != GeolocationAccessStatus.Allowed) return null;

            var locator = new Geolocator { DesiredAccuracy = PositionAccuracy.Default };
            var position = await locator.GetGeopositionAsync(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(10));
            var point = position.Coordinate.Point.Position;
            return (point.Latitude, point.Longitude);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to get device location");
            return null;
        }
    }

    public static WeatherKind KindFromCode(int code) => code switch
    {
        0 or 1 => WeatherKind.Clear,
        2 => WeatherKind.PartlyCloudy,
        3 => WeatherKind.Cloudy,
        45 or 48 => WeatherKind.Fog,
        51 or 53 or 55 or 56 or 57 => WeatherKind.Drizzle,
        61 or 63 or 65 or 66 or 67 or 80 or 81 or 82 => WeatherKind.Rain,
        71 or 73 or 75 or 77 or 85 or 86 => WeatherKind.Snow,
        95 or 96 or 99 => WeatherKind.Thunder,
        _ => WeatherKind.Cloudy,
    };

    public static string DescribeCode(int code) => code switch
    {
        0 => "Clear sky",
        1 => "Mainly clear",
        2 => "Partly cloudy",
        3 => "Overcast",
        45 or 48 => "Fog",
        51 or 53 or 55 => "Drizzle",
        56 or 57 => "Freezing drizzle",
        61 => "Slight rain",
        63 => "Moderate rain",
        65 => "Heavy rain",
        66 or 67 => "Freezing rain",
        71 => "Slight snow",
        73 => "Moderate snow",
        75 => "Heavy snow",
        77 => "Snow grains",
        80 or 81 => "Rain showers",
        82 => "Violent rain showers",
        85 or 86 => "Snow showers",
        95 => "Thunderstorm",
        96 or 99 => "Thunderstorm with hail",
        _ => "—",
    };
}
