using System.Text.Json.Nodes;
using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;
using DockHub.Core.WebWidgets;
using DockHub.Platform;
using DockHub.UI.Design;
using DockHub.Web;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DockHub.Settings;

/// <summary>1.x's HTML widgets: the installed ones with each copy's settings, updates, the community list, and install from a file or link.</summary>
internal sealed partial class SettingsWindow
{
    private WebWidgetManifest? _widgetToInstall;
    private IReadOnlyList<WidgetIndexEntry>? _widgetIndex;
    private string? _widgetNote, _widgetRemove, _widgetOpen;
    private string _widgetLink = "";
    private bool _webWidgetsWatched;

    /// <summary>How many widgets are installed, and the community list has (measurement).</summary>
    public (int Installed, int Community) WebWidgetsShown => (_host.WebWidgets.Catalog.Installed.Count, _widgetIndex?.Count ?? 0);

    /// <summary>The settings of one widget on the dock, the bar or the desktop.</summary>
    public static void OpenWebWidget(AppHost host, string itemId)
    {
        if (Open(host) is not { } window) return;
        window._widgetOpen = itemId;
        if (window._page == "webwidgets") window.Build();
        else window.Show("webwidgets");
    }

    private void WebWidgetsPage(StackPanel p)
    {
        var service = _host.WebWidgets;
        var catalog = service.Catalog;
        if (!_webWidgetsWatched)
        {
            _webWidgetsWatched = true;
            catalog.Changed += OnWebWidgetsChanged;
            service.Updates.Changed += OnWebWidgetsChanged;
            _ = CheckWidgetsAsync();
        }
        p.Children.Add(Header(Strings.L("Web widgets")));
        p.Children.Add(_kit.Note(Strings.L("Small web pages by others, for the dock, the top bar and the desktop. Each one reaches only what it shows before it is installed.")));
        if (_widgetNote is not null) p.Children.Add(_kit.Card(_kit.Paragraph(_widgetNote)));
        if (_widgetToInstall is { } asked) p.Children.Add(WidgetInstallCard(asked));

        var updates = service.Updates.Available();
        if (catalog.Installed.Count == 0) p.Children.Add(_kit.Note(Strings.L("No web widgets yet")));
        foreach (var widget in catalog.Installed.OrderBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase).ToArray())
        {
            var tools = Buttons();
            if (updates.FirstOrDefault(u => u.Id == widget.Id) is { } update)
                tools.Children.Add(Button(Strings.L("Update to {0}", update.Version), () => _ = WidgetFromLinksAsync(new[] { update.Link })));
            tools.Children.Add(Button(Strings.L("Add to dock"), () => Change(() => Shared.AddItem(DockItemNode.NewWidget(widget.WidgetId, widget.Variants.FirstOrDefault()?.Id)))));
            tools.Children.Add(Button(Strings.L("Remove"), () =>
            {
                _widgetRemove = widget.Id;
                Build();
            }));
            var lines = new List<string> { widget.Description, VersionLine(widget.Version, widget.Author) };
            if (WidgetCan(widget) is { Count: > 0 } can) lines.Add(Strings.L("Can: {0}", string.Join("; ", can)));
            p.Children.Add(Row(widget.Name, string.Join("\n", lines.Where(l => l.Length > 0)), tools));
            if (_widgetRemove == widget.Id)
                p.Children.Add(Row(Strings.L("Remove “{0}”?", widget.Name), Strings.L("It leaves the dock, the top bar and the desktop too."), Buttons(
                    Button(Strings.L("Cancel"), () => { _widgetRemove = null; Build(); }),
                    Button(Strings.L("Remove"), () =>
                    {
                        _widgetRemove = null;
                        TryWidget(() => service.Uninstall(widget));
                    }))));
            if (widget.Settings.Count == 0) continue;
            var copies = Shared.Items.Where(i => string.Equals(i.Widget, widget.WidgetId, StringComparison.OrdinalIgnoreCase)).ToArray();
            for (int i = 0; i < copies.Length; i++)
            {
                var node = copies[i];
                string place = node.Surface == WidgetPlacement.BarSurface ? Strings.L("Top bar")
                    : DockHub.Core.Desktop.DesktopStacks.IsOnDesktop(node) ? Strings.L("Desktop") : Strings.L("Dock");
                bool open = _widgetOpen == node.Id;
                var row = Row(Strings.L("Settings") + ": " + place + (copies.Length > 1 ? $" ({i + 1})" : ""), null, Button(open ? Strings.Done : Strings.L("Edit"), () =>
                {
                    _widgetOpen = open ? null : node.Id;
                    Build();
                }));
                row.Margin = new Thickness(24, 0, 0, 0);
                p.Children.Add(row);
                if (open) WidgetSettings(p, widget, node);
            }
        }

