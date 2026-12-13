using CustomDock.Core;

namespace CustomDock.Tests;

public class FullscreenRulesTests
{
    private const long WS_OVERLAPPEDWINDOW = 0x00CF0000L;
    private const long WS_POPUP = 0x80000000L;
    private const long WS_VISIBLE = 0x10000000L;

    [Fact]
    public void MaximizedBrowserIsNotFullscreen() =>
        Assert.False(FullscreenRules.IsRealFullscreen(WS_OVERLAPPEDWINDOW | WS_VISIBLE, maximized: true));

    [Fact]
    public void BrowserAfterF11IsFullscreen() =>
        Assert.True(FullscreenRules.IsRealFullscreen((WS_OVERLAPPEDWINDOW & ~(FullscreenRules.WS_CAPTION | FullscreenRules.WS_THICKFRAME)) | WS_VISIBLE, maximized: false));

    [Fact]
    public void BorderlessGameIsFullscreen()
    {
        Assert.True(FullscreenRules.IsRealFullscreen(WS_POPUP | WS_VISIBLE, maximized: false));
        Assert.True(FullscreenRules.IsRealFullscreen(WS_POPUP | WS_VISIBLE, maximized: true));
    }

    [Fact]
    public void ThickFrameAloneStillMeansAWindow() =>
        Assert.False(FullscreenRules.IsRealFullscreen(WS_POPUP | FullscreenRules.WS_THICKFRAME, maximized: true));
}
