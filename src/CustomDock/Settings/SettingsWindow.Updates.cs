using System.Diagnostics;
using System.Windows;
using CustomDock.Core;
using CustomDock.Services;

namespace CustomDock.Settings;

/// <summary>Settings › About › Updates.</summary>
public partial class SettingsWindow
{
    private void LoadUpdates()
    {
        ShowUpdate(AppServices.Updates.Available);
        if (AppServices.Updates.Phase is not UpdatePhase.None and not UpdatePhase.Available) WatchInstall();
        UpdateStatusRow.Description = AppServices.Updates.LastChecked is { } last
            ? L.T("You have {0}. Last checked {1}.", UpdateService.CurrentRelease, last.ToString("g", System.Globalization.CultureInfo.CurrentCulture))
            : L.T("You have {0}.", UpdateService.CurrentRelease);
    }

    private void ShowUpdate(ReleaseInfo? release)
    {
        UpdateCard.Visibility = release is null ? Visibility.Collapsed : Visibility.Visible;
        if (release is null) return;
        UpdateTitle.Text = L.T("DockHub {0} is available", release.Version);
        var notes = release.Notes.Replace("\r", "").Split('\n').Where(l => l.Trim().Length > 0).Take(8);
        UpdateNotes.Text = string.Join("\n", notes);
        InstallUpdateButton.IsEnabled = release.InstallerUrl is not null;
    }

    private async void OnCheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        CheckUpdatesButton.Content = L.T("Checking…");
        try
        {
            var release = await AppServices.Updates.CheckAsync(userInitiated: true);
            ShowUpdate(release);
            UpdateStatusRow.Description = release is null
                ? L.T("DockHub {0} is the latest version.", UpdateService.CurrentRelease)
                : L.T("You have {0}.", UpdateService.CurrentRelease);
        }
        catch (Exception ex)
        {
            UpdateStatusRow.Description = L.T("Couldn't reach GitHub: {0}", ex.Message);
        }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
            CheckUpdatesButton.Content = L.T("Check now");
        }
    }

    // Settings shows the same background install as the dock's Update button and the update card.
    private void OnInstallUpdateClick(object sender, RoutedEventArgs e)
    {
        if (AppServices.Updates.Available is null) return;
        WatchInstall();
        _ = AppServices.Updates.InstallAsync();
    }

    private bool _watchingInstall;

    private void WatchInstall()
    {
        if (_watchingInstall) return;
        _watchingInstall = true;
        AppServices.Updates.Changed += OnInstallChanged;
        Closed += (_, _) => AppServices.Updates.Changed -= OnInstallChanged;
        OnInstallChanged();
    }

    private void OnInstallChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnInstallChanged);
            return;
        }
        var updates = AppServices.Updates;
        InstallUpdateButton.IsEnabled = updates.Phase is UpdatePhase.Available or UpdatePhase.Failed && updates.Available?.InstallerUrl is not null;
        UpdateProgress.Text = updates.Phase switch
        {
            UpdatePhase.Downloading => L.T("Downloading… {0}", updates.Progress.ToString("P0", System.Globalization.CultureInfo.CurrentCulture)),
            UpdatePhase.Installing => L.T("Installing… DockHub closes and starts again by itself."),
            UpdatePhase.Failed => L.T("The update failed: {0}", updates.LastError ?? ""),
            _ => "",
        };
    }

    private void OnShowWhatsNewClick(object sender, RoutedEventArgs e) => Dock.WhatsNewWindow.ShowCurrent(this);

    private void OnShowWhatsNewTourClick(object sender, RoutedEventArgs e) => new Dock.WhatsNewTour { Owner = this }.Show();

    private void OnShowWelcomeClick(object sender, RoutedEventArgs e) => App.Instance.ShowWelcome();

    private void OnReleaseNotesClick(object sender, RoutedEventArgs e)
    {
        string url = AppServices.Updates.Available?.PageUrl ?? "https://github.com/sametgurtuna/DockHub/releases";
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }
}
