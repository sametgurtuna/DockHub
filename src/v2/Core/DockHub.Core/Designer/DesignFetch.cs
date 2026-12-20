using System.Net.Http;
using System.Text.Json.Nodes;

namespace DockHub.Core.Designer;

/// <summary>
/// The designer's and the store's reads (in the dock; the widget itself reads through the widget process): a plain GET
/// of a checked address, DockHub's generic User-Agent and nothing about the user, at most 8 MB, 15 seconds.
/// </summary>
public static class DesignFetch
{
    public const string Agent = "DockHub/2 (+https://github.com/sametgurtuna/DockHub)";

    private static readonly Lazy<HttpClient> Http = new(() =>
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 8 << 20 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(Agent);
        return client;
    });

    public static async Task<JsonNode> JsonAsync(string url)
    {
        if (!url.StartsWith(DesignStore.IndexUrl, StringComparison.Ordinal) && !WidgetDesign.SafeUrl(url, out string? why))
            throw new HttpRequestException(why);
        byte[] body = await Http.Value.GetByteArrayAsync(url).ConfigureAwait(false);
        return JsonNode.Parse(body) ?? throw new HttpRequestException("empty answer");
    }
}
