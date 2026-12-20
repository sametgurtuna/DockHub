using System.Text;
using DockHub.Core.Feeds;

namespace DockHub.Core.Tests;

public class FeedEncodingTests
{
    private static byte[] Bytes(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    [Theory]
    [InlineData(null)]
    [InlineData("utf-8")]
    public void A_turkish_feed_in_iso_8859_9_keeps_its_letters(string? headerCharset)
    {
        // The site says the encoding only in the XML declaration (or gets the header wrong).
        string text = FeedParser.Decode(Bytes("feed-iso-8859-9.xml"), headerCharset, "ornek.com.tr");
        var feed = FeedParser.Parse(text);
        Assert.NotNull(feed);
        Assert.Equal("Örnek Haber", feed!.Value.Title);
        var item = Assert.Single(feed.Value.Items);
        Assert.Equal("Doğu Karadeniz'de şiddetli yağış uyarısı", item.Title);
        Assert.Contains("Işık, ğ, ü, ş, ı, ö, ç ve İ", item.Summary);
    }

    [Fact]
    public void A_utf8_byte_order_mark_is_dropped()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("<rss><channel><title>Ağ</title></channel></rss>")).ToArray();
        Assert.Equal("<rss><channel><title>Ağ</title></channel></rss>", FeedParser.Decode(bytes, null));
    }

    [Fact]
    public void Without_a_declaration_the_header_decides()
    {
        var bytes = Encoding.Latin1.GetBytes("<rss><channel><title>Größe</title></channel></rss>");
        Assert.Contains("Größe", FeedParser.Decode(bytes, "ISO-8859-1"));
    }

    [Fact]
    public void Without_any_hint_utf8_is_tried_then_windows_1254_for_turkish_sites()
    {
        Assert.Contains("çiçek", FeedParser.Decode(Encoding.UTF8.GetBytes("<rss><title>çiçek</title></rss>"), null, "site.com.tr"));
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var turkish = Encoding.GetEncoding("windows-1254").GetBytes("<rss><title>şişe ığdır</title></rss>");
        Assert.Contains("şişe ığdır", FeedParser.Decode(turkish, null, "site.com.tr"));
    }

    [Fact]
    public void Every_suggested_feed_is_still_offered_once()
    {
        Assert.DoesNotContain(FeedParser.Suggestions, s => s.Name == "GameStar");
        Assert.Equal(FeedParser.Suggestions.Length, FeedParser.Suggestions.Select(s => s.Url).Distinct().Count());
    }
}
