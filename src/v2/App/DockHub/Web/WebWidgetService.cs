using DockHub.Core.Diagnostics;
using DockHub.Core.Media;
using DockHub.Core.Settings;
using DockHub.Core.WebWidgets;
using Microsoft.UI.Dispatching;

namespace DockHub.Web;

/// <summary>1.x's HTML widgets: what is installed, newer versions, what they show in the notch, and packages opened in Explorer.</summary>
internal sealed class WebWidgetService
{
    private const string TypePrefix = "web.", HandedFile = "install-widget.txt";
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(400);

    private readonly AppHost _host;
    private readonly ActivityBoard _board = new();
    private readonly Dictionary<string, bool> _changed = new(StringComparer.OrdinalIgnoreCase);
    private FileSystemWatcher? _watcher;
    private DispatcherQueueTimer? _settle;

    public WebWidgetService(AppHost host)
    {
        _host = host;
        Catalog = new WebWidgetCatalog(host.Store.Paths.Root);
        Catalog.LoadAll();
        Updates = new WebWidgetUpdates(Catalog, host.Store.Paths.Data);
        Catalog.Changed += Show;
        if (host.Shared.DebugLogging) Watch();
        if (Program.Options.MeasurePath is null) _ = AnnounceUpdatesAsync();
    }

    /// <summary>As in 1.x: newer versions of the installed widgets are looked for once a day and told once each.</summary>
    private async Task AnnounceUpdatesAsync()
    {
        while (true)
        {
            await Task.Delay(TimeSpan.FromMinutes(3));
            try
            {
                foreach (var update in Catalog.Installed.Count == 0 ? [] : await Updates.CheckAsync(WebWidgetDownloader.Client))
                    _host.Ui.TryEnqueue(() => Notifier.Show(_host, Core.Language.Phrases.L("Widget update"), $"{update.Name}: {update.InstalledVersion} → {update.Version}"));
            }
            catch (Exception e)
            {
                Log.Warn("widget updates: " + e.Message);
            }
            await Task.Delay(TimeSpan.FromHours(6));
        }
    }

    public WebWidgetCatalog Catalog { get; }

    public WebWidgetUpdates Updates { get; }

    public static bool IsWeb(string? type) => type?.StartsWith(TypePrefix, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Docks and desktop take what is installed now.</summary>
    private void Show() => _host.Ui.TryEnqueue(_host.SyncWidgetPlaces);

    public void Install(WebWidgetManifest manifest)
    {
        Catalog.Install(manifest);
        Updates.MarkInstalled(manifest.Id, manifest.Version);
    }

    /// <summary>Takes the widget's cards away, then deletes it.</summary>
    public void Uninstall(WebWidgetManifest manifest)
    {
        foreach (string id in _host.Shared.Items.Where(i => string.Equals(i.Widget, manifest.WidgetId, StringComparison.OrdinalIgnoreCase)).Select(i => i.Id).ToArray())
            _host.Shared.RemoveItem(id);
        Catalog.Uninstall(manifest);
    }

    // ---------------------------------------------------------------- Notch

    /// <summary>The live activity to show, if any.</summary>
    public ActivityBoard.Live? Live => _board.Current;

    /// <summary>Starts, updates or ends an activity, or shows an alert; why it was refused, or null.</summary>
    public string? Apply(ActivityRequest request)
    {
        if (_board.Apply(request) is { } problem) return problem;
        if (_host.Shared.NotchNoAppActivities) return null;
        if (request.Action == ActivityRequest.Kind.Alert) _host.Notch?.ShowAlert(request);
        else _host.Notch?.OnLive(request);
        return null;
    }

    public void EndActivity(string id)
    {
        _board.End(id);
        _host.Notch?.OnLive(null);
    }

    // ---------------------------------------------------------------- A package opened in Explorer

    public static void HandOver(SettingsPaths paths, string package)
    {
        try
        {
            Directory.CreateDirectory(paths.Cache);
            File.WriteAllText(Path.Combine(paths.Cache, HandedFile), Path.GetFullPath(package));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Warn("install widget: " + e.Message);
        }
    }

    /// <summary>Asks about the package another start left; false when there is none.</summary>
    public bool TakeHandedPackage()
    {
        string file = Path.Combine(_host.Store.Paths.Cache, HandedFile);
        try
        {
            if (!File.Exists(file)) return false;
            string package = File.ReadAllText(file);
            File.Delete(file);
            Settings.SettingsWindow.Open(_host, "webwidgets")?.AskWidgetPackage(package);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn("install widget: " + e.Message);
            return false;
        }
    }

    // ---------------------------------------------------------------- Developer mode

    /// <summary>A widget reloads as its files change; a changed manifest.json is read again first.</summary>
    private void Watch()
    {
        try
        {
            Directory.CreateDirectory(Catalog.WidgetsDir);
            _settle = _host.Ui.CreateTimer();
            _settle.Interval = Settle;
            _settle.IsRepeating = false;
            _settle.Tick += (_, _) => ReloadChanged();
            _watcher = new FileSystemWatcher(Catalog.WidgetsDir) { IncludeSubdirectories = true, EnableRaisingEvents = false };
            _watcher.Changed += OnFile;
            _watcher.Created += OnFile;
            _watcher.Deleted += OnFile;
            _watcher.Renamed += OnFile;
            _watcher.EnableRaisingEvents = true;
            Log.Info("developer mode: HTML widgets reload when their files change");
        }
        catch (Exception e)
        {
            Log.Error("widgets folder watch", e);
        }
    }

    private void OnFile(object sender, FileSystemEventArgs e) => _host.Ui.TryEnqueue(() =>
    {
        if (_settle is null || WebWidgetCatalog.WidgetFolderOf(Catalog.WidgetsDir, e.FullPath) is not { } folder) return;
        _changed[folder] = _changed.GetValueOrDefault(folder) || Path.GetFileName(e.FullPath).Equals("manifest.json", StringComparison.OrdinalIgnoreCase);
        _settle.Stop();
        _settle.Start();
    });

    private void ReloadChanged()
    {
        foreach (string folder in _changed.Keys)
        {
            if (WebWidgetCatalog.Read(folder, out string? error) is not { } manifest)
            {
                Log.Warn($"developer mode: {folder} not reloaded: {error}");
                continue;
            }
            // A manifest read again is another one to the views: they start over with it.
            Catalog.Refresh(manifest);
        }
        _changed.Clear();
        Show();
    }

    public void Stop()
    {
        _watcher?.Dispose();
        _settle?.Stop();
    }
}
