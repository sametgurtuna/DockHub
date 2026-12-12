using System.Windows;
using CustomDock.Core;
using CustomDock.Dock;
using CustomDock.Services;

namespace CustomDock.Settings;

public partial class SettingsWindow
{
    /// <summary>Copies the local notch API's token, with the address, for pasting into an app or a script.</summary>
    private void OnNotchApiCopyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(ActivityApiServer.Token());
            NotchApiCopyButton.Content = L.T("Copied");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Couldn't copy the notch API token");
        }
    }

    /// <summary>A new token: apps that had the old one stop working until they get this one.</summary>
    private void OnNotchApiNewTokenClick(object sender, RoutedEventArgs e)
    {
        if (ConfirmDialog.Show(L.T("Make a new token?"), L.T("Apps and scripts that use the old token can't show activities until you give them the new one."),
                "", this, new DialogButton("cancel", L.T("Cancel"), IsCancel: true),
                new DialogButton("new", L.T("New token"), DialogButtonKind.Primary)) != "new")
            return;
        ActivityApiServer.NewToken();
        NotchApiCopyButton.Content = L.T("Copy token");
    }
}
