using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using DockHub.Core.Diagnostics;
using DockHub.Core.Updates;
using Microsoft.UI.Dispatching;

namespace DockHub.Updates;

internal enum UpdateState { Idle, Checking, UpToDate, Available, Downloading, Installing, Failed }

/// <summary>
/// Looks for a newer DockHub on GitHub soon after a start and every six hours (1.x's "checkForUpdates" turns it off),
/// and installs one when the user asks: the installer is downloaded, compared with its published checksum and run
/// without a window. It closes DockHub, which gives the taskbar back, and starts the new version. Nothing is ever
/// installed without a click.
/// </summary>
internal sealed class UpdateService(AppHost host) : IDisposable
{
    private static readonly TimeSpan First = TimeSpan.FromSeconds(30), Then = TimeSpan.FromHours(6), InstallLimit = TimeSpan.FromMinutes(3);
    private static readonly Lazy<HttpClient> Http = new(() =>
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DockHub/2 (+https://github.com/sametgurtuna/DockHub)");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    });

    private DispatcherQueueTimer? _timer;
    private Version? _told;

    public static Version Current => typeof(UpdateService).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0)) : new Version(2, 0, 0);

    public UpdateState State { get; private set; }

    public UpdateRelease? Release { get; private set; }

    /// <summary>0 to 100 while downloading.</summary>
    public int Percent { get; private set; }

    /// <summary>Raised on the UI thread.</summary>
    public event Action? Changed;

    public void Start()
    {
        if (_timer is not null) return;
        _timer = host.Ui.CreateTimer();
        _timer.Interval = First;
        _timer.IsRepeating = true;
        _timer.Tick += async (timer, _) =>
        {
            timer.Interval = Then;
            if (host.Shared.CheckForUpdates) await CheckAsync();
        };
        _timer.Start();
    }

    private void Set(UpdateState state)
    {
        State = state;
        Changed?.Invoke();
    }

    public async Task CheckAsync()
    {
        if (State is UpdateState.Checking or UpdateState.Downloading or UpdateState.Installing) return;
        Set(UpdateState.Checking);
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            string json = await Http.Value.GetStringAsync(UpdateRelease.LatestUrl, limit.Token);
            var found = UpdateRelease.Parse(json, RuntimeInformation.OSArchitecture);
            Release = found is not null && found.NewerThan(Current) ? found : null;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            Log.Warn("update check: " + e.Message);
            Set(UpdateState.Failed);
            return;
        }
        Set(Release is null ? UpdateState.UpToDate : UpdateState.Available);
        if (Release is { } release && _told != release.Version)
        {
            _told = release.Version;
            Notifier.Show(host, Strings.UpdateFound(release.Version.ToString()), Strings.UpdateFoundHint);
        }
    }

    public async Task InstallAsync()
    {
        if (Release is not { } release || State is UpdateState.Downloading or UpdateState.Installing) return;
        Percent = 0;
        Set(UpdateState.Downloading);
        // A folder of its own with a name nobody can guess: nothing can be put in the installer's place or beside it.
        string folder = Path.Combine(Path.GetTempPath(), "DockHub-update-" + Guid.NewGuid().ToString("N"));
        string file = Path.Combine(folder, release.InstallerName);
        try
        {
            Directory.CreateDirectory(folder);
            var progress = new Progress<int>(p =>
            {
                Percent = p;
                if (State == UpdateState.Downloading) Changed?.Invoke();
            });
            await using (var to = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await Task.Run(() => DownloadAsync(release, to, progress));
            // Held open against writing from before it is checked until it has started: what was checked is what runs.
            await using var hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            string sum = Convert.ToHexString(await SHA256.HashDataAsync(hold)).ToLowerInvariant();
            if (sum != release.Sha256) throw new InvalidDataException("the installer doesn't match its published checksum");
            Log.Info($"update: starting the installer of {release.Version}");
            string log = Path.Combine(Path.GetTempPath(), "DockHub-update.log");
            Process.Start(new ProcessStartInfo(file, $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /NOCANCEL /LOG=\"{log}\"") { UseShellExecute = true })?.Dispose();
            Set(UpdateState.Installing);
            // Normally the installer closes DockHub within seconds.
            await Task.Delay(InstallLimit);
            if (State == UpdateState.Installing) Set(UpdateState.Failed);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log.Error("update", e);
            Set(UpdateState.Failed);
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        }
    }

    private static async Task DownloadAsync(UpdateRelease release, FileStream to, IProgress<int> progress)
    {
        using var response = await Http.Value.GetAsync(release.InstallerUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        long total = response.Content.Headers.ContentLength ?? release.Size, read = 0;
        await using var from = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        var buffer = new byte[128 * 1024];
        int last = 0;
        for (int n; (n = await from.ReadAsync(buffer).ConfigureAwait(false)) > 0;)
        {
            await to.WriteAsync(buffer.AsMemory(0, n)).ConfigureAwait(false);
            read += n;
            int percent = total > 0 ? (int)Math.Min(100, read * 100 / total) : 0;
            if (percent != last) progress.Report(last = percent);
        }
        await to.FlushAsync().ConfigureAwait(false);
    }

    public void Dispose() => _timer?.Stop();
}
