using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;
using CustomDock.Core;

namespace CustomDock.Services;

/// <summary>
/// A DockHub version with its prerelease label, ordered like semantic versions: 1.1.0-beta.2 &lt; 1.1.0-beta.10 &lt;
/// 1.1.0 &lt; 1.1.1. Build metadata after '+' is ignored.
/// </summary>
public sealed record ReleaseVersion(Version Number, string Label) : IComparable<ReleaseVersion>
{
    public bool IsPrerelease => Label.Length > 0;

    public static ReleaseVersion? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string core = text.Trim().TrimStart('v', 'V').Split('+')[0];
        int dash = core.IndexOf('-');
        string number = dash < 0 ? core : core[..dash];
        string label = dash < 0 ? "" : core[(dash + 1)..];
        if (!System.Version.TryParse(number, out var version)) return null;
        return new ReleaseVersion(new Version(version.Major, version.Minor, Math.Max(version.Build, 0)), label);
    }

    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null) return 1;
        int byNumber = Number.CompareTo(other.Number);
        if (byNumber != 0) return byNumber;
        if (IsPrerelease != other.IsPrerelease) return IsPrerelease ? -1 : 1;
        string[] a = Label.Split('.'), b = other.Label.Split('.');
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            bool aNum = int.TryParse(a[i], out int an), bNum = int.TryParse(b[i], out int bn);
            int c = aNum && bNum ? an.CompareTo(bn)
                : aNum != bNum ? (aNum ? -1 : 1)
                : string.CompareOrdinal(a[i], b[i]);
            if (c != 0) return c;
        }
        return a.Length.CompareTo(b.Length);
    }

    public static bool operator >(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) > 0;
    public static bool operator <(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) < 0;

    public override string ToString() => IsPrerelease ? $"{Number.ToString(3)}-{Label}" : Number.ToString(3);
}

/// <summary>A published DockHub release.</summary>
public sealed record ReleaseInfo(ReleaseVersion Version, string Tag, string Name, string Notes, string PageUrl, string? InstallerUrl, long InstallerSize, string? ChecksumsUrl, string? InstallerSha256 = null)
{
    /// <summary>The installer's file name ("DockHub-Setup-1.0.0-arm64.exe").</summary>
    public string InstallerFileName => InstallerUrl is { } url ? Path.GetFileName(new Uri(url).LocalPath) : $"DockHub-Setup-{Version}.exe";
}

/// <summary>Which installer of a release fits this PC.</summary>
public static class InstallerAsset
{
    /// <summary>The installer suffix for a processor ("-x64.exe", "-arm64.exe"); null where DockHub has none.</summary>
    public static string? SuffixFor(System.Runtime.InteropServices.Architecture architecture) => architecture switch
    {
        System.Runtime.InteropServices.Architecture.X64 => "-x64.exe",
        System.Runtime.InteropServices.Architecture.Arm64 => "-arm64.exe",
        _ => null,
    };

    /// <summary>
    /// The installer for <paramref name="architecture"/> among a release's files. An ARM64 PC takes the x64 installer
    /// when the release has no ARM64 one (Windows 11 on ARM runs it emulated), so releases from before 1.0 still update.
    /// </summary>
    public static T? Pick<T>(IEnumerable<T> assets, Func<T, string> name, System.Runtime.InteropServices.Architecture architecture) where T : class
    {
        var list = assets.ToList();
        T? Find(string? suffix) => suffix is null ? null : list.FirstOrDefault(a => name(a).EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        return Find(SuffixFor(architecture))
               ?? (architecture == System.Runtime.InteropServices.Architecture.Arm64 ? Find(SuffixFor(System.Runtime.InteropServices.Architecture.X64)) : null);
    }
}

/// <summary>Where an update stands: offered, downloading, handed to the installer, or failed.</summary>
public enum UpdatePhase { None, Available, Downloading, Installing, Failed }

/// <summary>
/// Checks GitHub Releases at startup and once a day (when enabled) and can download and run the installer with no
/// window at all. The installer closes DockHub with --exit (the taskbar comes back), replaces the files and starts the
/// new version.
/// </summary>
public sealed class UpdateService
{
    /// <summary>Installer switches: no wizard, no progress window, no message boxes, no restart, and a log in %TEMP%.</summary>
    public static string InstallerArguments(string logPath) => $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /NOCANCEL /LOG=\"{logPath}\"";

    /// <summary>The installer's log of the last update.</summary>
    public static string InstallerLogPath => Path.Combine(Path.GetTempPath(), "DockHub-update.log");

    // An installer that is still running this long after it started has failed (or waits on a declined UAC prompt).
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(3);

