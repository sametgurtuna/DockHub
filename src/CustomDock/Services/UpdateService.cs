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

/// <summary>
/// Checks GitHub Releases once a day (when enabled) and can download and run the installer silently.
/// The installer closes DockHub with --exit (the taskbar comes back) and starts the new version.
/// </summary>
public sealed class UpdateService
{
    private const string LatestReleaseUrl = "https://api.github.com/repos/sametgurtuna/DockHub/releases/latest";
    // The latest endpoint never returns a prerelease, so the beta channel reads the newest releases instead.
    private const string RecentReleasesUrl = "https://api.github.com/repos/sametgurtuna/DockHub/releases?per_page=20";
    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromDays(1);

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

    /// <summary>The release to offer among the newest ones: the highest that is not a draft (and not a prerelease off the beta channel).</summary>
    internal static T? PickNewest<T>(IEnumerable<T> releases, Func<T, ReleaseVersion?> version, Func<T, bool> draft, Func<T, bool> prerelease, bool betaChannel) where T : class
        => releases
            .Where(r => !draft(r) && (betaChannel || !prerelease(r)) && version(r) is not null)
            .OrderByDescending(r => version(r)!)
            .FirstOrDefault();

    /// <summary>Newer release found by the last check (null when up to date or not checked yet).</summary>
    public ReleaseInfo? Available { get; private set; }

    public DateTime? LastChecked => _state.LastCheck;

    public event Action<ReleaseInfo>? UpdateAvailable;

    public void Start()
    {
        if (!AppServices.Config.CheckForUpdates) return;
        var due = _state.LastCheck is { } last ? last + CheckInterval - DateTime.Now : TimeSpan.Zero;
        _timer.Interval = due < FirstCheckDelay ? FirstCheckDelay : due;
        _timer.Start();
    }

    public void Stop() => _timer.Stop();

    /// <summary>Asks GitHub for the latest release. Returns it when it's newer than this version.</summary>
    public async Task<ReleaseInfo?> CheckAsync(bool userInitiated)
    {
        try
        {
            bool beta = AppServices.Config.IncludePrereleases;
            GitHubRelease? release = beta
                ? PickNewest(await Http.GetFromJsonAsync<List<GitHubRelease>>(RecentReleasesUrl).ConfigureAwait(true) ?? new(),
                    r => ReleaseVersion.TryParse(r.TagName), r => r.Draft, r => r.Prerelease, betaChannel: true)
                : await Http.GetFromJsonAsync<GitHubRelease>(LatestReleaseUrl).ConfigureAwait(true);
            _state.LastCheck = DateTime.Now;
            JsonStore.SaveData("update-state", _state);
            if (release is null || release.Draft || (release.Prerelease && !beta)) return null;

            var info = ToInfo(release);
            if (info is null || !IsNewer(info.Version, CurrentRelease, beta))
            {
                Available = null;
                return null;
            }

            Available = info;
            if (userInitiated || _state.SkippedVersion != info.Tag)
                UpdateAvailable?.Invoke(info);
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
    }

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
        Process.Start(new ProcessStartInfo(target, "/SILENT /SP- /NOCANCEL") { UseShellExecute = true });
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
