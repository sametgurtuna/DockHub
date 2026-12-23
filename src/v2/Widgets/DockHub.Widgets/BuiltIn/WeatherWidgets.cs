using DockHub.Core.Language;
using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Protocol;
using DockHub.Core.Settings;
using DockHub.Core.Sky;

namespace DockHub.Widgets.BuiltIn;

/// <summary>What Open-Meteo says for a place: now, the next hours and the next days.</summary>
public sealed record Forecast(double Temperature, double Feels, int Code, bool Day, int Humidity, double Wind,
    IReadOnlyList<(DateTime Time, double Temperature, int Code, bool Day)> Hours,
    IReadOnlyList<(DateOnly Day, double High, double Low, int Code, int? Rain)> Days)
{
    /// <summary>The WMO weather code as a picture.</summary>
    public static string Emoji(int code, bool day = true) => code switch
    {
        0 => day ? "☀️" : "🌙",
        1 or 2 => day ? "⛅" : "☁️",
        3 => "☁️",
        45 or 48 => "🌫️",
        >= 51 and <= 57 => "🌦️",
        >= 61 and <= 67 => "🌧️",
        >= 71 and <= 77 => "🌨️",
        >= 80 and <= 82 => "🌦️",
        85 or 86 => "🌨️",
        >= 95 => "⛈️",
        _ => "🌡️",
    };

    public static string Describe(int weather, string code) => weather switch
    {
        0 => Phrases.Pick(code, "Clear", "Açık"),
        1 => Phrases.Pick(code, "Mostly clear", "Çoğunlukla açık"),
        2 => Phrases.Pick(code, "Partly cloudy", "Parçalı bulutlu"),
        3 => Phrases.Pick(code, "Overcast", "Kapalı"),
        45 or 48 => Phrases.Pick(code, "Fog", "Sisli"),
        >= 51 and <= 57 => Phrases.Pick(code, "Drizzle", "Çisenti"),
        >= 61 and <= 67 => Phrases.Pick(code, "Rain", "Yağmurlu"),
        >= 71 and <= 77 => Phrases.Pick(code, "Snow", "Karlı"),
        >= 80 and <= 82 => Phrases.Pick(code, "Showers", "Sağanak"),
        85 or 86 => Phrases.Pick(code, "Snow showers", "Kar sağanağı"),
        >= 95 => Phrases.Pick(code, "Thunderstorm", "Fırtına"),
        _ => Phrases.Pick(code, "Unknown", "Bilinmiyor"),
    };

    public static string Url(Place place) =>
        "https://api.open-meteo.com/v1/forecast?latitude=" + Net.N(place.Latitude) + "&longitude=" + Net.N(place.Longitude)
        + "&current=temperature_2m,apparent_temperature,weather_code,is_day,relative_humidity_2m,wind_speed_10m"
        + "&daily=temperature_2m_max,temperature_2m_min,weather_code,precipitation_probability_max&forecast_days=6&timezone=auto"
        + "&hourly=temperature_2m,weather_code,is_day&forecast_hours=13"
        + (place.Fahrenheit ? "&temperature_unit=fahrenheit" : "");

    public static Forecast? Parse(JsonNode? root)
    {
        if (root?["current"] is not JsonObject now || Net.Num(now["temperature_2m"]) is not double temperature) return null;
        var hours = new List<(DateTime, double, int, bool)>();
        if (root["hourly"] is JsonObject h && h["time"] is JsonArray times)
            for (int i = 0; i < times.Count; i++)
                if (DateTime.TryParse(Net.Str(times[i]), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) && Net.Num(h["temperature_2m"]?[i]) is double ht)
                    hours.Add((t, ht, (int)(Net.Num(h["weather_code"]?[i]) ?? 3), (Net.Num(h["is_day"]?[i]) ?? 1) == 1));
        var days = new List<(DateOnly, double, double, int, int?)>();
        if (root["daily"] is JsonObject d && d["time"] is JsonArray dayTimes)
            for (int i = 0; i < dayTimes.Count; i++)
                if (DateOnly.TryParseExact(Net.Str(dayTimes[i]), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                    && Net.Num(d["temperature_2m_max"]?[i]) is double high && Net.Num(d["temperature_2m_min"]?[i]) is double low)
                    days.Add((day, high, low, (int)(Net.Num(d["weather_code"]?[i]) ?? 3), Net.Num(d["precipitation_probability_max"]?[i]) is double r ? (int)r : null));
        return new(temperature, Net.Num(now["apparent_temperature"]) ?? temperature, (int)(Net.Num(now["weather_code"]) ?? 3),
            (Net.Num(now["is_day"]) ?? 1) == 1, (int)(Net.Num(now["relative_humidity_2m"]) ?? 0), Net.Num(now["wind_speed_10m"]) ?? 0, hours, days);
    }
}

/// <summary>
/// The weather at a city (1.x's "weather": cityName, latitude, longitude, useFahrenheit), from Open-Meteo without a key.
/// The panel has the next hours and days, finds another city by name and switches the unit.
/// </summary>
public sealed class WeatherWidget : Widget
{
    private Forecast? _forecast;
    private string? _error;
    private string? _searching;

    private Place Place => Place.Of(Context.Settings);

    public override void Start()
    {
        Render();
        Fetch();
        Context.Every(TimeSpan.FromMinutes(20), Fetch);
    }

    private void Fetch()
    {
        var place = Place;
        Context.Run(() => Net.Json(Forecast.Url(place), TimeSpan.FromMinutes(15)), root =>
        {
            _forecast = Forecast.Parse(root) ?? _forecast;
            _error = _forecast is null ? T("No forecast", "Tahmin yok") : null;
            Render();
        }, e =>
        {
            _error = T("Offline", "Bağlantı yok");
            Context.Log("weather: " + e.Message);
            Render();
        });
    }

    public override void OnAction(string action)
    {
        if (action is not ("unit:c" or "unit:f") || (action == "unit:f") == Place.Fahrenheit) return;
        Context.Settings["useFahrenheit"] = action == "unit:f";
        Context.SaveSettings();
        _forecast = null;
        Render();
        Fetch();
    }

    public override void OnInput(string action, string text)
    {
        if (action != "city" || text.Trim().Length is 0 or > 80) return;
        string query = text.Trim();
        _searching = query;
        Render();
        string language = Context.Globals.Code;
        Context.Run(() => Place.Find(query, language), found =>
        {
            _searching = null;
            if (found is { } f)
            {
                Place.Write(Context.Settings, f.Name, f.Latitude, f.Longitude);
                Context.SaveSettings();
                _forecast = null;
                Fetch();
            }
            else _error = T("City not found", "Şehir bulunamadı");
            Render();
        }, _ =>
        {
            _searching = null;
            _error = T("Offline", "Bağlantı yok");
            Render();
        });
    }

    private string Degrees(double value) => Math.Round(value).ToString(CultureInfo.InvariantCulture) + "°";

    private void Render()
    {
        var place = Place;
        string city = place.Name.Split(',')[0];
        var f = _forecast;
        JsonObject view;
        double width;
        if (f is null)
        {
            view = View.Button(View.OpenPanel, View.Column(0, View.Text("…", "title", "dim"), View.Text(_error ?? Ui.Short(city, 12), "caption", "dim")));
            width = Context.Globals.Compact ? 44 : 72;
        }
        else if (Context.Globals.Compact)
        {
            view = View.Button(View.OpenPanel, View.Column(0, View.Text(Forecast.Emoji(f.Code, f.Day), "body"), View.Text(Degrees(f.Temperature), "caption")));
            width = 44;
        }
        else if (Context.Variant == "hourly" && f.Hours.Count > 0)
        {
            var hours = f.Hours.Where(h => h.Time > DateTime.Now.AddMinutes(-30)).Take(4).ToList();
            view = View.Button(View.OpenPanel, View.Row(10, [.. hours.Select(h => View.Column(0,
                View.Text(h.Time.ToString("HH", CultureInfo.CurrentCulture), "caption", "dim"), View.Text(Forecast.Emoji(h.Code, h.Day), "body"), View.Text(Degrees(h.Temperature), "caption")))]));
            width = 16 + hours.Count * 36;
        }
        else if (Context.Variant == "conditions")
        {
            view = View.Button(View.OpenPanel, View.Row(6, View.Text(Forecast.Emoji(f.Code, f.Day), "title"),
                View.Column(0, View.Text(Degrees(f.Temperature), "body"), View.Text(Ui.Short(Forecast.Describe(f.Code, Context.Globals.Code), 14), "caption", "dim"))));
            width = 112;
        }
        else
        {
            view = View.Button(View.OpenPanel, View.Row(6, View.Text(Forecast.Emoji(f.Code, f.Day), "title"),
                View.Column(0, View.Text(Degrees(f.Temperature), "title"), View.Text(Ui.Short(city, 10), "caption", "dim"))));
            width = 96;
        }

        var lines = new List<JsonObject?> { Ui.Header(place.Name, _searching is not null ? T("Searching…", "Aranıyor…") : _error) };
        if (f is not null)
        {
            lines.Add(View.Row(12, View.Text(Forecast.Emoji(f.Code, f.Day), "display"),
                Ui.Panel(2, View.Text(Degrees(f.Temperature), "display"), View.Text(Forecast.Describe(f.Code, Context.Globals.Code), "body"))));
            lines.Add(View.Text(T($"Feels like {Degrees(f.Feels)}, humidity {f.Humidity}%, wind {Math.Round(f.Wind)} km/h",
                $"Hissedilen {Degrees(f.Feels)}, nem %{f.Humidity}, rüzgâr {Math.Round(f.Wind)} km/sa"), "caption", "dim"));
            var hours = f.Hours.Where(h => h.Time > DateTime.Now.AddMinutes(-30)).Take(7).ToList();
            if (hours.Count > 0)
                lines.Add(View.Row(12, [.. hours.Select(h => View.Column(2, View.Text(h.Time.ToString("HH", CultureInfo.CurrentCulture), "caption", "dim"),
                    View.Text(Forecast.Emoji(h.Code, h.Day), "body"), View.Text(Degrees(h.Temperature), "caption")))]));
            foreach (var day in f.Days.Take(6))
                lines.Add(View.Row(10,
                    View.Text(day.Day == DateOnly.FromDateTime(DateTime.Today) ? T("Today", "Bugün") : day.Day.ToString("ddd", CultureInfo.CurrentCulture), "body"),
                    View.Text(Forecast.Emoji(day.Code), "body"),
                    View.Text($"{Degrees(day.Low)} / {Degrees(day.High)}", "body"),
                    day.Rain is int r && r >= 20 ? View.Text($"💧{r}%", "caption", "accent") : null));
        }
        lines.Add(View.Input("city", "", T("Another city", "Başka bir şehir")));
        lines.Add(View.Row(8, Ui.Chip("unit:c", "°C", !place.Fahrenheit), Ui.Chip("unit:f", "°F", place.Fahrenheit), View.Text("Open-Meteo", "caption", "dim")));
        Context.Show(view, width, Ui.Panel(8, lines));
    }
}

/// <summary>
/// Air quality where the Weather widget is (or the widget's own place), from Open-Meteo: the European index, or the US
/// one (usScale), with the particles in the panel.
/// </summary>
public sealed class AirQualityWidget : Widget
{
    private JsonObject? _now;
    private string? _error;

    private bool Us => Context.Settings.GetBool("usScale", false);

    public override void Start()
    {
        Render();
        Fetch();
        Context.Every(TimeSpan.FromMinutes(30), Fetch);
    }

    private void Fetch()
    {
        var place = Place.For(Context);
        string url = "https://air-quality-api.open-meteo.com/v1/air-quality?latitude=" + Net.N(place.Latitude) + "&longitude=" + Net.N(place.Longitude)
            + "&current=european_aqi,us_aqi,pm2_5,pm10,ozone,nitrogen_dioxide&timezone=auto";
        Context.Run(() => Net.Json(url, TimeSpan.FromMinutes(20)), root =>
        {
            _now = root["current"] as JsonObject ?? _now;
            _error = _now is null ? T("No data", "Veri yok") : null;
            Render();
        }, _ =>
        {
            _error = T("Offline", "Bağlantı yok");
            Render();
        });
    }

    public override void OnAction(string action)
    {
        if (action is not ("scale:eu" or "scale:us") || (action == "scale:us") == Us) return;
        Context.Settings["usScale"] = action == "scale:us";
        Context.SaveSettings();
        Render();
    }

    /// <summary>The index's band: 0 good to 5 extremely poor, on either scale.</summary>
    public static int Band(double index, bool us) => us
        ? index switch { <= 50 => 0, <= 100 => 1, <= 150 => 2, <= 200 => 3, <= 300 => 4, _ => 5 }
        : index switch { <= 20 => 0, <= 40 => 1, <= 60 => 2, <= 80 => 3, <= 100 => 4, _ => 5 };

    private string BandName(int band) => band switch
    {
        0 => T("Good", "İyi"),
        1 => T("Fair", "Makul"),
        2 => T("Moderate", "Orta"),
        3 => T("Poor", "Kötü"),
        4 => T("Very poor", "Çok kötü"),
        _ => T("Extremely poor", "Son derece kötü"),
    };

    private void Render()
    {
        double? index = _now is null ? null : Net.Num(_now[Us ? "us_aqi" : "european_aqi"]);
        int band = index is double i ? Band(i, Us) : 0;
        string tone = index is null ? "dim" : band switch { 0 or 1 => "good", 2 => "warn", _ => "bad" };
        double share = index is double v ? Math.Clamp(v / (Us ? 300 : 100), 0, 1) : 0;
        string number = index is double n ? Math.Round(n).ToString(CultureInfo.InvariantCulture) : "–";
        JsonObject view = Context.Variant == "details" && !Context.Globals.Compact
            ? View.Button(View.OpenPanel, View.Row(6, View.Ring(share, 30, tone, View.Text(number, "caption")),
                View.Column(0, View.Text(index is null ? _error ?? "…" : BandName(band), "body", tone), View.Text(T("Air", "Hava"), "caption", "dim"))))
            : View.Button(View.OpenPanel, View.Ring(share, 36, tone, View.Text(number, "caption")));
        var place = Place.For(Context);
        JsonObject Part(string name, string key) => View.Row(8, View.Text(name, "caption", "dim"),
            View.Text(_now is not null && Net.Num(_now[key]) is double x ? $"{x:0.#} µg/m³" : "–", "body"));
        var panel = Ui.Panel(8,
            Ui.Header(T("Air quality", "Hava kalitesi"), place.Name),
            View.Row(12, View.Ring(share, 56, tone, View.Text(number, "title")), View.Text(index is null ? _error ?? "…" : BandName(band), "title", tone)),
            Part("PM2.5", "pm2_5"), Part("PM10", "pm10"), Part(T("Ozone", "Ozon"), "ozone"), Part("NO₂", "nitrogen_dioxide"),
            View.Row(8, Ui.Chip("scale:eu", T("European index", "Avrupa endeksi"), !Us), Ui.Chip("scale:us", T("US index", "ABD endeksi"), Us)));
        Context.Show(view, Context.Variant == "details" && !Context.Globals.Compact ? 112 : 48, panel);
    }
}

/// <summary>
/// The moon's phase and the sun's day where the Weather widget is, worked out on this PC (no internet): sunrise and
/// sunset, golden hours and the next full and new moon.
/// </summary>
public sealed class SkyWidget : Widget
{
    private static readonly string[] Moons = ["🌑", "🌒", "🌓", "🌔", "🌕", "🌖", "🌗", "🌘"];

    public override void Start()
    {
        Render();
        Context.Every(TimeSpan.FromMinutes(5), Render);
    }

    private string MoonName(MoonPhaseName name) => name switch
    {
        MoonPhaseName.New => T("New moon", "Yeni ay"),
        MoonPhaseName.WaxingCrescent => T("Waxing crescent", "Büyüyen hilal"),
        MoonPhaseName.FirstQuarter => T("First quarter", "İlk dördün"),
        MoonPhaseName.WaxingGibbous => T("Waxing gibbous", "Büyüyen şişkin ay"),
        MoonPhaseName.Full => T("Full moon", "Dolunay"),
        MoonPhaseName.WaningGibbous => T("Waning gibbous", "Küçülen şişkin ay"),
        MoonPhaseName.LastQuarter => T("Last quarter", "Son dördün"),
        _ => T("Waning crescent", "Küçülen hilal"),
    };

    private static string Time(DateTime? t) => t?.ToString("t", CultureInfo.CurrentCulture) ?? "–";

    private void Render()
    {
        var place = Place.For(Context);
        var nowUtc = DateTime.UtcNow;
        var moon = Astronomy.Moon(nowUtc);
        string moonEmoji = Moons[(int)moon.Name];
        var today = Astronomy.SunDay(DateOnly.FromDateTime(DateTime.Today), place.Latitude, place.Longitude, Place.Zone);
        var tomorrow = Astronomy.SunDay(DateOnly.FromDateTime(DateTime.Today.AddDays(1)), place.Latitude, place.Longitude, Place.Zone);
        var now = DateTime.Now;
        bool beforeRise = today.Sunrise is { } rise && now < rise;
        bool beforeSet = today.Sunset is { } set && now < set;
        (string Label, DateTime? Time) next = beforeRise ? (T("Sunrise", "Gün doğumu"), today.Sunrise)
            : beforeSet ? (T("Sunset", "Gün batımı"), today.Sunset)
            : (T("Sunrise", "Gün doğumu"), tomorrow.Sunrise);
        string sunGlyph = next.Label == T("Sunset", "Gün batımı") ? "🌇" : "🌅";

        JsonObject view = (Context.Globals.Compact ? "moon" : Context.Variant) switch
        {
            "moon" => View.Button(View.OpenPanel, View.Text(moonEmoji, "title")),
            "sun" => View.Button(View.OpenPanel, View.Row(6, View.Text(sunGlyph, "title"), View.Column(0, View.Text(Time(next.Time), "body"), View.Text(next.Label, "caption", "dim")))),
            _ => View.Button(View.OpenPanel, View.Row(6, View.Text(moonEmoji, "title"), View.Column(0, View.Text(Time(next.Time), "body"), View.Text(next.Label, "caption", "dim")))),
        };
        double width = (Context.Globals.Compact ? "moon" : Context.Variant) == "moon" ? 44 : 104;

        var full = Astronomy.NextMoonPhase(nowUtc, 180).ToLocalTime();
        var fresh = Astronomy.NextMoonPhase(nowUtc, 0).ToLocalTime();
        var panel = Ui.Panel(8,
            Ui.Header(T("Moon and sun", "Ay ve güneş"), place.Name),
            View.Row(12, View.Text(moonEmoji, "display"), Ui.Panel(2, View.Text(MoonName(moon.Name), "title"), View.Text(T($"{Math.Round(moon.Illumination * 100)}% lit", $"%{Math.Round(moon.Illumination * 100)} aydınlık"), "caption", "dim"))),
            View.Row(14, View.Text("🌅 " + Time(today.Sunrise), "body"), View.Text("🌇 " + Time(today.Sunset), "body")),
            View.Text(T($"Daylight {(int)today.DayLength.TotalHours} h {today.DayLength.Minutes} min", $"Gün ışığı {(int)today.DayLength.TotalHours} sa {today.DayLength.Minutes} dk"), "caption", "dim"),
            today.GoldenEveningStart is { } golden ? View.Text(T("Golden hour from ", "Altın saat: ") + Time(golden), "caption", "warn") : null,
            View.Text(T("Full moon ", "Dolunay ") + full.ToString("d MMM", CultureInfo.CurrentCulture) + T(", new moon ", ", yeni ay ") + fresh.ToString("d MMM", CultureInfo.CurrentCulture), "caption", "dim"));
        Context.Show(view, width, panel);
    }
}
