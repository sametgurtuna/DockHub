using CustomDock.Core;

namespace CustomDock.Tests;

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
}
