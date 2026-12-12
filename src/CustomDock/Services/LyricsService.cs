using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CustomDock.Core;

namespace CustomDock.Services;

/// <summary>
/// Lyrics of the playing song from LRCLIB (lrclib.net: free, no key), timed when it has them. Answers, including
/// "none", are kept in the cache folder for a month, so a song is asked for once.
/// </summary>
public static class LyricsService
{
    private const string Api = "https://lrclib.net/api/";
    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);
    private static readonly TimeSpan KeepNoneFor = TimeSpan.FromDays(3);
    private static readonly HttpClient Http = CreateClient();
    private static readonly string Folder = Path.Combine(AppPaths.CacheDir, "lyrics");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The lyrics of a song, <see cref="Lyrics.None"/> when there are none (or nothing could be asked).</summary>
    public static async Task<Lyrics> GetAsync(string artist, string title, string album, TimeSpan duration, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(title)) return Lyrics.None;
        string key = Lyrics.Key(artist, title, duration);
        if (ReadCache(key) is { } cached) return ToLyrics(cached);

        Entry? entry = null;
        try
        {
            entry = await FetchAsync(artist, title, album, duration, token);
            string clean = Lyrics.CleanTitle(title);
            if (entry is null && clean.Length > 0 && clean != title)
                entry = await FetchAsync(artist, clean, album, duration, token);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Offline or LRCLIB is down: say nothing now and ask again next time.
            Log.Debug($"Lyrics lookup failed: {ex.Message}");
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
    private static async Task<Entry?> FetchAsync(string artist, string title, string album, TimeSpan duration, CancellationToken token)
    {
        var query = new StringBuilder($"get?track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}");
        if (album.Length > 0) query.Append("&album_name=").Append(Uri.EscapeDataString(album));
        if (duration > TimeSpan.Zero) query.Append("&duration=").Append((int)Math.Round(duration.TotalSeconds));
        using (var response = await Http.GetAsync(Api + query, token))
        {
            if (response.IsSuccessStatusCode)
            {
                var exact = await response.Content.ReadFromJsonAsync<Entry>(Json, token);
                if (exact is not null && (exact.SyncedLyrics is { Length: > 0 } || exact.PlainLyrics is { Length: > 0 } || exact.Instrumental)) return exact;
            }
            else if (response.StatusCode != HttpStatusCode.NotFound)
            {
                response.EnsureSuccessStatusCode();
            }
        }

        string search = $"search?track_name={Uri.EscapeDataString(title)}" + (artist.Length > 0 ? $"&artist_name={Uri.EscapeDataString(artist)}" : "");
        var results = await Http.GetFromJsonAsync<List<Entry>>(Api + search, Json, token) ?? new List<Entry>();
        return results
            .Where(r => r.SyncedLyrics is { Length: > 0 } || r.PlainLyrics is { Length: > 0 })
            .Where(r => duration <= TimeSpan.Zero || r.Duration <= 0 || Math.Abs(r.Duration - duration.TotalSeconds) <= 4)
            .OrderByDescending(r => r.SyncedLyrics is { Length: > 0 })
            .ThenBy(r => duration > TimeSpan.Zero ? Math.Abs(r.Duration - duration.TotalSeconds) : 0)
            .FirstOrDefault();
    }

    // ------------------------------------------------------------------ Cache

    private static string CachePath(string key)
    {
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key)))[..20].ToLowerInvariant();
        return Path.Combine(Folder, hash + ".json");
    }

    private static Entry? ReadCache(string key)
    {
        try
        {
            var path = CachePath(key);
            if (!File.Exists(path)) return null;
            var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(path), Json);
            bool none = entry is null || (entry.SyncedLyrics is null && entry.PlainLyrics is null && !entry.Instrumental);
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > (none ? KeepNoneFor : KeepFor)) return null;
            return entry;
        }
        catch
        {
            return null;
        }
    }

    private static void WriteCache(string key, Entry entry)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(CachePath(key), JsonSerializer.Serialize(entry, Json));
        }
        catch (Exception ex)
        {
            Log.Debug($"Lyrics cache write failed: {ex.Message}");
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        string version = typeof(LyricsService).Assembly.GetName().Version?.ToString(3) ?? "1";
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
