using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DockHub.Core.Design;
using DockHub.Core.Diagnostics;
using DockHub.Core.Plugins;
using DockHub.Platform;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DockHub.Settings;

/// <summary>1.x's launcher plugins: the installed ones with their settings, the store and install from a file.</summary>
internal sealed partial class SettingsWindow
{
    private PluginIndex? _pluginIndex;
    private PluginManifest? _pluginToInstall;
    private string? _pluginOpen, _pluginRemove, _pluginNote;
    private bool _pluginStoreLoading, _pluginStoreFailed, _pluginsWatched;

    /// <summary>How many plugins the page lists, and the store has (measurement).</summary>
    public (int Installed, int Store) PluginsShown => (_host.Plugins.Catalog.All.Count, _pluginIndex?.Plugins.Count ?? 0);

    private void PluginsPage(StackPanel p)
    {
        var catalog = _host.Plugins.Catalog;
        if (!_pluginsWatched)
        {
            _pluginsWatched = true;
            catalog.Changed += OnPluginsChanged;
        }
        p.Children.Add(Header(Strings.L("Plugins")));
        p.Children.Add(_kit.Note(Strings.L("Plugins add commands to the Start menu's search. Type a command's name, or its short name and a space.")));
        if (_pluginNote is not null) p.Children.Add(_kit.Card(_kit.Paragraph(_pluginNote)));
        if (_pluginToInstall is { } asked) p.Children.Add(InstallCard(asked));

        if (catalog.All.Count == 0) p.Children.Add(_kit.Note(Strings.L("No plugins yet")));
        foreach (var plugin in catalog.All)
        {
            p.Children.Add(PluginRow(plugin));
            if (_pluginRemove == plugin.Id)
                p.Children.Add(Row(Strings.L("Remove “{0}”?", plugin.Name), Strings.L("Its settings and saved data on this PC are deleted too."), Buttons(
                    Button(Strings.L("Cancel"), () => { _pluginRemove = null; Build(); }),
                    Button(Strings.L("Remove"), () =>
                    {
                        _pluginRemove = null;
                        Try(() => catalog.Uninstall(plugin));
                    }))));
            if (_pluginOpen == plugin.Id) PluginSettings(p, plugin);
        }
        p.Children.Add(Buttons(
            Button(Strings.L("Install from file…"), () => _ = PluginFromFileAsync()),
            Button(Strings.L("Open folder"), () =>
            {
                Directory.CreateDirectory(catalog.UserDir);
                ShellLaunch.Start(catalog.UserDir);
            }),
            Button(Strings.L("Reload"), () =>
            {
                _host.Plugins.StopAll();
                catalog.Reload();
                Build();
            })));

        p.Children.Add(_kit.Heading(Strings.L("Plugin store")));
        if (_pluginIndex is null)
        {
            if (!_pluginStoreFailed && !_pluginStoreLoading) _ = LoadPluginStoreAsync(force: false);
            p.Children.Add(_kit.Note(_pluginStoreFailed ? Strings.L("The store can't be reached right now.") : Strings.L("Loading the store…")));
            if (_pluginStoreFailed) p.Children.Add(Button(Strings.L("Try again"), () => _ = LoadPluginStoreAsync(force: true)));
            return;
        }
        p.Children.Add(_kit.Note(Strings.L("Plugins are reviewed before they're listed, and each one can reach only what it shows here.")));
        var available = _pluginIndex.Plugins.Where(e => catalog.Find(e.Id) is null).ToList();
        if (available.Count == 0) p.Children.Add(_kit.Note(Strings.L("You have every plugin in the store")));
        foreach (var entry in available)
            p.Children.Add(Row(entry.Name, entry.Description + "\n" + VersionLine(entry.Version, entry.Author),
                Button(Strings.L("Install"), () => _ = PluginFromStoreAsync(entry))));
    }

    private static string VersionLine(string version, string? author) => Strings.L("Version {0}", version) + (author is { Length: > 0 } ? " · " + author : "");

    private static StackPanel Buttons(params FrameworkElement[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var button in buttons) row.Children.Add(button);
        return row;
    }

