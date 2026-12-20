using DockHub.Core.Start;

namespace DockHub.Core.Tests;

public class EmojiNoteTests
{
    [Fact]
    public void Emoji_by_english_or_turkish_words()
    {
        Assert.Equal("❤️", Emojis.Find("heart")[0].Emoji);
        Assert.Equal("❤️", Emojis.Find("kalp")[0].Emoji);
        Assert.Contains(Emojis.Find("kal"), e => e.Emoji == "💔");
        Assert.Equal("🔥", Emojis.Find("fire")[0].Emoji);
        Assert.Equal(8, Emojis.Find("").Count);
        Assert.Empty(Emojis.Find("zzzzqq"));
        Assert.Equal("👍", Emojis.Find("thumbs up")[0].Emoji);
    }

    [Fact]
    public void Quick_notes()
    {
        Assert.Equal("buy milk", QuickNote.From("note: buy milk"));
        Assert.Equal("süt al", QuickNote.From("Not:süt al"));
        Assert.Null(QuickNote.From("note:   "));
        Assert.Null(QuickNote.From("notepad"));
        Assert.Equal("- 2026-12-20 09:05 a b", QuickNote.Line("a\nb", new DateTime(2026, 12, 20, 9, 5, 0)));
    }
}
