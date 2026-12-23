using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;
using Microsoft.UI.Dispatching;

namespace DockHub;

/// <summary>
/// 1.x's settings sync, with the same file: a folder the user's own cloud app keeps the same on their PCs (OneDrive, a
/// share). DockHub writes the shared settings there two seconds after a change and takes the file when another PC wrote
/// a newer one; the last writer wins. No server, and nothing is written or watched while it is off. Secrets and what
/// belongs to one PC (displays, the tray, the language) never go (<see cref="SyncMerge"/>).
/// </summary>
internal sealed class SettingsSync
{
    private readonly AppHost _host;
    private readonly DispatcherQueueTimer _write, _read;
    private FileSystemWatcher? _watcher;
    private string? _folder;
    private string _last = "";
    private bool _taking;

    public SettingsSync(AppHost host)
    {
        _host = host;
        _write = Timer(TimeSpan.FromSeconds(2), Write);
        _read = Timer(TimeSpan.FromSeconds(1.5), Read);
    }

    private DispatcherQueueTimer Timer(TimeSpan delay, Action act)
    {
        var timer = _host.Ui.CreateTimer();
        timer.Interval = delay;
        timer.IsRepeating = false;
        timer.Tick += (_, _) => act();
        return timer;
    }

    private SharedConfig Shared => _host.Shared;

    /// <summary>What happened last, for the settings page.</summary>
    public string? Status { get; private set; }

    public event Action? StatusChanged;

    /// <summary>Follows the folder in the settings: starts, moves or stops.</summary>
    public void Sync()
    {
        if (Shared.SyncFolder == _folder && _folder is not null) return;
        Stop();
        if (Shared.SyncFolder is not { } folder) return;
        if (!Directory.Exists(folder))
        {
            Say(Strings.L("The sync folder {0} doesn't exist.", folder));
            return;
        }
        Shared.SyncDeviceId ??= Guid.NewGuid().ToString("N");
        _folder = folder;
        try
        {
            _watcher = new FileSystemWatcher(folder, SyncFile.FileName) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
            _watcher.Changed += OnFile;
            _watcher.Created += OnFile;
            _watcher.Renamed += OnFile;
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Log.Warn("sync folder isn't watched: " + e.Message);
        }
        Shared.Changed += OnChanged;
        Log.Info("settings sync started");
        // Another PC's newer settings first; then this PC's, if they differ.
        Read();
        Write();
    }

    public void Stop()
    {
        // A change still waiting goes out first.
        if (_write.IsRunning) Write();
        _write.Stop();
        _read.Stop();
        Shared.Changed -= OnChanged;
        _watcher?.Dispose();
        _watcher = null;
        _folder = null;
        _last = "";
        Status = null;
    }

    private void OnChanged(string name)
    {
        if (_taking || SyncMerge.LocalOnly.Contains(name)) return;
        _write.Stop();
        _write.Start();
    }

    private void OnFile(object sender, FileSystemEventArgs e) => _host.Ui.TryEnqueue(() =>
    {
        if (_folder is null) return;
        _read.Stop();
        _read.Start();
    });

    private string FilePath => Path.Combine(_folder!, SyncFile.FileName);

    private void Write()
    {
        _write.Stop();
        if (_folder is null || Shared.SyncDeviceId is not { } device) return;
        var shared = SyncMerge.Extract(Shared.Root);
        string text = shared.ToJsonString();
        if (text == _last) return;
        var file = new SyncFile(device, Environment.MachineName, DateTime.UtcNow, shared);
        try
        {
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, file.ToJson());
            File.Move(temp, FilePath, overwrite: true);
            _last = text;
            Shared.SyncAppliedAt = file.UpdatedAt;
            Say(Strings.L("Shared this PC's settings at {0}.", DateTime.Now.ToString("t")));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The cloud app may be busy with the file; the next change tries again.
            Say(Strings.L("The sync folder can't be written: {0}", e.Message));
        }
    }

    private void Read()
    {
        if (_folder is null || Shared.SyncDeviceId is not { } device) return;
        string text;
        try
        {
            if (!File.Exists(FilePath)) return;
            text = File.ReadAllText(FilePath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Still being written; the watcher calls again.
            return;
        }
        if (SyncFile.Parse(text) is not { } file)
        {
            Say(Strings.L("The shared settings file is damaged or from a newer DockHub; it was left as it is."));
            return;
        }
        string theirs = file.Settings.ToJsonString();
        if (theirs == SyncMerge.Extract(Shared.Root).ToJsonString())
        {
            _last = theirs;
            return;
        }
        if (!file.IsNewFor(device, Shared.SyncAppliedAt)) return;
        string from = file.DeviceName.Length == 0 ? Strings.L("another PC") : file.DeviceName;
        try
        {
            _host.Store.CopyBefore("sync");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn("copy before sync: " + e.Message);
        }
        _taking = true;
        try
        {
            var merged = SyncMerge.Merge(Shared.Root, file.Settings);
            // Only what the other PC sent; a setting it doesn't have stays as it is here.
            Shared.Lay(file.Settings.Select(p => p.Key).Where(n => !SyncMerge.LocalOnly.Contains(n))
                .Select(n => new KeyValuePair<string, System.Text.Json.Nodes.JsonNode?>(n, merged[n])));
            Shared.SyncAppliedAt = file.UpdatedAt;
        }
        finally
        {
            _taking = false;
        }
        _last = SyncMerge.Extract(Shared.Root).ToJsonString();
        Say(Strings.L("Took the settings of {0} from {1}.", from, file.UpdatedAt.ToLocalTime().ToString("g")));
    }

    private void Say(string status)
    {
        Status = status;
        Log.Info("sync: " + (_folder is null ? "off" : "status changed"));
        StatusChanged?.Invoke();
    }
}
