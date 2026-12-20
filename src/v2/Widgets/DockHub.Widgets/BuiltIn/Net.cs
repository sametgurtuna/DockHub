using System.Globalization;
using System.Net.Http;
using System.Text.Json.Nodes;
using DockHub.Core.Settings;

namespace DockHub.Widgets.BuiltIn;

/// <summary>
/// The widgets' one way out to the internet: plain HTTPS reads of public data (weather, rates, headlines), with a
/// User-Agent that names DockHub and nothing about the user, and a short cache shared by widgets that ask for the same.
/// </summary>
internal static class Net
{
    public const string Agent = "DockHub/2 (+https://github.com/sametgurtuna/DockHub)";

    private static readonly HttpClient Http = Create();
    private static readonly Dictionary<string, (DateTime At, Task<byte[]> Body)> Cache = [];
    private static readonly Lock Gate = new();

    /// <summary>Tests: answers instead of the network (null for "no such page").</summary>
    public static Func<string, byte[]?>? Fake { get; set; }

    private static HttpClient Create()
    {
        var client = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10) }) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 8 << 20 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(Agent);
        return client;
    }

    public static async Task<string> Text(string url, TimeSpan keep)
        => System.Text.Encoding.UTF8.GetString(await Bytes(url, keep).ConfigureAwait(false));

    public static async Task<JsonNode> Json(string url, TimeSpan keep)
        => JsonNode.Parse(await Bytes(url, keep).ConfigureAwait(false)) ?? throw new HttpRequestException("empty answer");

    public static Task<byte[]> Bytes(string url, TimeSpan keep)
    {
        if (Fake is { } fake)
            return fake(url) is { } body ? Task.FromResult(body) : Task.FromException<byte[]>(new HttpRequestException("404 " + url));
        lock (Gate)
        {
            if (Cache.TryGetValue(url, out var hit) && !hit.Body.IsFaulted && !hit.Body.IsCanceled && DateTime.UtcNow - hit.At < keep) return hit.Body;
            var task = Http.GetByteArrayAsync(url);
            Cache[url] = (DateTime.UtcNow, task);
            if (Cache.Count > 64)
                foreach (var old in Cache.Where(p => DateTime.UtcNow - p.Value.At > TimeSpan.FromHours(2)).Select(p => p.Key).ToList()) Cache.Remove(old);
            return task;
        }
    }

    public static string N(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    public static double? Num(JsonNode? node)
    {
        if (node is not JsonValue v) return null;
        if (v.TryGetValue(out double d)) return d;
        if (v.TryGetValue(out long l)) return l;
        if (v.TryGetValue(out string? s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
        return null;
    }

    public static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? s) ? s : null;
}

/// <summary>
/// A place for the widgets that need one, kept as 1.x keeps it: the Weather widget's settings (cityName, latitude,
/// longitude, useFahrenheit); other widgets use the Weather widget's place (fromWeather, on by default) or their own
/// ("place", the same fields).
/// </summary>
public sealed record Place(string Name, double Latitude, double Longitude, bool Fahrenheit)
{
    public static readonly Place Istanbul = new("Istanbul", 41.0138, 28.9497, false);

    public static Place Of(JsonObject? o)
    {
        if (o is null) return Istanbul;
        double lat = o.GetDouble("latitude", double.NaN), lon = o.GetDouble("longitude", double.NaN);
        if (!double.IsFinite(lat) || !double.IsFinite(lon) || Math.Abs(lat) > 90 || Math.Abs(lon) > 180) return Istanbul with { Fahrenheit = o.GetBool("useFahrenheit", false) };
        return new(o.GetString("cityName") is { Length: > 0 } name ? name : "?", lat, lon, o.GetBool("useFahrenheit", false));
    }

    /// <summary>The place of a widget other than Weather.</summary>
    public static Place For(IWidgetContext context)
    {
        if (context.Settings.GetBool("fromWeather", true) && context.SettingsOf("weather") is { } weather) return Of(weather);
        return Of(context.Settings["place"] as JsonObject ?? context.Settings);
    }

    /// <summary>Writes a found city into settings (the Weather widget's own, or another widget's "place").</summary>
    public static void Write(JsonObject settings, string name, double latitude, double longitude)
    {
        settings["locationMode"] = "City";
        settings["cityName"] = name;
        settings["latitude"] = Math.Round(latitude, 4);
        settings["longitude"] = Math.Round(longitude, 4);
    }

    /// <summary>A city by name, from Open-Meteo's geocoding (only the typed name is sent).</summary>
    public static async Task<(string Name, double Latitude, double Longitude, string? Country)?> Find(string name, string language)
    {
        string url = "https://geocoding-api.open-meteo.com/v1/search?count=1&format=json&language=" + language + "&name=" + Uri.EscapeDataString(name);
        var root = await Net.Json(url, TimeSpan.FromHours(12)).ConfigureAwait(false);
        return Parse(root);
    }

    public static (string Name, double Latitude, double Longitude, string? Country)? Parse(JsonNode? root)
    {
        if (root?["results"] is not JsonArray { Count: > 0 } results || results[0] is not JsonObject first) return null;
        if (Net.Num(first["latitude"]) is not double lat || Net.Num(first["longitude"]) is not double lon) return null;
        string city = first["name"]?.GetValue<string>() ?? "?";
        string? country = first["country"] is JsonValue c && c.TryGetValue(out string? cs) ? cs : null;
        string? code = first["country_code"] is JsonValue cc && cc.TryGetValue(out string? ccs) ? ccs : null;
        return (country is null ? city : city + ", " + country, lat, lon, code);
    }

    /// <summary>The place's time zone is the PC's: the widgets show local times.</summary>
    public static TimeZoneInfo Zone => TimeZoneInfo.Local;
}
