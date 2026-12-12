using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CustomDock.Core;
using CustomDock.Dock;
using CustomDock.Widgets.Web;
using Microsoft.Win32;

namespace CustomDock.Settings;

/// <summary>Settings › Widget gallery: installing HTML/JavaScript widgets (.dockwidget packages).</summary>
public partial class SettingsWindow
{
    private void OnInstallWebWidgetClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = L.T("Install a widget"),
            Filter = "DockHub widget (*.dockwidget;*.zip)|*.dockwidget;*.zip",
        };
        if (dialog.ShowDialog(this) != true) return;
        InstallWidgetPackage(dialog.FileName);
    }

    /// <summary>Checks a .dockwidget package, shows what it can reach, and installs it when the user agrees.</summary>
    public void InstallWidgetPackage(string packagePath)
    {
        var manifest = WebWidgetCatalog.Inspect(packagePath, out _, out var error);
        if (manifest is null)
        {
            ConfirmDialog.Show(L.T("Can't install this widget"), error ?? "", "", this, new DialogButton("ok", "OK", DialogButtonKind.Primary));
            return;
        }
        ConfirmAndInstall(manifest);
    }

    /// <summary>Shows what the widget will be able to reach, then installs it. True when installed.</summary>
    private bool ConfirmAndInstall(WebWidgetManifest manifest)
    {
        if (WebWidgetCatalog.Installed.FirstOrDefault(m => m.Id == manifest.Id) is { } installed)
            return ConfirmAndUpdate(installed, manifest);
        var permissions = new List<string>();
        if (manifest.Permissions.Network.Count > 0)
            permissions.Add(L.T("Internet access to: {0}", string.Join(", ", manifest.Permissions.Network)));
        foreach (string key in manifest.Permissions.NetworkFromSettings)
        {
            string label = manifest.Settings.FirstOrDefault(s => s.Key == key)?.Label ?? key;
            permissions.Add(L.T("Internet access to the address you enter in “{0}” (also plain http, for servers on your network)", label));
        }
        if (manifest.Permissions.Notifications) permissions.Add(L.T("Show notifications"));
        if (manifest.Permissions.Activities) permissions.Add(L.T("Show live activities in the notch"));
        if (permissions.Count == 0) permissions.Add(L.T("No internet access, no notifications"));
        string message = $"{manifest.Description}\n\n{L.T("Version {0}", manifest.Version)}" +
                         (manifest.Author is { } author ? $" · {author}" : "") +
                         $"\n\n{L.T("This widget can use:")}\n• " + string.Join("\n• ", permissions);

        if (ConfirmDialog.Show(L.T("Install “{0}”?", manifest.Name), message, "", this,
                new DialogButton("cancel", L.T("Cancel"), IsCancel: true),
                new DialogButton("install", L.T("Install"), DialogButtonKind.Primary)) != "install")
            return false;

        try
        {
            WebWidgetCatalog.Install(manifest);
            RebuildGallery();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Widget install failed");
            ConfirmDialog.Show(L.T("Can't install this widget"), ex.Message, "", this, new DialogButton("ok", "OK", DialogButtonKind.Primary));
            return false;
        }
    }

    /// <summary>
    /// A new version of an installed widget: what it may reach beyond the installed one (nothing new: a plain question),
    /// then the update, which keeps each copy's settings and storage.
    /// </summary>
    private bool ConfirmAndUpdate(WebWidgetManifest installed, WebWidgetManifest update)
    {
        var change = PermissionChange.Between(installed, update);
        var added = new List<string>();
        if (change.Hosts.Count > 0) added.Add(L.T("Internet access to: {0}", string.Join(", ", change.Hosts)));
        foreach (string label in change.ServerSettings)
            added.Add(L.T("Internet access to the address you enter in “{0}” (also plain http, for servers on your network)", label));
        if (change.Notifications) added.Add(L.T("Show notifications"));

        string message = L.T("Version {0} replaces version {1}. Settings and data of the widget stay.", update.Version, installed.Version);
        if (added.Count > 0) message += $"\n\n{L.T("The new version also asks for:")}\n• " + string.Join("\n• ", added);
        if (ConfirmDialog.Show(L.T("Update “{0}”?", update.Name), message, "", this,
                new DialogButton("cancel", L.T("Cancel"), IsCancel: true),
                new DialogButton("update", L.T("Update"), DialogButtonKind.Primary)) != "update")
            return false;

        try
        {
            WebWidgetCatalog.Install(update);
            RebuildGallery();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Widget update failed");
            ConfirmDialog.Show(L.T("Can't update this widget"), ex.Message, "", this, new DialogButton("ok", "OK", DialogButtonKind.Primary));
            return false;
        }
    }

    // ------------------------------------------------------------------ Updates

    private bool _updateCheckStarted;

    /// <summary>The updates found so far, then a fresh check (at most daily) when the gallery opens.</summary>
    private void ShowWidgetUpdates()
    {
        var updates = WebWidgetUpdates.Available();
        WidgetUpdatesList.Children.Clear();
        foreach (var update in updates)
        {
            var button = new Button { Content = L.T("Update"), Padding = new Thickness(14, 3, 14, 3), Margin = new Thickness(12, 0, 0, 0) };
            button.SetResourceReference(StyleProperty, "AccentButton");
            var link = update.Link;
            button.Click += async (_, _) => await DownloadAndInstallAsync(new[] { link }, button, null);
            var text = new TextBlock { Text = $"{update.Name}: {update.InstalledVersion} → {update.Version}", VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            DockPanel.SetDock(button, System.Windows.Controls.Dock.Right);
            row.Children.Add(button);
            row.Children.Add(text);
            WidgetUpdatesList.Children.Add(row);
        }
        WidgetUpdatesCard.Visibility = updates.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (_updateCheckStarted) return;
        _updateCheckStarted = true;
        WebWidgetUpdates.Changed += OnWidgetUpdatesChanged;
        Closed += (_, _) => WebWidgetUpdates.Changed -= OnWidgetUpdatesChanged;
        _ = WebWidgetUpdates.CheckAsync(WebWidgetDownloader.Client);
    }

    private void OnWidgetUpdatesChanged() => Dispatcher.BeginInvoke(ShowWidgetUpdates);

    // ------------------------------------------------------------------ Install from link

    private void OnInstallFromLinkClick(object sender, RoutedEventArgs e)
    {
        bool show = WidgetLinkCard.Visibility != Visibility.Visible;
        WidgetLinkCard.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        if (Clipboard.ContainsText() && Clipboard.GetText().Trim() is { } text && text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && WidgetLinkBox.Text.Length == 0)
            WidgetLinkBox.Text = text;
        WidgetLinkBox.Focus();
        WidgetLinkBox.SelectAll();
    }

    private void OnWidgetLinkKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        OnInstallLinkConfirmClick(sender, e);
    }

    private async void OnInstallLinkConfirmClick(object sender, RoutedEventArgs e)
    {
        string link = WidgetLinkBox.Text.Trim();
        if (link.Length == 0) return;
        if (await DownloadAndInstallAsync(new[] { link }, WidgetLinkInstallButton, WidgetLinkStatus))
        {
            WidgetLinkBox.Text = "";
            WidgetLinkCard.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Downloads (showing progress on the button), then asks before installing.</summary>
    private async Task<bool> DownloadAndInstallAsync(IReadOnlyList<string> links, Button button, TextBlock? status)
    {
        object content = button.Content;
        button.IsEnabled = false;
        button.Content = L.T("Downloading…");
        if (status is not null) status.Visibility = Visibility.Collapsed;
        try
        {
            var manifest = await WebWidgetDownloader.DownloadFirstAsync(links);
            return ConfirmAndInstall(manifest);
        }
        catch (Exception ex) when (ex is WebWidgetDownloader.DownloadException or HttpRequestException or TaskCanceledException or IOException)
        {
            Log.Warn($"Widget download failed: {ex.Message}");
            string message = ex is WebWidgetDownloader.DownloadException ? ex.Message : L.T("Couldn't download the widget: {0}", ex.Message);
            if (status is not null)
            {
                status.Text = message;
                status.Visibility = Visibility.Visible;
            }
            else
            {
                ConfirmDialog.Show(L.T("Can't install this widget"), message, "", this, new DialogButton("ok", "OK", DialogButtonKind.Primary));
            }
            return false;
        }
        finally
        {
            button.Content = content;
            button.IsEnabled = true;
        }
    }

    // ------------------------------------------------------------------ Featured

    private bool _indexRefreshStarted;

    /// <summary>The community list: the kept copy at once, then the fresh one when it arrives (at most daily).</summary>
    private void BuildFeaturedWidgets()
    {
        ShowWidgetUpdates();
        ShowWidgetIndex(WebWidgetIndex.Current());
        if (_indexRefreshStarted) return;
        _indexRefreshStarted = true;
        _ = RefreshWidgetIndexAsync();
    }

    private async Task RefreshWidgetIndexAsync()
    {
        if (await WebWidgetIndex.RefreshAsync(WebWidgetDownloader.Client) is { } fresh) ShowWidgetIndex(fresh);
    }

    private void ShowWidgetIndex(IReadOnlyList<WidgetIndexEntry> entries) => ShowCommunityCards(entries);

    private void OnOpenWidgetsFolderClick(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(WebWidgetCatalog.WidgetsDir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{WebWidgetCatalog.WidgetsDir}\"") { UseShellExecute = true });
    }

    private void RebuildGallery()
    {
        BuildGallery();
        BuildFeaturedWidgets();
    }
}