    private const string LatestReleaseUrl = "https://api.github.com/repos/sametgurtuna/DockHub/releases/latest";
    // The latest endpoint never returns a prerelease, so the beta channel reads the newest releases instead.
    private const string RecentReleasesUrl = "https://api.github.com/repos/sametgurtuna/DockHub/releases?per_page=20";
    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(15);
    // Hourly: GitHub allows 60 anonymous requests an hour per address, so one is well within it.
    internal static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);
    // After sleep the network needs a moment before the check can reach GitHub.
    private static readonly TimeSpan ResumeCheckDelay = TimeSpan.FromSeconds(30);

    private static readonly HttpClient Http = CreateClient();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private UpdateState _state;

    public UpdateService()
    {
        _state = JsonStore.LoadData<UpdateState>("update-state");
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = CheckInterval;
            await CheckAsync(userInitiated: false).ConfigureAwait(true);
        };
    }

    public static Version CurrentVersion => typeof(UpdateService).Assembly.GetName().Version is { } v
        ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0)) : new Version(0, 0, 0);

    /// <summary>
    /// This build carries a prerelease label (1.1.0-beta.1). Its assembly version is the bare number (1.1.0), so the
    /// label is read from the informational version.
    /// </summary>
    public static bool IsPrereleaseBuild => IsPrereleaseLabel(InformationalVersion);

    /// <summary>This build's full version, with its prerelease label (1.1.0-beta.7).</summary>
    public static ReleaseVersion CurrentRelease => ReleaseVersion.TryParse(InformationalVersion) is { } v && v.Number == CurrentVersion
        ? v : new ReleaseVersion(CurrentVersion, "");

    private static string? InformationalVersion =>
        (Attribute.GetCustomAttribute(typeof(UpdateService).Assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute))
            as System.Reflection.AssemblyInformationalVersionAttribute)?.InformationalVersion;

    /// <summary>"1.1.0-beta.1" or "1.1.0-beta.1+abc123" is a prerelease; "1.1.0" or "1.1.0+abc123" is not.</summary>
    public static bool IsPrereleaseLabel(string? informationalVersion)
        => informationalVersion is not null && informationalVersion.Split('+')[0].Contains('-');

    /// <summary>
    /// Whether a release should be offered: only a newer one, never a downgrade. A beta moves to the next beta or to
    /// the final release of its number (1.1.0-beta.6 to 1.1.0-beta.7 or 1.1.0). Prereleases are only offered on the
    /// beta channel; turning it off waits for the next stable release.
    /// </summary>
    public static bool IsNewer(ReleaseVersion release, ReleaseVersion current, bool betaChannel)
        => (betaChannel || !release.IsPrerelease) && release > current;

    /// <summary>DockHub 2.0 and later need Windows 11 (build 22000): Windows 10 stays on 1.x and its fixes.</summary>
    public static bool RunsOn(ReleaseVersion release, int windowsBuild) => release.Number.Major < 2 || windowsBuild >= 22000;

    /// <summary>The release to offer among the newest ones: the highest that is not a draft (and not a prerelease off the beta channel).</summary>
    internal static T? PickNewest<T>(IEnumerable<T> releases, Func<T, ReleaseVersion?> version, Func<T, bool> draft, Func<T, bool> prerelease, bool betaChannel) where T : class
        => releases
            .Where(r => !draft(r) && (betaChannel || !prerelease(r)) && version(r) is not null)
            .OrderByDescending(r => version(r)!)
            .FirstOrDefault();

    /// <summary>Newer release found by the last check (null when up to date or not checked yet).</summary>
    public ReleaseInfo? Available { get; private set; }

    public DateTime? LastChecked => _state.LastCheck;

    /// <summary>A newer release was found that the user hasn't skipped (or asked for it).</summary>
    public event Action<ReleaseInfo>? UpdateAvailable;

    /// <summary><see cref="Phase"/> or <see cref="Progress"/> changed.</summary>
    public event Action? Changed;

    public UpdatePhase Phase { get; private set; }

    /// <summary>Download progress, 0 to 1, while <see cref="Phase"/> is Downloading.</summary>
    public double Progress { get; private set; }

    /// <summary>The release the dock's Update button offers: the one found, unless the user skipped it.</summary>
    public ReleaseInfo? Offered => Phase == UpdatePhase.None ? null : Available;

    public string? LastError { get; private set; }

    private void SetPhase(UpdatePhase phase, double progress = 0)
    {
        Phase = phase;
        Progress = progress;
        Changed?.Invoke();
    }

    /// <summary>
    /// Every start checks soon (so the update card can greet the user), then every hour, and again after the PC wakes
    /// when the last check is older than that. The first check waits a few seconds for the desktop and the network.
    /// </summary>
    public void Start()
    {
        if (!AppServices.Config.CheckForUpdates) return;
        _timer.Interval = FirstCheckDelay;
        _timer.Start();
        if (!_watchingPower)
        {
            _watchingPower = true;
            Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }
    }

    public void Stop()
    {
        _timer.Stop();
        if (_watchingPower)
        {
            _watchingPower = false;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        }
    }

    private bool _watchingPower;

    /// <summary>A check is due when none has run yet or the last one is at least <paramref name="interval"/> old.</summary>
    public static bool IsCheckDue(DateTime? lastCheck, DateTime now, TimeSpan interval)
        => lastCheck is not { } last || now - last >= interval || last > now;

    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode != Microsoft.Win32.PowerModes.Resume) return;
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (!_timer.IsEnabled || !IsCheckDue(_state.LastCheck, DateTime.Now, CheckInterval)) return;
            // Restarting the timer with the short delay replaces the hourly tick that slept through.
            _timer.Stop();
            _timer.Interval = ResumeCheckDelay;
            _timer.Start();
        });
    }

    /// <summary>Asks GitHub for the latest release. Returns it when it's newer than this version.</summary>
    public async Task<ReleaseInfo?> CheckAsync(bool userInitiated)
    {
        try
        {
            bool beta = AppServices.Config.IncludePrereleases;
            int build = Environment.OSVersion.Version.Build;
            // On Windows 10 the latest release may be one it can't run, so the newest that it can is looked for.
            GitHubRelease? release = beta || build < 22000
                ? PickNewest(await Http.GetFromJsonAsync<List<GitHubRelease>>(RecentReleasesUrl).ConfigureAwait(true) ?? new(),
                    r => ReleaseVersion.TryParse(r.TagName) is { } v && RunsOn(v, build) ? v : null, r => r.Draft, r => r.Prerelease, beta)
                : await Http.GetFromJsonAsync<GitHubRelease>(LatestReleaseUrl).ConfigureAwait(true);
            _state.LastCheck = DateTime.Now;
            JsonStore.SaveData("update-state", _state);
            if (release is null || release.Draft || (release.Prerelease && !beta)) return null;

            var info = ToInfo(release);
            if (info is null || !IsNewer(info.Version, CurrentRelease, beta))
            {
                Available = null;
                if (Phase is UpdatePhase.Available or UpdatePhase.Failed) SetPhase(UpdatePhase.None);
                return null;
            }

            bool busy = Phase is UpdatePhase.Downloading or UpdatePhase.Installing;
            if (busy && Available?.Tag == info.Tag) return info;
            Available = info;
            if (userInitiated || _state.SkippedVersion != info.Tag)
            {
                if (!busy) SetPhase(UpdatePhase.Available);
                UpdateAvailable?.Invoke(info);
            }
            return info;
        }
        catch (Exception ex)
        {
            // Offline or rate-limited: try again at the next interval.
            Log.Warn($"Update check failed: {ex.Message}");
            if (userInitiated) throw;
            return null;
        }
    }

    public void Skip(ReleaseInfo release)
    {
        _state.SkippedVersion = release.Tag;
        JsonStore.SaveData("update-state", _state);
        if (Phase is UpdatePhase.Available or UpdatePhase.Failed) SetPhase(UpdatePhase.None);
    }

    /// <summary>
    /// Downloads and installs <see cref="Available"/> in the background: the dock's Update button, the update card and
    /// settings all go through here, and all show the same progress. DockHub is closed by the installer and comes back
    /// as the new version.
    /// </summary>
    public async Task InstallAsync()
    {
        if (Available is not { } release || Phase is UpdatePhase.Downloading or UpdatePhase.Installing) return;
        LastError = null;
        SetPhase(UpdatePhase.Downloading);
        var progress = new Progress<double>(p =>
        {
            if (Phase != UpdatePhase.Downloading) return;
            Progress = Math.Clamp(p, 0, 1);
            Changed?.Invoke();
        });
        try
        {
            _state.PendingVersion = release.Tag;
            JsonStore.SaveData("update-state", _state);
            await DownloadAndInstallAsync(release, progress).ConfigureAwait(true);
            SetPhase(UpdatePhase.Installing);

            // Normally the installer closes DockHub within seconds. Still here: the install didn't go through.
            var watchdog = new DispatcherTimer(DispatcherPriority.Background) { Interval = InstallTimeout };
            watchdog.Tick += (_, _) =>
            {
                watchdog.Stop();
                if (Phase != UpdatePhase.Installing) return;
                Fail(L.T("The installer didn't finish. Try again, or download it from the release page."));
            };
            watchdog.Start();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Update failed");
            Fail(ex.Message);
        }
    }

    private void Fail(string message)
    {
        LastError = message;
        _state.PendingVersion = null;
        JsonStore.SaveData("update-state", _state);
        SetPhase(UpdatePhase.Failed);
        AppServices.Notifications.Show(L.T("Update failed"), message, "update",
            new ToastAction(L.T("Details"), NotificationService.ActionOpenUpdate));
    }

    /// <summary>
    /// After a start: whether an update DockHub began last time ended on an older version (the install didn't go
    /// through). Clears the record either way.
    /// </summary>
    public bool TakeUnfinishedInstall()
    {
        if (_state.PendingVersion is not { } pending) return false;
        _state.PendingVersion = null;
        JsonStore.SaveData("update-state", _state);
        return InstallFailed(ReleaseVersion.TryParse(pending), CurrentRelease);
    }

    /// <summary>An install of <paramref name="pending"/> failed when this run is still older than it.</summary>
    public static bool InstallFailed(ReleaseVersion? pending, ReleaseVersion current) => pending is not null && current < pending;

    /// <summary>Downloads the installer (verifying its checksum when published) and runs it silently.</summary>
    public async Task DownloadAndInstallAsync(ReleaseInfo release, IProgress<double>? progress, CancellationToken cancellation = default)
    {
        if (release.InstallerUrl is null) throw new InvalidOperationException("This release has no installer.");
        string target = Path.Combine(Path.GetTempPath(), release.InstallerFileName);

        using (var response = await Http.GetAsync(release.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(true))
        {
            response.EnsureSuccessStatusCode();
            long total = response.Content.Headers.ContentLength ?? release.InstallerSize;
            await using var source = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(true);
            await using var file = File.Create(target);
            var buffer = new byte[81920];
            long read = 0;
            int count;
            while ((count = await source.ReadAsync(buffer, cancellation).ConfigureAwait(true)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, count), cancellation).ConfigureAwait(true);
                read += count;
                if (total > 0) progress?.Report((double)read / total);
            }
        }

        // GitHub publishes a sha256 digest per asset; older releases may ship SHA256SUMS.txt instead.
        string expected = release.InstallerSha256 ?? "";
        if (expected.Length == 0 && release.ChecksumsUrl is not null)
        {
            string sums = await Http.GetStringAsync(release.ChecksumsUrl, cancellation).ConfigureAwait(true);
            expected = sums.Split('\n')
                .Select(line => line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .FirstOrDefault(parts => parts.Length == 2 && parts[1].Equals(Path.GetFileName(new Uri(release.InstallerUrl).LocalPath), StringComparison.OrdinalIgnoreCase))
                ?[0] ?? "";
        }
        if (expected.Length > 0)
        {
            string actual;
            await using (var stream = File.OpenRead(target))
                actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellation).ConfigureAwait(true)).ToLowerInvariant();
            if (!expected.Equals(actual, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(target);
                throw new InvalidOperationException("The downloaded installer doesn't match its published checksum.");
            }
        }

        Log.Info($"Starting installer for {release.Version}");
        Process.Start(new ProcessStartInfo(target, InstallerArguments(InstallerLogPath)) { UseShellExecute = true });
    }

    private static ReleaseInfo? ToInfo(GitHubRelease release)
    {
        if (ReleaseVersion.TryParse(release.TagName) is not { } version) return null;
        // The Windows the PC runs, not this process: an x64 DockHub on an ARM64 PC moves to the ARM64 build.
        var installer = InstallerAsset.Pick(release.Assets, a => a.Name, System.Runtime.InteropServices.RuntimeInformation.OSArchitecture);
        var sums = release.Assets.FirstOrDefault(a => a.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));
        return new ReleaseInfo(version, release.TagName, release.Name ?? release.TagName, release.Body ?? "", release.HtmlUrl,
            installer?.BrowserDownloadUrl, installer?.Size ?? 0, sums?.BrowserDownloadUrl,
            installer?.Digest is { } digest && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..] : null);
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"DockHub/{CurrentVersion} (+https://github.com/sametgurtuna/DockHub)");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private sealed class UpdateState
    {
        public DateTime? LastCheck { get; set; }
        public string? SkippedVersion { get; set; }
        /// <summary>The release an update was started for; cleared at the next start.</summary>
        public string? PendingVersion { get; set; }
    }

    private sealed class GitHubRelease
    {
        [JsonPropertyName("tag_name")] public string TagName { get; set; } = "";
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("body")] public string? Body { get; set; }
        [JsonPropertyName("html_url")] public string HtmlUrl { get; set; } = "";
        [JsonPropertyName("draft")] public bool Draft { get; set; }
        [JsonPropertyName("prerelease")] public bool Prerelease { get; set; }
        [JsonPropertyName("assets")] public List<GitHubAsset> Assets { get; set; } = new();
    }

    private sealed class GitHubAsset
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("browser_download_url")] public string BrowserDownloadUrl { get; set; } = "";
        [JsonPropertyName("size")] public long Size { get; set; }
        [JsonPropertyName("digest")] public string? Digest { get; set; }
    }
}
