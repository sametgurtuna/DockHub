using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using CustomDock.Core;
using CustomDock.Services;

namespace CustomDock.Dock;

/// <summary>
/// The main dock's Update pill, at the right end next to the control center: shown while a newer DockHub is
/// offered. A click downloads and installs it in the background; the pill shows the download, then Installing, and
/// DockHub starts again as the new version.
/// </summary>
public partial class DockWindow
{
    private void AttachUpdateButton()
    {
        AppServices.Updates.Changed += OnUpdateStateChanged;
        UpdateButton.ContextMenu = new ContextMenu();
        UpdateButton.ContextMenuOpening += OnUpdateMenuOpening;
        OnUpdateStateChanged();
    }

    private void DetachUpdateButton() => AppServices.Updates.Changed -= OnUpdateStateChanged;

    private void OnUpdateStateChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnUpdateStateChanged);
            return;
        }
        var updates = AppServices.Updates;
        if (_closing || updates.Offered is not { } release)
        {
            UpdateButton.Visibility = Visibility.Collapsed;
            return;
        }

        UpdateButton.Visibility = Visibility.Visible;
        var (glyph, text, tip) = updates.Phase switch
        {
            UpdatePhase.Downloading => ("", updates.Progress.ToString("P0", CultureInfo.CurrentCulture),
                L.T("Downloading DockHub {0}…", release.Version)),
            UpdatePhase.Installing => ("", L.T("Installing…"),
                L.T("DockHub {0} is being installed. DockHub starts again by itself.", release.Version)),
            UpdatePhase.Failed => ("", L.T("Retry"),
                L.T("The update failed: {0}", updates.LastError ?? "")),
            _ => ("", L.T("Update"), L.T("DockHub {0} is available. Click to install it in the background.", release.Version)),
        };
        UpdateGlyph.Text = glyph;
        // The vertical dock has room for the glyph only; the tooltip says the rest.
        UpdateText.Text = text;
        UpdateText.Visibility = IsVertical ? Visibility.Collapsed : Visibility.Visible;
        UpdatePill.SetResourceReference(Border.BackgroundProperty, updates.Phase == UpdatePhase.Failed ? "AccentOrangeBrush" : "AccentBlueBrush");
        UpdateButton.ToolTip = tip;
        AutomationProperties.SetName(UpdateButton, tip);
    }

    private void OnUpdateClick(object sender, RoutedEventArgs e)
    {
        if (AppServices.Updates.Phase is UpdatePhase.Available or UpdatePhase.Failed)
            _ = AppServices.Updates.InstallAsync();
    }

    private void OnUpdateMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (AppServices.Updates.Offered is not { } release || UpdateButton.ContextMenu is not { } menu)
        {
            e.Handled = true;
            return;
        }
        bool busy = AppServices.Updates.Phase is UpdatePhase.Downloading or UpdatePhase.Installing;
        menu.Items.Clear();
        menu.Items.Add(DockMenu.Item("Update now", "\uE896", () => _ = AppServices.Updates.InstallAsync(), !busy));
        menu.Items.Add(DockMenu.Item("What's new", "\uE8A5", () => Process.Start(new ProcessStartInfo(release.PageUrl) { UseShellExecute = true })));
        menu.Items.Add(DockMenu.Item("Skip this version", "\uE711", () => AppServices.Updates.Skip(release), !busy));
    }
}
