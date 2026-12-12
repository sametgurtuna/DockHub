using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Dock;
using CustomDock.Plugins;

namespace CustomDock.Settings;

/// <summary>Settings › Launcher plugins: the installed ones with their settings, the store and install from a file.</summary>
public partial class SettingsWindow
{
    private PluginIndex? _pluginIndex;
    private string? _pluginSettingsOpen;
    private bool _storeLoading;

    private void LoadPlugins()
    {
        void OnChanged() => Dispatcher.BeginInvoke(RefreshPlugins);
        PluginCatalog.Changed += OnChanged;
        Closed += (_, _) => PluginCatalog.Changed -= OnChanged;
        RefreshPlugins();
        PluginsPage.IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true && _pluginIndex is null) _ = LoadStoreAsync(force: false);
        };
    }

    private void RefreshPlugins()
    {
        PluginRows.Children.Clear();
        if (PluginCatalog.All.Count == 0)
            PluginRows.Children.Add(new SettingRow { Glyph = "", Header = L.T("No plugins yet"), Description = L.T("Install one from the store below.") });
        foreach (var plugin in PluginCatalog.All)
        {
            PluginRows.Children.Add(BuildPluginRow(plugin));
            if (_pluginSettingsOpen == plugin.Id) PluginRows.Children.Add(BuildPluginSettings(plugin));
        }
        RefreshStore();
    }

    private SettingRow BuildPluginRow(PluginManifest plugin)
    {
        var p = plugin;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (_pluginIndex is { } index && PluginStore.UpdateFor(index, plugin) is { } update)
        {
            var updateButton = new Button { Content = L.T("Update to {0}", update.Version), Margin = new Thickness(0, 0, 8, 0) };
            updateButton.SetResourceReference(StyleProperty, "AccentButton");
            updateButton.Click += async (_, _) => await InstallFromStoreAsync(update, updateButton);
            buttons.Children.Add(updateButton);
        }
        if (plugin.Settings.Count > 0)
        {
            var settings = new Button { Content = _pluginSettingsOpen == plugin.Id ? L.T("Done") : L.T("Settings"), Margin = new Thickness(0, 0, 8, 0) };
            settings.Click += (_, _) =>
            {
                _pluginSettingsOpen = _pluginSettingsOpen == p.Id ? null : p.Id;
                RefreshPlugins();
            };
            buttons.Children.Add(settings);
        }
        if (!plugin.BuiltIn)
        {
            var remove = new Button { Content = PluginCatalog.HasBuiltIn(plugin.Id) ? L.T("Restore shipped version") : L.T("Remove"), Margin = new Thickness(0, 0, 12, 0) };
            remove.Click += (_, _) =>
            {
                if (ConfirmDialog.Show(L.T("Remove “{0}”?", p.Name), L.T("Its settings and saved data on this PC are deleted too."), "", this,
                        new DialogButton("cancel", L.T("Cancel"), IsCancel: true),
                        new DialogButton("remove", L.T("Remove"), DialogButtonKind.Danger)) == "remove")
                    PluginCatalog.Uninstall(p);
            };
            buttons.Children.Add(remove);
        }
        var toggle = new CheckBox { IsChecked = !PluginCatalog.IsDisabled(plugin.Id), VerticalAlignment = VerticalAlignment.Center, ToolTip = L.T("On") };
        toggle.SetResourceReference(StyleProperty, "ToggleSwitch");
        toggle.Click += (_, _) => PluginCatalog.SetEnabled(p.Id, toggle.IsChecked == true);
        buttons.Children.Add(toggle);

        var lines = new List<string> { plugin.Description };
        string about = L.T("Version {0}", plugin.Version) + (plugin.Author is { } author ? " · " + author : "") +
                       (plugin.BuiltIn ? " · " + L.T("Shipped with DockHub") : "");
        lines.Add(about);
        var aliases = plugin.Commands.Where(c => c.Alias is not null).Select(c => c.Alias!).ToList();
        lines.Add(aliases.Count > 0
            ? L.T("Commands: {0} (type {1} and a space)", string.Join(", ", plugin.Commands.Select(c => c.Title)), string.Join(", ", aliases))
            : L.T("Commands: {0}", string.Join(", ", plugin.Commands.Select(c => c.Title))));
        if (PluginCatalog.PermissionText(plugin) is { Count: > 0 } permissions) lines.Add(L.T("Can: {0}", string.Join("; ", permissions)));

        return new SettingRow
        {
            Glyph = PluginRules.Icon(plugin.Icon).Glyph ?? "",
            Header = plugin.Name,
            Description = string.Join("\n", lines.Where(l => l.Length > 0)),
            Content = buttons,
        };
    }

    /// <summary>The plugin's own settings, saved as soon as each one changes (secrets kept encrypted on this PC).</summary>
    private FrameworkElement BuildPluginSettings(PluginManifest plugin)
    {
        var panel = new StackPanel { Margin = new Thickness(36, 0, 0, 8) };
        var values = PluginCatalog.Settings(plugin);
        var saved = PluginCatalog.SavedSettings(plugin.Id);
        foreach (var setting in plugin.Settings)
        {
            var s = setting;
            FrameworkElement control;
            switch (setting.Type)
            {
                case "toggle":
                {
                    var box = new CheckBox { IsChecked = values[s.Key]?.GetValueKind() == JsonValueKind.True };
                    box.SetResourceReference(StyleProperty, "ToggleSwitch");
                    box.Click += (_, _) => PluginCatalog.SetSetting(plugin, s.Key, JsonValue.Create(box.IsChecked == true));
                    control = box;
                    break;
                }
                case "choice":
                {
                    var options = s.Options ?? new List<string>();
                    var combo = new ComboBox { ItemsSource = options, Width = 220 };
                    combo.SelectedItem = values[s.Key] is JsonValue v && v.TryGetValue<string>(out var current) && options.Contains(current) ? current : options.FirstOrDefault();
                    combo.SelectionChanged += (_, _) => PluginCatalog.SetSetting(plugin, s.Key, JsonValue.Create(combo.SelectedItem as string));
                    control = combo;
                    break;
                }
                case "secret":
                {
                    var box = new PasswordBox { Width = 260, ToolTip = saved[s.Key] is not null ? L.T("Saved. Type to replace it, or clear it to remove it.") : null };
                    if (saved[s.Key] is not null) box.Password = "••••••••";
                    box.GotFocus += (_, _) => { if (box.Password == "••••••••") box.Clear(); };
                    box.LostFocus += (_, _) =>
                    {
                        if (box.Password == "••••••••") return;
                        PluginCatalog.SetSetting(plugin, s.Key, JsonValue.Create(box.Password));
                        if (box.Password.Length > 0) box.Password = "••••••••";
                    };
                    control = box;
                    break;
                }
                default:
                {
                    var box = new TextBox { Width = 260, Text = values[s.Key] is JsonValue v && v.TryGetValue<string>(out var text) ? text : values[s.Key]?.ToJsonString() ?? "" };
                    box.LostFocus += (_, _) =>
                    {
                        if (s.Type == "number")
                        {
                            if (double.TryParse(box.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out double n) ||
                                double.TryParse(box.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out n))
                                PluginCatalog.SetSetting(plugin, s.Key, JsonValue.Create(n));
                            else if (box.Text.Length == 0) PluginCatalog.SetSetting(plugin, s.Key, null);
                        }
                        else PluginCatalog.SetSetting(plugin, s.Key, JsonValue.Create(box.Text));
                    };
                    control = box;
                    break;
                }
            }
            panel.Children.Add(new SettingRow { Header = setting.Label, Description = setting.Description, Content = control });
        }
        return panel;
    }

    // ------------------------------------------------------------------ Store

    private async Task LoadStoreAsync(bool force)
    {
        if (_storeLoading) return;
        _storeLoading = true;
        PluginStoreStatus.Text = L.T("Loading the store…");
        try
        {
            _pluginIndex = await PluginStore.IndexAsync(force);
            PluginStoreStatus.Text = L.T("Plugins are reviewed before they're listed, and each one can reach only what it shows here.");
        }
        catch (Exception ex)
        {
            Log.Warn($"Plugin store failed: {ex.Message}");
            PluginStoreStatus.Text = L.T("The store can't be reached right now.");
        }
        finally
        {
            _storeLoading = false;
        }
        RefreshPlugins();
    }

    private void RefreshStore()
    {
        PluginStoreRows.Children.Clear();
        if (_pluginIndex is null) return;
        var available = _pluginIndex.Plugins.Where(p => PluginCatalog.Find(p.Id) is null).ToList();
        if (available.Count == 0)
        {
            PluginStoreRows.Children.Add(new SettingRow { Glyph = "", Header = L.T("You have every plugin in the store") });
            return;
        }
        foreach (var entry in available)
        {
            var e = entry;
            var install = new Button { Content = L.T("Install") };
            install.Click += async (_, _) => await InstallFromStoreAsync(e, install);
            PluginStoreRows.Children.Add(new SettingRow
            {
                Glyph = PluginRules.Icon(entry.Icon).Glyph ?? "",
                Header = entry.Name,
                Description = entry.Description + "\n" + L.T("Version {0}", entry.Version) + (entry.Author is { } author ? " · " + author : ""),
                Content = install,
            });
        }
    }

    private async Task InstallFromStoreAsync(PluginIndexEntry entry, Button button)
    {
        button.IsEnabled = false;
        var (manifest, error) = await PluginStore.DownloadAsync(entry);
        button.IsEnabled = true;
        if (manifest is null)
        {
            ConfirmDialog.Show(L.T("Can't install this plugin"), error ?? "", "", this, new DialogButton("ok", "OK", DialogButtonKind.Primary));
            return;
        }
        ConfirmAndInstallPlugin(manifest);
    }

    /// <summary>Shows what the plugin will be able to do, then installs it. An update asks only about what is new.</summary>
    private void ConfirmAndInstallPlugin(PluginManifest manifest)
    {
        var installed = PluginCatalog.Find(manifest.Id);
        var permissions = PluginCatalog.PermissionText(manifest);
        if (installed is not null)
        {
            var before = PluginCatalog.PermissionText(installed);
            permissions = permissions.Where(p => !before.Contains(p)).ToList();
        }
        string can = permissions.Count == 0
            ? (installed is null ? L.T("It can't use the internet, the clipboard or notifications.") : L.T("It asks for nothing new."))
            : (installed is null ? L.T("This plugin can:") : L.T("New in this version, it can:")) + "\n• " + string.Join("\n• ", permissions);
        string message = $"{manifest.Description}\n\n{L.T("Version {0}", manifest.Version)}" +
                         (manifest.Author is { } author ? $" · {author}" : "") + "\n\n" + can;
        string title = installed is null ? L.T("Install “{0}”?", manifest.Name) : L.T("Update “{0}” to {1}?", manifest.Name, manifest.Version);
        if (ConfirmDialog.Show(title, message, "", this,
                new DialogButton("cancel", L.T("Cancel"), IsCancel: true),
                new DialogButton("install", installed is null ? L.T("Install") : L.T("Update"), DialogButtonKind.Primary)) != "install")
            return;
        try
        {
            PluginCatalog.Install(manifest);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Plugin install failed");
            ConfirmDialog.Show(L.T("Can't install this plugin"), ex.Message, "", this, new DialogButton("ok", "OK", DialogButtonKind.Primary));
        }
    }

    private void OnInstallPluginFileClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = L.T("Install a plugin"),
            Filter = "DockHub plugin (*.dockplugin;*.zip)|*.dockplugin;*.zip",
        };
        if (dialog.ShowDialog(this) != true) return;
        InstallPluginPackage(dialog.FileName);
    }

    public void InstallPluginPackage(string path)
    {
        var manifest = PluginCatalog.Inspect(path, out var error);
        if (manifest is null)
        {
            ConfirmDialog.Show(L.T("Can't install this plugin"), error ?? "", "", this, new DialogButton("ok", "OK", DialogButtonKind.Primary));
            return;
        }
        ConfirmAndInstallPlugin(manifest);
    }

    private void OnReloadPluginsClick(object sender, RoutedEventArgs e)
    {
        PluginHost.StopAll();
        PluginCatalog.Reload();
    }

    private void OnOpenPluginsFolderClick(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(PluginCatalog.UserDir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{PluginCatalog.UserDir}\"") { UseShellExecute = true });
    }

    private void OnRefreshStoreClick(object sender, RoutedEventArgs e) => _ = LoadStoreAsync(force: true);
}
