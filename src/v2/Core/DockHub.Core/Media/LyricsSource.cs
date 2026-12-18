using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DockHub.Core.Diagnostics;

namespace DockHub.Core.Media;

/// <summary>
/// Lyrics of the playing song from LRCLIB (lrclib.net: free, no key), timed when it has them. 1.x's LyricsService:
/// answers, "none" included, are kept in the cache folder (a month, three days for "none"), so a song is asked for
/// once. The notch asks only when its expanded view opens on a song, and never with the lyrics setting off.
/// </summary>
public sealed class LyricsSource
{
    public const string Api = "https://lrclib.net/api/";
    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);
    private static readonly TimeSpan KeepNoneFor = TimeSpan.FromDays(3);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly string _folder;
    private readonly TimeProvider _time;

    /// <param name="cacheFolder">The app's cache folder; lyrics go in its "lyrics" folder.</param>
    /// <param name="http">Tests give their own; otherwise one that names DockHub, as LRCLIB asks apps to.</param>
    public LyricsSource(string cacheFolder, HttpClient? http = null, TimeProvider? time = null)
    {
        _folder = Path.Combine(cacheFolder, "lyrics");
        _http = http ?? CreateClient();
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The lyrics of a song, <see cref="Lyrics.None"/> when there are none (or nothing could be asked).</summary>
    public async Task<Lyrics> GetAsync(string artist, string title, string album, TimeSpan duration, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(title)) return Lyrics.None;
        string key = Lyrics.Key(artist, title, duration);
        if (ReadCache(key) is { } cached) return ToLyrics(cached);

        Entry? entry;
        try
        {
            entry = await FetchAsync(artist, title, album, duration, token);
            string clean = Lyrics.CleanTitle(title);
            if (entry is null && clean.Length > 0 && clean != title)
                entry = await FetchAsync(artist, clean, album, duration, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            // Offline or LRCLIB is down: nothing now, asked again next time.
            Log.Info("lyrics: " + e.Message.Split('\n')[0].Trim());
            return Lyrics.None;
        }
        WriteCache(key, entry ?? new Entry());
        return ToLyrics(entry);
    }

    private static Lyrics ToLyrics(Entry? entry)
    {
        if (entry is null || entry.Instrumental) return Lyrics.None;
        var synced = Lyrics.ParseLrc(entry.SyncedLyrics);
        return synced.IsEmpty ? Lyrics.ParsePlain(entry.PlainLyrics) : synced;
    }

    /// <summary>The exact match first; then a search, taking the result closest in length.</summary>
    private async Task<Entry?> FetchAsync(string artist, string title, string album, TimeSpan duration, CancellationToken token)
    {
        var query = new StringBuilder($"get?track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}");
        if (album.Length > 0) query.Append("&album_name=").Append(Uri.EscapeDataString(album));
        if (duration > TimeSpan.Zero) query.Append("&duration=").Append((int)Math.Round(duration.TotalSeconds));
        using (var response = await _http.GetAsync(Api + query, token))
        {
            if (response.IsSuccessStatusCode)
            {
                var exact = await response.Content.ReadFromJsonAsync<Entry>(Json, token);
                if (exact is not null && (exact.SyncedLyrics is { Length: > 0 } || exact.PlainLyrics is { Length: > 0 } || exact.Instrumental)) return exact;
            }
            else if (response.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.BadRequest))
            {
                // 404 is "no exact match" and 400 a song missing its album or length: both go on to the search.
                response.EnsureSuccessStatusCode();
            }
        }

        string search = $"search?track_name={Uri.EscapeDataString(title)}" + (artist.Length > 0 ? $"&artist_name={Uri.EscapeDataString(artist)}" : "");
        var results = await _http.GetFromJsonAsync<List<Entry>>(Api + search, Json, token) ?? [];
        return results
            .Where(r => r.SyncedLyrics is { Length: > 0 } || r.PlainLyrics is { Length: > 0 })
            .Where(r => duration <= TimeSpan.Zero || r.Duration <= 0 || Math.Abs(r.Duration - duration.TotalSeconds) <= 4)
            .OrderByDescending(r => r.SyncedLyrics is { Length: > 0 })
            .ThenBy(r => duration > TimeSpan.Zero ? Math.Abs(r.Duration - duration.TotalSeconds) : 0)
            .FirstOrDefault();
    }

    // ---------------------------------------------------------------- Cache

    private string CachePath(string key)
    {
        string hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key)))[..20].ToLowerInvariant();
        return Path.Combine(_folder, hash + ".json");
    }

    private Entry? ReadCache(string key)
    {
        try
        {
            string path = CachePath(key);
            if (!File.Exists(path)) return null;
            var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(path), Json);
            bool none = entry is null || (entry.SyncedLyrics is null && entry.PlainLyrics is null && !entry.Instrumental);
            if (_time.GetUtcNow().UtcDateTime - File.GetLastWriteTimeUtc(path) > (none ? KeepNoneFor : KeepFor)) return null;
            return entry;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void WriteCache(string key, Entry entry)
    {
        try
        {
            Directory.CreateDirectory(_folder);
            File.WriteAllText(CachePath(key), JsonSerializer.Serialize(entry, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Info("lyrics cache: " + e.Message);
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        string version = typeof(LyricsSource).Assembly.GetName().Version?.ToString(3) ?? "2";
        // LRCLIB asks apps to name themselves.
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"DockHub/{version} (+https://github.com/sametgurtuna/DockHub)");
        return client;
    }

    private sealed class Entry
    {
        [JsonPropertyName("syncedLyrics")] public string? SyncedLyrics { get; set; }
        [JsonPropertyName("plainLyrics")] public string? PlainLyrics { get; set; }
        [JsonPropertyName("instrumental")] public bool Instrumental { get; set; }
        [JsonPropertyName("duration")] public double Duration { get; set; }
    }
}