    private Border PluginRow(PluginManifest plugin)
    {
        var catalog = _host.Plugins.Catalog;
        var tools = Buttons();
        if (_pluginIndex is { } index && PluginStore.UpdateFor(index, plugin) is { } update)
            tools.Children.Add(Button(Strings.L("Update to {0}", update.Version), () => _ = PluginFromStoreAsync(update)));
        if (plugin.Settings.Count > 0)
            tools.Children.Add(Button(_pluginOpen == plugin.Id ? Strings.Done : Strings.L("Settings"), () =>
            {
                _pluginOpen = _pluginOpen == plugin.Id ? null : plugin.Id;
                Build();
            }));
        if (!plugin.BuiltIn)
            tools.Children.Add(Button(catalog.HasBuiltIn(plugin.Id) ? Strings.L("Restore shipped version") : Strings.L("Remove"), () =>
            {
                _pluginRemove = plugin.Id;
                Build();
            }));
        tools.Children.Add(Toggle(!catalog.IsDisabled(plugin.Id), on => catalog.SetEnabled(plugin.Id, on)));

        var lines = new List<string> { plugin.Description, VersionLine(plugin.Version, plugin.Author) + (plugin.BuiltIn ? " · " + Strings.L("Shipped with DockHub") : "") };
        string titles = string.Join(", ", plugin.Commands.Select(c => c.Title)), aliases = string.Join(", ", plugin.Commands.Where(c => c.Alias is not null).Select(c => c.Alias));
        lines.Add(aliases.Length > 0 ? Strings.L("Commands: {0} (type {1} and a space)", titles, aliases) : Strings.L("Commands: {0}", titles));
        if (PluginCatalog.PermissionText(plugin) is { Count: > 0 } can) lines.Add(Strings.L("Can: {0}", string.Join("; ", can)));
        return Row(plugin.Name, string.Join("\n", lines.Where(l => l.Length > 0)), tools);
    }

    /// <summary>The plugin's own settings, saved when a field is left; a secret goes to Windows' Credential Manager.</summary>
    private void PluginSettings(StackPanel p, PluginManifest plugin)
    {
        var catalog = _host.Plugins.Catalog;
        var values = catalog.Settings(plugin);
        foreach (var s in plugin.Settings)
        {
            FrameworkElement control = s.Type == "secret"
                ? SecretField(catalog.HasSecret(plugin, s.Key), text => catalog.SetSetting(plugin, s.Key, JsonValue.Create(text)))
                : ManifestField(s.Type, values[s.Key], s.Options, null, null, value => catalog.SetSetting(plugin, s.Key, value));
            var row = Row(s.Label, s.Description, control);
            row.Margin = new Thickness(24, 0, 0, 0);
            p.Children.Add(row);
        }
    }

    /// <summary>A field a manifest declares (plugins and HTML widgets): toggle, choice, number or text.</summary>
    private FrameworkElement ManifestField(string type, JsonNode? current, IReadOnlyList<string>? options, double? min, double? max, Action<JsonNode?> set)
    {
        string text = current is JsonValue v && v.TryGetValue<string>(out var s) ? s : current?.ToJsonString() ?? "";
        switch (type)
        {
            case "toggle":
                return Toggle(current?.GetValueKind() == JsonValueKind.True, on => set(JsonValue.Create(on)));
            case "choice" when options is { Count: > 0 }:
                return Choice(options.Contains(text) ? text : options[0], options.Select(o => (o, o)).ToArray(), o => set(JsonValue.Create(o)));
            case "number":
                var number = new TextBox { Width = 120, Text = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ? n.ToString(CultureInfo.CurrentCulture) : text };
                number.LostFocus += (_, _) =>
                {
                    if (number.Text.Trim().Length == 0)
                    {
                        Write(() => set(null));
                        return;
                    }
                    if (!double.TryParse(number.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value)) return;
                    value = Math.Clamp(value, min ?? double.MinValue, Math.Max(min ?? double.MinValue, max ?? double.MaxValue));
                    number.Text = value.ToString(CultureInfo.CurrentCulture);
                    Write(() => set(JsonValue.Create(value)));
                };
                return number;
            default:
                var box = new TextBox { Width = 260, Text = text };
                box.LostFocus += (_, _) =>
                {
                    if (box.Text == text) return;
                    text = box.Text;
                    Write(() => set(JsonValue.Create(box.Text)));
                };
                return box;
        }
    }

