using DockHub.Core.Diagnostics;
using Microsoft.UI.Windowing;

namespace DockHub;

internal static class AppWindows
{
    /// <summary>
    /// Out of Alt+Tab and the taskbar. It goes through the taskbar's own interface, which fails while Explorer is
    /// starting or restarting; DockHub's windows are tool windows too, which says the same, so a failure is only noted.
    /// </summary>
    public static void HideFromSwitchers(this AppWindow window)
    {
        try
        {
            window.IsShownInSwitchers = false;
        }
        catch (Exception e)
        {
            Log.Warn("switchers: " + e.Message.Split('\n')[0].Trim());
        }
    }
}
