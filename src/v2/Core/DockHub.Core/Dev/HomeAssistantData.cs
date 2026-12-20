using System.Globalization;
using System.Text.Json;

namespace DockHub.Core.Dev;

/// <summary>One Home Assistant entity as /api/states gives it.</summary>
public sealed record HaEntity(string Id, string Name, string State, string Unit, string DeviceClass)
{
    public string Domain => HomeAssistantData.Domain(Id);
}

/// <summary>Where an entity goes in the panel.</summary>
public enum HaGroup { Control, Scene, Sensor, Other }

/// <summary>
/// The Home Assistant widget's reading of the REST API (with a long-lived access token): entity states, what a tap does,
/// how a state reads. Mirrors macos/Sources/DockHubCore/HomeAssistantData.swift.
/// </summary>
public static class HomeAssistantData
{
    private static readonly string[] ControlDomains = { "light", "switch", "fan", "input_boolean", "automation", "cover", "lock", "media_player", "climate", "humidifier", "siren", "vacuum" };
    private static readonly string[] SceneDomains = { "scene", "script", "button", "input_button" };
    private static readonly string[] SensorDomains = { "sensor", "binary_sensor", "weather", "person", "device_tracker", "sun", "zone" };

    public static string Domain(string entityId)
    {
        int dot = entityId.IndexOf('.');
        return dot > 0 ? entityId[..dot] : "";
    }

    public static HaGroup Group(string entityId)
    {
        string domain = Domain(entityId);
        if (ControlDomains.Contains(domain)) return HaGroup.Control;
        if (SceneDomains.Contains(domain)) return HaGroup.Scene;
        if (SensorDomains.Contains(domain)) return HaGroup.Sensor;
        return HaGroup.Other;
    }

    /// <summary>Something a tap can act on: controls toggle, scenes and scripts run.</summary>
    public static bool CanTap(string entityId) => Group(entityId) is HaGroup.Control or HaGroup.Scene;

    /// <summary>"homeassistant.local:8123/" → "http://homeassistant.local:8123"; empty when it isn't an address.</summary>
    public static string NormalizeUrl(string? url)
    {
        string text = (url ?? "").Trim();
        if (text.Length == 0) return "";
        if (!text.Contains("://", StringComparison.Ordinal)) text = "http://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https") || uri.Host.Length == 0) return "";
        string path = uri.AbsolutePath.TrimEnd('/');
        if (path.EndsWith("/api", StringComparison.OrdinalIgnoreCase)) path = path[..^4];
        return $"{uri.Scheme}://{uri.Authority}{path}";
    }

    public static string StatesUrl(string baseUrl) => baseUrl + "/api/states";

    public static string StateUrl(string baseUrl, string entityId) => baseUrl + "/api/states/" + Uri.EscapeDataString(entityId);

    public static string ServiceUrl(string baseUrl, string domain, string service) => $"{baseUrl}/api/services/{domain}/{service}";

    /// <summary>The service a tap calls, with the domain it belongs to.</summary>
    public static (string Domain, string Service) TapService(HaEntity entity) => entity.Domain switch
    {
        "scene" or "script" => (entity.Domain, "turn_on"),
        "button" or "input_button" => (entity.Domain, "press"),
        "lock" => ("lock", entity.State == "locked" ? "unlock" : "lock"),
        "cover" => ("cover", "toggle"),
        "media_player" => ("media_player", "media_play_pause"),
        "vacuum" => ("vacuum", entity.State == "cleaning" ? "return_to_base" : "start"),
        "climate" or "humidifier" => (entity.Domain, entity.State == "off" ? "turn_on" : "turn_off"),
        _ => (entity.Domain, "toggle"),
    };

    /// <summary>The body of a service call.</summary>
    public static string ServiceBody(string entityId) => JsonSerializer.Serialize(new Dictionary<string, string> { ["entity_id"] = entityId });

    /// <summary>On, open, unlocked, playing, heating, home: shown lit.</summary>
    public static bool IsActive(HaEntity entity) => entity.State is "on" or "open" or "opening" or "unlocked" or "playing" or "home"
        or "heat" or "cool" or "heat_cool" or "auto" or "dry" or "fan_only" or "cleaning";

    public static bool IsUnavailable(HaEntity entity) => entity.State is "unavailable" or "unknown" or "";

    private static HaEntity Parse(JsonElement e)
    {
        string Str(JsonElement o, string name) =>
            o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        string id = Str(e, "entity_id");
        var attributes = e.TryGetProperty("attributes", out var a) ? a : default;
        string name = Str(attributes, "friendly_name");
        return new HaEntity(id, name.Length > 0 ? name : id, Str(e, "state"), Str(attributes, "unit_of_measurement"), Str(attributes, "device_class"));
    }

    public static List<HaEntity> ParseStates(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return new();
        return doc.RootElement.EnumerateArray().Select(Parse).Where(e => e.Id.Length > 0)
            .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static HaEntity? ParseState(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
        var entity = Parse(doc.RootElement);
        return entity.Id.Length > 0 ? entity : null;
    }

    /// <summary>
    /// The state as it reads: numbers with their unit (at most one decimal), and the raw words of controls (on, off,
    /// open...) for the caller to translate. Timestamps read as the local time.
    /// </summary>
    public static string ValueText(HaEntity entity, CultureInfo culture)
    {
        if (double.TryParse(entity.State, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && !double.IsNaN(number))
        {
            string text = Math.Abs(number - Math.Round(number)) < 0.05 ? Math.Round(number).ToString("0", culture) : number.ToString("0.0", culture);
            return entity.Unit.Length == 0 ? text : entity.Unit == "%" ? text + "%" : $"{text} {entity.Unit}";
        }
        if (entity.DeviceClass == "timestamp" && DateTimeOffset.TryParse(entity.State, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            return time.ToLocalTime().ToString("g", culture);
        return entity.Unit.Length == 0 ? entity.State : $"{entity.State} {entity.Unit}";
    }

    /// <summary>Entities for the panel's chooser: the ones worth picking (no zones, updates or internal helpers), filtered by text.</summary>
    public static List<HaEntity> Choosable(IEnumerable<HaEntity> all, string filter)
    {
        string f = filter.Trim();
        return all.Where(e => Group(e.Id) != HaGroup.Other || e.Domain is "number" or "select" or "input_number")
            .Where(e => e.Domain is not ("zone" or "sun"))
            .Where(e => f.Length == 0 || e.Name.Contains(f, StringComparison.CurrentCultureIgnoreCase) || e.Id.Contains(f, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }
}