    private StackPanel SecretField(bool saved, Action<string> set)
    {
        var box = new PasswordBox { Width = 200, PlaceholderText = saved ? "••••••••" : "" };
        if (saved) ToolTipService.SetToolTip(box, Strings.L("Saved. Type to replace it."));
        box.LostFocus += (_, _) =>
        {
            if (box.Password.Length == 0) return;
            Try(() => set(box.Password), rebuild: false);
            box.Password = "";
            box.PlaceholderText = "••••••••";
        };
        var row = Buttons(box);
        if (saved) row.Children.Add(Button(Strings.L("Remove"), () => Try(() => set(""))));
        return row;
    }

    private void OnPluginsChanged()
    {
        if (_page == "plugins" && !_writing) _host.Ui.TryEnqueue(Build);
    }

    private void ClosePlugins()
    {
        if (_pluginsWatched) _host.Plugins.Catalog.Changed -= OnPluginsChanged;
    }

    /// <summary>Does it, and shows on the page why it didn't work.</summary>
    private void Try(Action action, bool rebuild = true)
    {
        _pluginNote = null;
        try { Write(action); }
        catch (Exception e)
        {
            Log.Error("plugins", e);
            _pluginNote = e.Message;
            rebuild = true;
        }
        if (rebuild) Build();
    }

    // ---------------------------------------------------------------- Installing

    private async Task LoadPluginStoreAsync(bool force)
    {
        if (_pluginStoreLoading) return;
        _pluginStoreLoading = true;
        _pluginStoreFailed = false;
        try { _pluginIndex = await PluginStore.IndexAsync(force); }
        catch (Exception e)
        {
            Log.Warn("plugin store: " + e.Message);
            _pluginStoreFailed = true;
        }
        _pluginStoreLoading = false;
        if (_page == "plugins" && Current == this) Build();
    }

    private async Task PluginFromStoreAsync(PluginIndexEntry entry)
    {
        _pluginNote = Strings.L("Downloading…");
        Build();
        var (manifest, error) = await PluginStore.DownloadAsync(entry);
        AskPlugin(manifest, error);
    }

    private async Task PluginFromFileAsync()
    {
        if (await PickFileAsync(".dockplugin", ".zip") is not { } path) return;
        var manifest = PluginCatalog.Inspect(path, out string? error);
        AskPlugin(manifest, error);
    }

    private void AskPlugin(PluginManifest? manifest, string? error)
    {
        _pluginToInstall = manifest;
        _pluginNote = manifest is null ? Strings.L("Can't install this plugin") + ": " + error : null;
        if (Current != this) return;
        if (_page == "plugins") Build();
        _scroll.ChangeView(null, 0, null);
    }

    /// <summary>What the plugin will be able to do, before it is installed. An update lists only what is new.</summary>
    private Border InstallCard(PluginManifest manifest)
    {
        var catalog = _host.Plugins.Catalog;
        var installed = catalog.Find(manifest.Id);
        var can = PluginCatalog.PermissionText(manifest);
        if (installed is not null) can = can.Except(PluginCatalog.PermissionText(installed)).ToList();
        var card = new StackPanel { Spacing = 6 };
        card.Children.Add(_kit.Text(installed is null ? Strings.L("Install “{0}”?", manifest.Name) : Strings.L("Update “{0}” to {1}?", manifest.Name, manifest.Version), strong: true));
        if (manifest.Description.Length > 0) card.Children.Add(_kit.Paragraph(manifest.Description));
        card.Children.Add(_kit.Note(VersionLine(manifest.Version, manifest.Author)));
        card.Children.Add(_kit.Paragraph(can.Count == 0
            ? installed is null ? Strings.L("It can't use the internet, the clipboard or notifications.") : Strings.L("It asks for nothing new.")
            : (installed is null ? Strings.L("This plugin can:") : Strings.L("New in this version, it can:")) + "\n• " + string.Join("\n• ", can)));
        card.Children.Add(Buttons(
            Button(installed is null ? Strings.L("Install") : Strings.L("Update"), () =>
            {
                _pluginToInstall = null;
                Try(() => catalog.Install(manifest));
            }),
            Button(Strings.L("Cancel"), () =>
            {
                _pluginToInstall = null;
                Build();
            })));
        return _kit.Card(card);
    }
}
