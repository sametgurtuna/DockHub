using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace DockHub.Core.Feeds;

public sealed record FeedItem(string Title, string Link, DateTime? Published, string Source, string? Summary);

public sealed record FeedSuggestion(string Name, string Url, string Topic, string Language);

/// <summary>Reads RSS 2.0, RSS 1.0 (RDF) and Atom feeds, and finds the feed of a web page.</summary>
public static partial class FeedParser
{
    private static readonly XNamespace Atom = "http://www.w3.org/2005/Atom";
    private static readonly XNamespace Rss1 = "http://purl.org/rss/1.0/";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Content = "http://purl.org/rss/1.0/modules/content/";

    static FeedParser() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>
    /// Turns a downloaded feed into text. Many Turkish sites give their feeds as ISO-8859-9 or windows-1254 and say so
    /// only in the XML declaration, not in the HTTP header; reading them as UTF-8 breaks "ğ, ş, ı". The order is: a byte
    /// order mark, the XML declaration, the header's charset, then UTF-8 if the bytes are valid UTF-8 and windows-1254
    /// for a Turkish site (windows-1252 for others) if they are not.
    /// </summary>
    public static string Decode(byte[] bytes, string? headerCharset, string? host = null)
    {
        var encoding = BomEncoding(bytes, out int skip) ?? DeclaredEncoding(bytes) ?? Named(headerCharset);
        if (encoding is null)
        {
            try
            {
                return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                bool turkish = host is not null && host.EndsWith(".tr", StringComparison.OrdinalIgnoreCase);
                encoding = Named(turkish ? "windows-1254" : "windows-1252")!;
            }
        }
        return encoding.GetString(bytes, skip, bytes.Length - skip);
    }

