using CustomDock.Services;

namespace CustomDock.Tests;

/// <summary>Describing keyboard layout handles, including the empty one some foreground threads report.</summary>
public class KeyboardLayoutServiceTests
{
    [Fact]
    public void Empty_handle_is_described_without_throwing()
    {
        // GetKeyboardLayout returns 0 for some foreground threads; GetCultureInfo(0) throws ArgumentOutOfRangeException.
        var info = KeyboardLayoutService.Describe(IntPtr.Zero);

        Assert.Equal("?", info.Abbreviation);
        Assert.Equal("", info.LanguageName);
    }

    [Fact]
    public void Known_layout_gives_the_three_letter_language()
    {
        // 0x04090409: US English layout, en-US.
        var info = KeyboardLayoutService.Describe(new IntPtr(0x0409_0409));

        Assert.Equal("ENG", info.Abbreviation);
        Assert.False(string.IsNullOrEmpty(info.LanguageName));
    }
}
