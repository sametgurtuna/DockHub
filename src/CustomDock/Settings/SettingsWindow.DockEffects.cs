using System.IO;
using System.Windows;
using CustomDock.Core;
using CustomDock.Dock;
using CustomDock.Services;
using Microsoft.Win32;

namespace CustomDock.Settings;

/// <summary>Settings › Appearance: dock sounds' preview and the icon pack (1.6).</summary>
public partial class SettingsWindow
{
    private void OnDockSoundsPreviewClick(object sender, RoutedEventArgs e) => DockSounds.Preview(DockSound.Launch);

    private void LoadIconPack()
    {
        string folder = _config.IconPack;
        if (folder.Length == 0)
        {
            IconPackStatus.Text = L.T("The apps' own icons.");
            IconPackClearButton.Visibility = Visibility.Collapsed;
            return;
        }
        IconPackClearButton.Visibility = Visibility.Visible;
        IconPackStatus.Text = Directory.Exists(folder)
            ? L.T("{0}: {1} pictures.", IconPackService.Name(folder), IconPackService.Count)
            : L.T("The folder {0} is missing.", folder);
    }

    private void OnIconPackFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = L.T("Folder with the icon pack's pictures") };
        if (Directory.Exists(_config.IconPack)) dialog.InitialDirectory = _config.IconPack;
        if (dialog.ShowDialog(this) != true) return;
        _config.IconPack = dialog.FolderName;
        LoadIconPack();
    }

    private void OnIconPackImportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = L.T("Icon packs") + $" (*{IconPack.Extension})|*{IconPack.Extension}|ZIP (*.zip)|*.zip" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            _config.IconPack = IconPackService.Import(dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Warn($"Icon pack import failed: {ex.Message}");
            ConfirmDialog.Show(L.T("Import failed"), ex.Message, "", this, new DialogButton("ok", "OK", DialogButtonKind.Primary));
        }
        LoadIconPack();
    }

    private void OnIconPackClearClick(object sender, RoutedEventArgs e)
    {
        _config.IconPack = "";
        LoadIconPack();
    }
}