    private static Encoding? BomEncoding(byte[] bytes, out int skip)
    {
        skip = 0;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            skip = 3;
            return new UTF8Encoding(false);
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            skip = 2;
            return Encoding.Unicode;
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            skip = 2;
            return Encoding.BigEndianUnicode;
        }
        return null;
    }

    /// <summary>The encoding named in <c>&lt;?xml … encoding="…"?&gt;</c> at the start of the bytes.</summary>
    private static Encoding? DeclaredEncoding(byte[] bytes)
    {
        string head = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 256));
        var match = Declaration().Match(head);
        return match.Success ? Named(match.Groups[1].Value) : null;
    }

    private static Encoding? Named(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        try
        {
            return Encoding.GetEncoding(name.Trim().Trim('"', '\''));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The feed's title and its items, newest first; null when the text isn't a feed.</summary>
    public static (string Title, List<FeedItem> Items)? Parse(string xml, string? fallbackTitle = null)
    {
        XDocument document;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersFromEntities = 1024 };
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            document = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }
        var root = document.Root;
        if (root is null) return null;

        string title;
        var items = new List<FeedItem>();
        if (root.Name == Atom + "feed")
        {
            title = Text(root.Element(Atom + "title")) ?? fallbackTitle ?? "";
            foreach (var entry in root.Elements(Atom + "entry"))
            {
                var link = entry.Elements(Atom + "link").FirstOrDefault(l => (string?)l.Attribute("rel") is null or "alternate")
                           ?? entry.Element(Atom + "link");
                Add(Text(entry.Element(Atom + "title")), (string?)link?.Attribute("href"),
                    Date(Text(entry.Element(Atom + "published")) ?? Text(entry.Element(Atom + "updated"))),
                    Text(entry.Element(Atom + "summary")) ?? Text(entry.Element(Atom + "content")));
            }
        }
        else if (root.Name.LocalName == "rss")
        {
            var channel = root.Element("channel");
            if (channel is null) return null;
            title = Text(channel.Element("title")) ?? fallbackTitle ?? "";
            foreach (var item in channel.Elements("item"))
                Add(Text(item.Element("title")), Text(item.Element("link")) ?? Text(item.Element("guid")),
                    Date(Text(item.Element("pubDate")) ?? Text(item.Element(Dc + "date"))),
                    Text(item.Element("description")) ?? Text(item.Element(Content + "encoded")));
        }
        else if (root.Name.LocalName == "RDF")
        {
            title = Text(root.Element(Rss1 + "channel")?.Element(Rss1 + "title")) ?? fallbackTitle ?? "";
            foreach (var item in root.Elements(Rss1 + "item"))
                Add(Text(item.Element(Rss1 + "title")), Text(item.Element(Rss1 + "link")), Date(Text(item.Element(Dc + "date"))),
                    Text(item.Element(Rss1 + "description")));
        }
        else
        {
            return null;
        }

        void Add(string? itemTitle, string? link, DateTime? published, string? summary)
        {
            itemTitle = Clean(itemTitle);
            if (string.IsNullOrEmpty(itemTitle) || string.IsNullOrWhiteSpace(link)) return;
            if (!Uri.TryCreate(link.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
            string? text = Clean(summary);
            if (text is { Length: > 240 }) text = text[..239].TrimEnd() + "…";
            items.Add(new FeedItem(itemTitle, uri.ToString(), published, Clean(title) ?? "", string.IsNullOrEmpty(text) ? null : text));
        }

        title = Clean(title) ?? "";
        return (title, items.OrderByDescending(i => i.Published ?? DateTime.MinValue).ToList());
    }

    private static string? Text(XElement? element) => element is null ? null : element.Value;

    /// <summary>Plain text: no tags, entities decoded, white space folded.</summary>
    public static string? Clean(string? text)
    {
        if (text is null) return null;
        string plain = Tags().Replace(text, " ");
        plain = WebUtility.HtmlDecode(plain);
        return Spaces().Replace(plain, " ").Trim();
    }

    /// <summary>RFC 822 dates of RSS ("Sat, 12 Dec 2026 15:04:05 +0300", "GMT", "EST") and ISO 8601 dates of Atom.</summary>
    public static DateTime? Date(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var iso) && !text.Contains(','))
            return iso.UtcDateTime;
        // Drop the day name, map the zone names to offsets.
        string value = DayName().Replace(text, "");
        var zone = Zone().Match(value);
        string offset = "+0000";
        if (zone.Success)
        {
            offset = zone.Groups[1].Value switch
            {
                "GMT" or "UT" or "UTC" or "Z" => "+0000",
                "EST" => "-0500", "EDT" => "-0400", "CST" => "-0600", "CDT" => "-0500",
                "MST" => "-0700", "MDT" => "-0600", "PST" => "-0800", "PDT" => "-0700",
                var numeric when numeric.Length == 5 => numeric,
                _ => "+0000",
            };
            value = value[..zone.Index].Trim();
        }
        string[] formats = { "d MMM yyyy HH:mm:ss", "d MMM yyyy HH:mm", "d MMM yy HH:mm:ss", "d MMMM yyyy HH:mm:ss" };
        if (DateTime.TryParseExact(value, formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var local))
        {
            int sign = offset[0] == '-' ? -1 : 1;
            var span = new TimeSpan(int.Parse(offset.Substring(1, 2), CultureInfo.InvariantCulture), int.Parse(offset.Substring(3, 2), CultureInfo.InvariantCulture), 0);
            return DateTime.SpecifyKind(local - sign * span, DateTimeKind.Utc);
        }
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var any) ? any.UtcDateTime : null;
    }

    /// <summary>The feed links a web page announces (&lt;link rel="alternate" type="application/rss+xml"&gt;), made absolute.</summary>
    public static List<string> Discover(string html, Uri page)
    {
        var found = new List<string>();
        foreach (Match link in LinkTag().Matches(html))
        {
            string tag = link.Value;
            string? rel = Attribute(tag, "rel"), type = Attribute(tag, "type"), href = Attribute(tag, "href");
            if (href is null || rel is null || !rel.Contains("alternate", StringComparison.OrdinalIgnoreCase)) continue;
            if (type is null || !(type.Contains("rss", StringComparison.OrdinalIgnoreCase) || type.Contains("atom", StringComparison.OrdinalIgnoreCase))) continue;
            if (Uri.TryCreate(page, WebUtility.HtmlDecode(href), out var absolute) && absolute.Scheme is "http" or "https" && !found.Contains(absolute.ToString()))
                found.Add(absolute.ToString());
        }
        return found;
    }

    private static string? Attribute(string tag, string name)
    {
        var match = Regex.Match(tag, $"""\b{name}\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>]+))""", RegexOptions.IgnoreCase);
        if (!match.Success) return null;
        return match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value;
    }

    /// <summary>Whether the text looks like a feed rather than a web page.</summary>
    public static bool LooksLikeFeed(string text)
    {
        var head = text.Length > 600 ? text[..600] : text;
        return head.Contains("<rss", StringComparison.OrdinalIgnoreCase) || head.Contains("<feed", StringComparison.OrdinalIgnoreCase)
               || head.Contains("<rdf:RDF", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Feeds to start with, by language; the English ones are offered in every language.</summary>
    public static readonly FeedSuggestion[] Suggestions =
    {
        new("The Verge", "https://www.theverge.com/rss/index.xml", "Technology", "en"),
        new("Ars Technica", "https://feeds.arstechnica.com/arstechnica/index", "Technology", "en"),
        new("ScienceDaily", "https://www.sciencedaily.com/rss/all.xml", "Science", "en"),
        new("Phys.org", "https://phys.org/rss-feed/", "Science", "en"),
        new("BBC News", "https://feeds.bbci.co.uk/news/rss.xml", "News", "en"),
        new("NPR", "https://feeds.npr.org/1001/rss.xml", "News", "en"),
        new("Polygon", "https://www.polygon.com/rss/index.xml", "Games", "en"),
        new("PC Gamer", "https://www.pcgamer.com/rss/", "Games", "en"),
        new("Webtekno", "https://www.webtekno.com/rss.xml", "Technology", "tr"),
        new("ShiftDelete.Net", "https://shiftdelete.net/feed", "Technology", "tr"),
        new("BBC Türkçe", "https://feeds.bbci.co.uk/turkce/rss.xml", "News", "tr"),
        new("NTV Gündem", "https://www.ntv.com.tr/gundem.rss", "News", "tr"),
        new("heise online", "https://www.heise.de/rss/heise-atom.xml", "Technology", "de"),
        new("Golem.de", "https://rss.golem.de/rss.php?feed=RSS2.0", "Technology", "de"),
        new("tagesschau", "https://www.tagesschau.de/xml/rss2", "News", "de"),
        new("Xataka", "https://www.xataka.com/feedburner.xml", "Technology", "es"),
        new("BBC Mundo", "https://feeds.bbci.co.uk/mundo/rss.xml", "News", "es"),
        new("El País", "https://feeds.elpais.com/mrss-s/pages/ep/site/elpais.com/portada", "News", "es"),
    };

    /// <summary>The suggestions for a language: its own first, then the English ones.</summary>
    public static IEnumerable<FeedSuggestion> SuggestionsFor(string language) =>
        Suggestions.Where(s => s.Language == language).Concat(language == "en" ? Array.Empty<FeedSuggestion>() : Suggestions.Where(s => s.Language == "en"));

    /// <summary>The items of several feeds together, newest first, without the same link twice.</summary>
    public static List<FeedItem> Merge(IEnumerable<IEnumerable<FeedItem>> feeds, int count) =>
        feeds.SelectMany(f => f)
            .GroupBy(i => i.Link, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderByDescending(i => i.Published ?? DateTime.MinValue)
            .Take(count)
            .ToList();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^\s*[A-Za-z]{3,9},\s*")]
    private static partial Regex DayName();

    [GeneratedRegex(@"\s([A-Z]{1,4}|[+-]\d{4})\s*$")]
    private static partial Regex Zone();

    [GeneratedRegex("""^\s*<\?xml[^>]*?\bencoding\s*=\s*["']([A-Za-z0-9._:-]+)["']""")]
    private static partial Regex Declaration();

    [GeneratedRegex("<link\\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex LinkTag();
}
