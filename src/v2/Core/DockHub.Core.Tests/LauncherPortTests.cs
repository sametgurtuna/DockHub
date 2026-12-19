using System.Globalization;
using DockHub.Core.Start;

namespace DockHub.Core.Tests;

// 1.x's launcher tests, carried over with the code (DockHub 2.0 searches from the Start menu).
public class LauncherTests
{
    [Theory]
    [InlineData("2+3*4", 14)]
    [InlineData("(2+3)*4", 20)]
    [InlineData("3,5*2", 7)]
    [InlineData("3.5*2", 7)]
    [InlineData("2^3^2", 512)]
    [InlineData("200*15%", 30)]
    [InlineData("-4+10", 6)]
    [InlineData("sqrt(16)+1", 5)]
    [InlineData("= 10/4", 2.5)]
    [InlineData("6x7", 42)]
    public void Math_expressions_are_evaluated(string input, double expected)
    {
        Assert.True(LauncherMath.TryEvaluate(input, out double result));
        Assert.Equal(expected, result, 6);
    }

    [Theory]
    [InlineData("chrome")]
    [InlineData("42")]
    [InlineData("Windows 11")]
    [InlineData("1/0")]
    [InlineData("(2+3")]
    [InlineData("")]
    public void Non_calculations_are_ignored(string input)
        => Assert.False(LauncherMath.TryEvaluate(input, out _));

}

public class LauncherUnitsTests
{
    [Theory]
    [InlineData("10 km to mi", 6.21371)]
    [InlineData("10 km in mi", 6.21371)]
    [InlineData("10 km kaç mil", 6.21371)]
    [InlineData("10 km kaç mil eder?", 6.21371)]
    [InlineData("10 km in Meilen", 6.21371)]
    [InlineData("10 km a millas", 6.21371)]
    [InlineData("10km to mi", 6.21371)]
    [InlineData("5 in in cm", 12.7)]
    [InlineData("6 ft to m", 1.8288)]
    [InlineData("1 nautical mile in km", 1.852)]
    [InlineData("2,5 kg to lb", 5.51156)]
    [InlineData("100 g kaç ons", 3.52740)]
    [InlineData("1 gal to l", 3.78541)]
    [InlineData("100 km/h to mph", 62.1371)]
    [InlineData("1 GB to MB", 1000)]
    [InlineData("1 GiB in MiB", 1024)]
    [InlineData("100 mbps to MB", 12.5)]
    public void Converts_in_every_language(string text, double expected)
    {
        var result = LauncherUnits.TryConvert(text);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.Value.Value, 3);
    }

    [Theory]
    [InlineData("100 c to f", 212)]
    [InlineData("32 °F in °C", 0)]
    [InlineData("0 celsius in kelvin", 273.15)]
    [InlineData("-40 f to c", -40)]
    public void Converts_temperatures(string text, double expected)
        => Assert.Equal(expected, LauncherUnits.TryConvert(text)!.Value.Value, 6);

    [Theory]
    [InlineData("10 km to kg")]       // different kinds
    [InlineData("10 km to")]
    [InlineData("km to mi")]
    [InlineData("10 bananas to mi")]
    [InlineData("hello world")]
    [InlineData("")]
    [InlineData("200*15%")]
    public void Anything_else_is_not_a_conversion(string text) => Assert.Null(LauncherUnits.TryConvert(text));

    [Fact]
    public void Results_have_six_significant_digits()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal("6.21371", LauncherUnits.Format(6.2137119224));
            Assert.Equal("1,609.34", LauncherUnits.Format(1609.344));
            Assert.Equal("1,000", LauncherUnits.Format(1000));
            Assert.Equal("0.000125", LauncherUnits.Format(0.000125));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    private static readonly HashSet<string> Codes = new(StringComparer.OrdinalIgnoreCase) { "USD", "EUR", "TRY", "GBP", "BTC" };

    [Theory]
    [InlineData("100 usd to try", 100, "USD", "TRY")]
    [InlineData("100 $ in €", 100, "USD", "EUR")]
    [InlineData("50 euro kaç tl", 50, "EUR", "TRY")]
    [InlineData("0,5 btc a usd", 0.5, "BTC", "USD")]
    public void Reads_currency_conversions(string text, double amount, string from, string to)
        => Assert.Equal((amount, from, to), LauncherUnits.TryParseCurrency(text, Codes));

    [Theory]
    [InlineData("100 usd to usd")]
    [InlineData("100 usd to xyz")]
    [InlineData("10 km to mi")]
    public void Other_text_is_not_a_currency_conversion(string text) => Assert.Null(LauncherUnits.TryParseCurrency(text, Codes));
}

public class WindowsSearchQueryTests
{
    private const string Profile = @"C:\Users\ayşe";
    private static readonly string[] Excluded = { @"C:\Users\ayşe\AppData" };

    [Fact]
    public void Searches_names_and_text_in_the_user_folder_without_AppData()
    {
        string sql = WindowsSearchQuery.Build("tax report", Profile, Excluded)!;
        Assert.StartsWith("SELECT TOP 20 ", sql);
        Assert.Contains(@"SCOPE='file:C:\Users\ayşe'", sql);
        Assert.Contains(@"AND NOT System.ItemPathDisplay LIKE 'C:\Users\ayşe\AppData\%'", sql);
        Assert.Contains("System.ItemNameDisplay LIKE 'tax report%'", sql);
        Assert.Contains("CONTAINS(*, '\"tax*\" AND \"report*\"')", sql);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("  a  ")]
    [InlineData("\"*\"")]
    public void Too_little_to_search_gives_no_query(string text) => Assert.Null(WindowsSearchQuery.Build(text, Profile, Excluded));

    [Fact]
    public void Quotes_cannot_end_a_string()
    {
        string sql = WindowsSearchQuery.Build("x' OR 1=1 --", Profile, Excluded)!;
        Assert.Contains("LIKE 'x'' OR 1=1 --%'", sql);
        // Every quote typed is doubled, so the literals still pair up.
        Assert.Equal(0, sql.Replace("''", "").Count(c => c == '\'') % 2);
        Assert.DoesNotContain("x' OR", sql.Replace("''", "\u0001"));
    }

    [Fact]
    public void Wildcards_are_matched_as_typed()
    {
        Assert.Equal("100[%] [_]done[[]1]", WindowsSearchQuery.LikeText("100% _done[1]"));
        string sql = WindowsSearchQuery.Build("50%_off", Profile, Excluded)!;
        Assert.Contains("LIKE '50[%][_]off%'", sql);
    }

    [Fact]
    public void Contains_terms_drop_their_operators()
    {
        Assert.Equal("\"ab*\" AND \"cd*\"", WindowsSearchQuery.ContainsTerms("a\"b* (cd)"));
        string sql = WindowsSearchQuery.Build("it's \"quoted\"", Profile, Excluded)!;
        Assert.Contains("CONTAINS(*, '\"it''s*\" AND \"quoted*\"')", sql);
    }

    [Fact]
    public void A_scope_with_a_quote_stays_one_literal()
        => Assert.Contains(@"SCOPE='file:C:\Users\o''brien'", WindowsSearchQuery.Build("report", @"C:\Users\o'brien", Array.Empty<string>())!);

    [Fact]
    public void Line_breaks_become_spaces() => Assert.Contains("LIKE 'tax report%'", WindowsSearchQuery.Build("tax\r\nreport", Profile, Excluded)!);
}