        p.Children.Add(Row(Strings.L("Live activities in the notch"), Strings.L("Web widgets may show a timer or a progress there."),
            Toggle(!Shared.NotchNoAppActivities, on => Shared.NotchNoAppActivities = !on)));

        var link = new TextBox { Width = 300, Text = _widgetLink, PlaceholderText = "https://github.com/…" };
        link.TextChanged += (_, _) => _widgetLink = link.Text;
        p.Children.Add(Row(Strings.L("Install from a link"), Strings.L("A GitHub folder, a manifest.json or a .dockwidget file."), Buttons(link, Button(Strings.L("Install"), () =>
        {
            if (_widgetLink.Trim() is { Length: > 0 } url) _ = WidgetFromLinksAsync(new[] { url });
        }))));
        p.Children.Add(Buttons(
            Button(Strings.L("Install from file…"), () => _ = WidgetFromFileAsync()),
            Button(Strings.L("Open folder"), () =>
            {
                Directory.CreateDirectory(catalog.WidgetsDir);
                ShellLaunch.Start(catalog.WidgetsDir);
            })));

        p.Children.Add(_kit.Heading(Strings.L("Community widgets")));
        _widgetIndex ??= WebWidgetIndex.Current(_host.Store.Paths.Data);
        foreach (var entry in _widgetIndex.Where(e => catalog.Installed.All(w => w.Id != e.Id)))
            p.Children.Add(Row(entry.Name, entry.Description + (entry.Author is { Length: > 0 } author ? "\n" + author : ""),
                Button(Strings.L("Install"), () => _ = WidgetFromLinksAsync(entry.Links))));
    }

    /// <summary>One copy's settings, kept with its item as 1.x keeps them; the page gets them at once.</summary>
    private void WidgetSettings(StackPanel p, WebWidgetManifest widget, DockItemNode node)
    {
        var values = WebWidgetView.ValuesOf(node);
        foreach (var s in widget.Settings)
        {
            var current = values.ContainsKey(s.Key) ? values[s.Key] : s.Default is { } d ? JsonNode.Parse(d.GetRawText()) : null;
            var row = Row(s.Label.Length > 0 ? s.Label : s.Key, s.Description, ManifestField(s.Type, current, s.Options, s.Min, s.Max, value =>
            {
                var next = WebWidgetView.ValuesOf(node);
                if (value is null) next.Remove(s.Key);
                else next[s.Key] = value;
                node.SetSetting("values", next);
                Shared.NotifyItemsChanged();
            }));
            row.Margin = new Thickness(48, 0, 0, 0);
            p.Children.Add(row);
        }
    }

    private static List<string> WidgetCan(WebWidgetManifest widget) => WidgetCan(widget.Permissions.Network,
        widget.Permissions.NetworkFromSettings.Select(key => widget.Settings.FirstOrDefault(s => s.Key == key)?.Label is { Length: > 0 } label ? label : key),
        widget.Permissions.Notifications, widget.Permissions.Activities);

    private static List<string> WidgetCan(IReadOnlyList<string> hosts, IEnumerable<string> servers, bool notifications, bool activities)
    {
        var can = new List<string>();
        if (hosts.Count > 0) can.Add(Strings.L("Internet access to: {0}", string.Join(", ", hosts)));
        foreach (string label in servers) can.Add(Strings.L("Internet access to the address you enter in “{0}” (also plain http, for servers on your network)", label));
        if (notifications) can.Add(Strings.L("Show notifications"));
        if (activities) can.Add(Strings.L("Show live activities in the notch"));
        return can;
    }

    /// <summary>What the widget will be able to reach, before it is installed; for a new version, what it asks for beyond the old one.</summary>
    private Border WidgetInstallCard(WebWidgetManifest widget)
    {
        var service = _host.WebWidgets;
        var installed = service.Catalog.Installed.FirstOrDefault(w => w.Id == widget.Id);
        var card = new StackPanel { Spacing = 6 };
        card.Children.Add(_kit.Text(Strings.L(installed is null ? "Install “{0}”?" : "Update “{0}”?", widget.Name), strong: true));
        if (installed is null)
        {
            if (widget.Description.Length > 0) card.Children.Add(_kit.Paragraph(widget.Description));
            card.Children.Add(_kit.Note(VersionLine(widget.Version, widget.Author)));
            var can = WidgetCan(widget);
            if (can.Count == 0) can.Add(Strings.L("No internet access, no notifications"));
            card.Children.Add(_kit.Paragraph(Strings.L("This widget can use:") + "\n• " + string.Join("\n• ", can)));
        }
        else
        {
            card.Children.Add(_kit.Paragraph(Strings.L("Version {0} replaces version {1}. Settings and data of the widget stay.", widget.Version, installed.Version)));
            var change = PermissionChange.Between(installed, widget);
            if (change.Any)
                card.Children.Add(_kit.Paragraph(Strings.L("The new version also asks for:") + "\n• " + string.Join("\n• ", WidgetCan(change.Hosts, change.ServerSettings, change.Notifications, change.Activities))));
        }
        card.Children.Add(Buttons(
            Button(installed is null ? Strings.L("Install") : Strings.L("Update"), () =>
            {
                _widgetToInstall = null;
                _widgetLink = "";
                TryWidget(() => service.Install(widget));
            }),
            Button(Strings.L("Cancel"), () =>
            {
                _widgetToInstall = null;
                Build();
            })));
        return _kit.Card(card);
    }

    private void TryWidget(Action action)
    {
        _widgetNote = null;
        try { Write(action); }
        catch (Exception e)
        {
            Log.Error("web widgets", e);
            _widgetNote = e.Message;
        }
        Build();
    }

    /// <summary>A package from disk (chosen here or opened in Explorer): what it can do, before anything is installed.</summary>
    public void AskWidgetPackage(string path)
    {
        var widget = WebWidgetCatalog.Inspect(path, out _, out string? error);
        AskWidget(widget, error);
    }

    private void AskWidget(WebWidgetManifest? widget, string? error)
    {
        if (Current != this) return;
        _widgetToInstall = widget;
        _widgetNote = widget is null ? Strings.L("Can't install this widget") + ": " + error : null;
        if (_page == "webwidgets") Build();
        _scroll.ChangeView(null, 0, null);
    }

    private async Task WidgetFromFileAsync()
    {
        if (await PickFileAsync(".dockwidget", ".zip") is { } path) AskWidgetPackage(path);
    }

    private async Task WidgetFromLinksAsync(IReadOnlyList<string> links)
    {
        _widgetNote = Strings.L("Downloading…");
        Build();
        try { AskWidget(await WebWidgetDownloader.DownloadFirstAsync(links), null); }
        catch (Exception e)
        {
            Log.Warn("web widget download: " + e.Message);
            AskWidget(null, e.Message);
        }
    }

    /// <summary>The community list and newer versions, each asked for at most once a day.</summary>
    private async Task CheckWidgetsAsync()
    {
        try
        {
            if (await WebWidgetIndex.RefreshAsync(WebWidgetDownloader.Client, _host.Store.Paths.Data) is { } fresh)
            {
                _widgetIndex = fresh;
                OnWebWidgetsChanged();
            }
            await _host.WebWidgets.Updates.CheckAsync(WebWidgetDownloader.Client);
        }
        catch (Exception e)
        {
            Log.Warn("web widget list: " + e.Message);
        }
    }

    private void OnWebWidgetsChanged() => _host.Ui.TryEnqueue(() =>
    {
        if (_page == "webwidgets" && Current == this && !_writing) Build();
    });

    private void CloseWebWidgets()
    {
        if (!_webWidgetsWatched) return;
        _host.WebWidgets.Catalog.Changed -= OnWebWidgetsChanged;
        _host.WebWidgets.Updates.Changed -= OnWebWidgetsChanged;
    }
}
