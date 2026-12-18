using System.Net;
using System.Text;
using DockHub.Core.Media;

namespace DockHub.Core.Tests;

public class LyricsTests
{
    private const string Lrc = """
        [ar:Someone]
        [ti:A song]
        [00:12.00]First line
        [00:15.50]Second line
        [00:19.2]
        [00:21.345][01:05.00]Chorus
        [00:30.00]After the chorus
        """;

    [Fact]
    public void Timed_lines_are_read_in_order_with_repeats()
    {
        var lyrics = Lyrics.ParseLrc(Lrc);
        Assert.True(lyrics.Synced);
        Assert.Equal(new[] { "First line", "Second line", "", "Chorus", "After the chorus", "Chorus" }, lyrics.Lines.Select(l => l.Text));
        Assert.Equal(TimeSpan.FromMilliseconds(19200), lyrics.Lines[2].At);
        Assert.Equal(TimeSpan.FromMilliseconds(21345), lyrics.Lines[3].At);
        Assert.Equal(TimeSpan.FromSeconds(65), lyrics.Lines[^1].At);
    }

    [Theory]
    [InlineData(0, -1)]
    [InlineData(11.99, -1)]
    [InlineData(12, 0)]
    [InlineData(15.49, 0)]
    [InlineData(15.5, 1)]
    [InlineData(40, 4)]
    [InlineData(500, 5)]
    public void The_line_being_sung_is_found(double seconds, int index)
        => Assert.Equal(index, Lyrics.ParseLrc(Lrc).IndexAt(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void The_offset_tag_moves_every_line()
    {
        var lyrics = Lyrics.ParseLrc("[offset:+500]\n[00:10.00]Hello\n[00:00.20]Start");
        Assert.Equal(TimeSpan.Zero, lyrics.Lines[0].At);
        Assert.Equal(TimeSpan.FromSeconds(9.5), lyrics.Lines[1].At);
    }

    [Fact]
    public void Plain_lyrics_keep_one_blank_line_between_verses()
    {
        var lyrics = Lyrics.ParsePlain("\nOne\nTwo\n\n\n\nThree\n\n");
        Assert.False(lyrics.Synced);
        Assert.Equal(new[] { "One", "Two", "", "Three" }, lyrics.Lines.Select(l => l.Text));
        Assert.Equal(-1, lyrics.IndexAt(TimeSpan.FromMinutes(1)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("[ar:Only tags]\n[ti:Nothing else]")]
    [InlineData("words without times")]
    public void Nothing_to_follow_is_empty(string? lrc) => Assert.True(Lyrics.ParseLrc(lrc).IsEmpty);

    [Theory]
    [InlineData("Let It Be (Remastered 2009)", "Let It Be")]
    [InlineData("Song - 2011 Remaster", "Song")]
    [InlineData("Song - Live", "Song")]
    [InlineData("Track [Official Video]", "Track")]
    [InlineData("Plain title", "Plain title")]
    [InlineData("Love (feat. Someone)", "Love")]
    public void Titles_lose_what_players_add(string title, string clean) => Assert.Equal(clean, Lyrics.CleanTitle(title));

    [Fact]
    public void The_cache_key_ignores_case_and_rounds_the_length()
        => Assert.Equal(Lyrics.Key(" Artist", "Title ", TimeSpan.FromSeconds(200.4)), Lyrics.Key("artist", "TITLE", TimeSpan.FromSeconds(199.6)));

    // ---------------------------------------------------------------- LRCLIB, with a made-up server

    private sealed class FakeLrclib(Func<string, (HttpStatusCode, string)> answer) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string url = request.RequestUri!.ToString();
            Asked.Add(url);
            var (status, body) = answer(url);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    [Fact]
    public async Task The_exact_match_is_asked_once_and_kept()
    {
        using var home = new TempHome();
        var server = new FakeLrclib(url => url.Contains("/get?")
            ? (HttpStatusCode.OK, """{ "syncedLyrics": "[00:01.00]One\n[00:02.00]Two", "plainLyrics": "One\nTwo", "duration": 180 }""")
            : (HttpStatusCode.OK, "[]"));
        var source = new LyricsSource(home.Root, new HttpClient(server));
        var lyrics = await source.GetAsync("Artist", "Song", "Album", TimeSpan.FromSeconds(180), CancellationToken.None);
        Assert.True(lyrics.Synced);
        Assert.Equal(["One", "Two"], lyrics.Lines.Select(l => l.Text));
        Assert.Contains("track_name=Song", server.Asked[0]);
        Assert.Contains("duration=180", server.Asked[0]);

        // From the cache folder the second time: nothing more is asked.
        var again = await source.GetAsync("Artist", "Song", "Album", TimeSpan.FromSeconds(180), CancellationToken.None);
        Assert.Equal(2, again.Lines.Count);
        Assert.Single(server.Asked);
        Assert.Single(Directory.GetFiles(Path.Combine(home.Root, "lyrics")));
    }

    [Fact]
    public async Task Without_an_exact_match_the_search_takes_the_closest_length_and_timed_lyrics_first()
    {
        using var home = new TempHome();
        var server = new FakeLrclib(url => url.Contains("/get?")
            ? (HttpStatusCode.NotFound, "{}")
            : (HttpStatusCode.OK, """
                [
                  { "plainLyrics": "Plain only", "duration": 200 },
                  { "syncedLyrics": "[00:01.00]Far off", "duration": 260 },
                  { "syncedLyrics": "[00:01.00]Close", "duration": 202 }
                ]
                """));
        var source = new LyricsSource(home.Root, new HttpClient(server));
        var lyrics = await source.GetAsync("Artist", "Song (Remastered 2011)", "", TimeSpan.FromSeconds(200), CancellationToken.None);
        Assert.Equal("Close", Assert.Single(lyrics.Lines).Text);
    }

    [Fact]
    public async Task An_exact_lookup_refused_for_a_missing_album_still_searches()
    {
        using var home = new TempHome();
        var server = new FakeLrclib(url => url.Contains("/get?")
            ? (HttpStatusCode.BadRequest, "{}")
            : (HttpStatusCode.OK, """[ { "syncedLyrics": "[00:01.00]Found", "duration": 0 } ]"""));
        var source = new LyricsSource(home.Root, new HttpClient(server));
        var lyrics = await source.GetAsync("Artist", "Video song", "", TimeSpan.Zero, CancellationToken.None);
        Assert.Equal("Found", Assert.Single(lyrics.Lines).Text);
        Assert.Equal(2, server.Asked.Count);
    }

    [Fact]
    public async Task None_is_kept_too_and_a_failure_is_not()
    {
        using var home = new TempHome();
        var empty = new FakeLrclib(url => url.Contains("/get?") ? (HttpStatusCode.NotFound, "{}") : (HttpStatusCode.OK, "[]"));
        var source = new LyricsSource(home.Root, new HttpClient(empty));
        Assert.True((await source.GetAsync("A", "Nothing", "", TimeSpan.Zero, CancellationToken.None)).IsEmpty);
        int asked = empty.Asked.Count;
        Assert.True((await source.GetAsync("A", "Nothing", "", TimeSpan.Zero, CancellationToken.None)).IsEmpty);
        Assert.Equal(asked, empty.Asked.Count);

        // LRCLIB down: nothing now, and nothing written, so it is asked again next time.
        var down = new FakeLrclib(_ => (HttpStatusCode.ServiceUnavailable, ""));
        var offline = new LyricsSource(home.Root, new HttpClient(down));
        Assert.True((await offline.GetAsync("A", "Down", "", TimeSpan.Zero, CancellationToken.None)).IsEmpty);
        Assert.True((await offline.GetAsync("A", "Down", "", TimeSpan.Zero, CancellationToken.None)).IsEmpty);
        Assert.Equal(2, down.Asked.Count);
    }

    [Fact]
    public void The_line_being_sung_sits_in_the_middle_row()
    {
        Assert.Equal(NotchRules.LyricLineHeight, NotchRules.LyricsOffset(-1));
        Assert.Equal(NotchRules.LyricLineHeight, NotchRules.LyricsOffset(0));
        Assert.Equal(-NotchRules.LyricLineHeight * 4, NotchRules.LyricsOffset(5));
        Assert.True(NotchRules.ExpandedWithLyrics.Height > NotchRules.Expanded.Height);
        Assert.True(NotchRules.WindowHeight >= NotchRules.ExpandedWithLyrics.Height + 12);
        Assert.Equal(NotchRules.ExpandedWithLyrics, NotchRules.SizeOf(NotchState.Expanded, lyrics: true));
        Assert.Equal(NotchRules.Compact, NotchRules.SizeOf(NotchState.Compact, lyrics: true));
    }
}
