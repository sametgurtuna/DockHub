namespace CustomDock.Core;

/// <summary>
/// Which windows count as full screen. ManagedShell calls a window full screen when it covers a whole display. With the
/// Windows taskbar hidden and an auto-hiding dock, nothing reserves screen space, so an ordinary maximized window (a
/// browser, an editor) covers the whole display too. That is not a game or a video: the dock must still slide in.
/// </summary>
public static class FullscreenRules
{
    public const long WS_CAPTION = 0x00C00000L;
    public const long WS_THICKFRAME = 0x00040000L;

    /// <summary>
    /// True for a real full-screen window. A maximized window that keeps a title bar or a sizing border is an ordinary
    /// window: browsers drop both (and leave the maximized state) for F11 and video, games use a bare popup.
    /// </summary>
    public static bool IsRealFullscreen(long style, bool maximized) =>
        !(maximized && (style & (WS_CAPTION | WS_THICKFRAME)) != 0);
}
