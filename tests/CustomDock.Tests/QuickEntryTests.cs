using CustomDock.Core;

namespace CustomDock.Tests;

public class QuickEntryTests
{
    // Saturday, 12 December 2026, 10:00.
    private static readonly DateTime Now = new(2026, 12, 12, 10, 0, 0);

    private static QuickEntry Todo(string input) => QuickEntryParser.Parse(input, Now)!;

    [Theory]
    [InlineData("todo süt al yarın 18:00", "süt al", "2026-12-13 18:00", true)]
    [InlineData("todo süt al yarın", "süt al", "2026-12-13 00:00", false)]
    [InlineData("todo buy milk tomorrow at 6pm", "buy milk", "2026-12-13 18:00", true)]
    [InlineData("todo call mom in 2 hours", "call mom", "2026-12-12 12:00", true)]
    [InlineData("görev annemi ara 2 saat sonra", "annemi ara", "2026-12-12 12:00", true)]
    [InlineData("todo çamaşır 30 dk sonra", "çamaşır", "2026-12-12 10:30", true)]
    [InlineData("todo faturayı öde öbür gün", "faturayı öde", "2026-12-14 00:00", false)]
    [InlineData("todo rapor cuma", "rapor", "2026-12-18 00:00", false)]
    [InlineData("todo report next monday 9:30", "report", "2026-12-14 09:30", true)]
    [InlineData("todo toplantı pazartesi saat 14", "toplantı", "2026-12-14 14:00", true)]
    [InlineData("todo spor akşam", "spor", "2026-12-12 19:00", true)]
    [InlineData("todo arkadaşlarla buluş akşam 8", "arkadaşlarla buluş", "2026-12-12 20:00", true)]
    [InlineData("todo kahvaltı sabah", "kahvaltı", "2026-12-13 09:00", true)]
    [InlineData("todo hediye al 24.12", "hediye al", "2026-12-24 00:00", false)]
    [InlineData("todo yılbaşı 31 Aralık 21:00", "yılbaşı", "2026-12-31 21:00", true)]
    [InlineData("todo gift dec 24", "gift", "2026-12-24 00:00", false)]
    [InlineData("todo vergi 15 mart", "vergi", "2027-03-15 00:00", false)]
    [InlineData("todo ilaç 18.30'da", "ilaç", "2026-12-12 18:30", true)]
    [InlineData("todo early 9:00", "early", "2026-12-13 09:00", true)]
    [InlineData("todo YARIN sabah koşu", "koşu", "2026-12-13 09:00", true)]
    [InlineData("todo yarin aksam sinema", "sinema", "2026-12-13 19:00", true)]
    [InlineData("todo gece 2 alarm", "alarm", "2026-12-13 02:00", true)]
    public void Dates_and_times_are_read(string input, string text, string due, bool hasTime)
    {
        var entry = Todo(input);
        Assert.Equal(QuickEntryKind.Todo, entry.Kind);
        Assert.Equal(text, entry.Text);
        Assert.Equal(DateTime.Parse(due, System.Globalization.CultureInfo.InvariantCulture), entry.Due);
        Assert.Equal(hasTime, entry.HasTime);
    }

    [Theory]
    [InlineData("todo read 2 chapters")]
    [InlineData("todo buy 3 apples")]
    [InlineData("todo marketten ekmek al")]
    [InlineData("todo sunday school notes")]
    public void Plain_tasks_have_no_date_unless_one_is_meant(string input)
    {
        var entry = Todo(input);
        if (input.Contains("sunday"))
        {
            Assert.Equal(new DateTime(2026, 12, 13), entry.Due);
            return;
        }
        Assert.Null(entry.Due);
        Assert.Equal(input[5..], entry.Text);
    }

    [Theory]
    [InlineData("not toplantı notları: bütçe 3 gün sonra", "toplantı notları: bütçe 3 gün sonra")]
    [InlineData("note remember the keys", "remember the keys")]
    [InlineData("Not   alışveriş listesi", "alışveriş listesi")]
    public void Notes_keep_their_text_as_typed(string input, string text)
    {
        var entry = QuickEntryParser.Parse(input, Now)!;
        Assert.Equal(QuickEntryKind.Note, entry.Kind);
        Assert.Equal(text, entry.Text);
        Assert.Null(entry.Due);
    }

    [Theory]
    [InlineData("todo")]
    [InlineData("todo ")]
    [InlineData("notepad")]
    [InlineData("nothing here")]
    [InlineData("calculator")]
    public void Other_queries_are_not_entries(string input) => Assert.Null(QuickEntryParser.Parse(input, Now));

    [Fact]
    public void An_impossible_date_is_left_in_the_text()
    {
        var entry = Todo("todo check 31.02");
        Assert.Null(entry.Due);
        Assert.Equal("check 31.02", entry.Text);
    }
}
