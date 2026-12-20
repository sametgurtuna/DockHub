using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DockHub.Core.Designer;

/// <summary>
/// A widget made without code: a public JSON address to read (or none), and a few lines that show values from it.
/// A design is only data: it can't run anything, reads one address over plain GET with DockHub's generic User-Agent,
/// and is checked whenever it comes in (from the designer, a share code or the store).
/// </summary>
public sealed record WidgetDesign(string Name, string? Url, int Minutes, string Layout, string? Glyph, IReadOnlyList<DesignLine> Lines)
{
    public const int MaxLines = 6;
    public const int MaxName = 40;
    public const int MaxTemplate = 120;
    public const int MaxUrl = 500;
    public const string SharePrefix = "dockhub-widget:";

    public static readonly string[] Kinds = ["text", "bar", "spark"];
    public static readonly string[] Styles = ["display", "title", "body", "caption"];
    public static readonly string[] Tones = ["default", "dim", "accent", "good", "warn", "bad"];

    public static WidgetDesign Blank => new("My widget", null, 15, "column", null, [new("text", "{@time}", "title", "accent", 100)]);

    /// <summary>A design from its JSON, cleaned up; null when it isn't one. <paramref name="error"/> says why.</summary>
    public static WidgetDesign? From(JsonNode? node, out string? error)
    {
        error = null;
        if (node is not JsonObject o)
        {
            error = "not a design";
            return null;
        }
        string name = Clip(Str(o, "name") ?? "", MaxName).Trim();
        if (name.Length == 0) name = "Widget";
        string? url = Str(o, "url") is { Length: > 0 } u ? u.Trim() : null;
        if (url is not null && !SafeUrl(url, out error)) return null;
        int minutes = o["every"] is JsonValue ev && ev.TryGetValue(out int m) ? Math.Clamp(m, 5, 1440) : 15;
        string layout = Str(o, "layout") == "row" ? "row" : "column";
        string? glyph = Str(o, "glyph") is { Length: >= 4 and <= 5 } g && int.TryParse(g, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int point) && point is >= 0xE000 and <= 0xF8FF
            ? g.ToUpperInvariant() : null;
        var lines = new List<DesignLine>();
        if (o["lines"] is JsonArray array)
            foreach (var line in array.OfType<JsonObject>().Take(MaxLines))
            {
                string text = Clip(Str(line, "text") ?? "", MaxTemplate);
                if (text.Trim().Length == 0) continue;
                double max = line["max"] is JsonValue mv && mv.TryGetValue(out double d) && double.IsFinite(d) && d > 0 ? d : 100;
                lines.Add(new(OneOf(Str(line, "kind"), Kinds), text, OneOf(Str(line, "style"), Styles, "body"), OneOf(Str(line, "tone"), Tones), max));
            }
        if (lines.Count == 0)
        {
            error = "no lines";
            return null;
        }
        return new(name, url, minutes, layout, glyph, lines);
    }

    public JsonObject ToJson()
    {
        var o = new JsonObject { ["name"] = Name };
        if (Url is not null) o["url"] = Url;
        o["every"] = Minutes;
        o["layout"] = Layout;
        if (Glyph is not null) o["glyph"] = Glyph;
        o["lines"] = new JsonArray([.. Lines.Select(l => (JsonNode)l.ToJson())]);
        return o;
    }

    /// <summary>The design as one line to paste anywhere: a prefix, then its JSON in URL-safe base64.</summary>
    public string ShareCode()
    {
        string json = ToJson().ToJsonString();
        return SharePrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>A design from a share code (or from its plain JSON); null when it isn't a valid one.</summary>
    public static WidgetDesign? FromShareCode(string? code, out string? error)
    {
        error = "not a DockHub widget code";
        code = code?.Trim();
        if (string.IsNullOrEmpty(code) || code.Length > 8000) return null;
        string json;
        if (code.StartsWith('{')) json = code;
        else if (code.StartsWith(SharePrefix, StringComparison.OrdinalIgnoreCase))
        {
            string body = code[SharePrefix.Length..].Replace('-', '+').Replace('_', '/');
            body = body.PadRight(body.Length + (4 - body.Length % 4) % 4, '=');
            try
            {
                json = Encoding.UTF8.GetString(Convert.FromBase64String(body));
            }
            catch (FormatException)
            {
                return null;
            }
        }
        else return null;
        try
        {
            return From(JsonNode.Parse(json), out error);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Only http(s) addresses on the internet: no files, no this-computer or home-network addresses, so a shared
    /// design can't poke at the router or a local service.
    /// </summary>
    public static bool SafeUrl(string url, out string? error)
    {
        error = null;
        if (url.Length > MaxUrl || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || uri.UserInfo.Length > 0)
        {
            error = "only http(s) addresses";
            return false;
        }
        string host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (host is "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal) || host.EndsWith(".local", StringComparison.Ordinal)
            || host.EndsWith(".lan", StringComparison.Ordinal) || host.EndsWith(".home.arpa", StringComparison.Ordinal) || !host.Contains('.'))
        {
            error = "only internet addresses";
            return false;
        }
        if (IPAddress.TryParse(host.Trim('[', ']'), out var ip) && !PublicIp(ip))
        {
            error = "only internet addresses";
            return false;
        }
        return true;
    }

    private static bool PublicIp(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return false;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return !(ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6Multicast);
        byte[] b = ip.GetAddressBytes();
        return !(b[0] is 10 or 127 or 0 || b[0] >= 224 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)
            || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] is >= 64 and <= 127));
    }

    private static string? Str(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];

    private static string OneOf(string? value, string[] allowed, string? fallback = null)
        => value is not null && allowed.Contains(value) ? value : fallback ?? allowed[0];
}

/// <summary>
/// One line of a design. <see cref="Text"/> is a template ("{main.temp|0.0} °C"); for a bar it gives a number shown
/// against <see cref="Max"/>, for a spark a number kept over time and drawn as a small chart.
/// </summary>
public sealed record DesignLine(string Kind, string Text, string Style, string Tone, double Max)
{
    public JsonObject ToJson()
    {
        var o = new JsonObject { ["kind"] = Kind, ["text"] = Text, ["style"] = Style, ["tone"] = Tone };
        if (Kind == "bar") o["max"] = Max;
        return o;
    }
}
