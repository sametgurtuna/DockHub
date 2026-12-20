using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Protocol;
using DockHub.Core.Settings;

namespace DockHub.Widgets.BuiltIn;

/// <summary>
/// 1.x's "stack" (folder, empty for Downloads; sort "date" or "name"): the newest files of a folder, opened with a
/// click, like a Mac's stack.
/// </summary>
public sealed class StackWidget : Widget
{
    private List<FileSystemInfo> _files = [];
    private FileSystemWatcher? _watcher;
    private volatile bool _changed;

    public static string Downloads => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    private string Folder => Context.Settings.GetString("folder") is { Length: > 0 } f ? Environment.ExpandEnvironmentVariables(f) : Downloads;

    private bool ByName => Context.Settings.GetString("sort") == "name";

    public override void Start()
    {
        Watch();
        Read();
        // The watcher only marks a change: the list is read again on the widget thread, at most every two seconds.
        Context.Every(TimeSpan.FromSeconds(2), () => { if (_changed) { _changed = false; Read(); } });
    }

    public override void Stop() => _watcher?.Dispose();

    private void Watch()
    {
        _watcher?.Dispose();
        _watcher = null;
        if (!Directory.Exists(Folder)) return;
        try
        {
            _watcher = new FileSystemWatcher(Folder) { IncludeSubdirectories = false };
            FileSystemEventHandler mark = (_, _) => _changed = true;
            _watcher.Created += mark;
            _watcher.Deleted += mark;
            _watcher.Changed += mark;
            _watcher.Renamed += (_, _) => _changed = true;
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Context.Log("stack watch: " + e.Message);
        }
    }

    /// <summary>The files to show: no hidden or system ones, nor half-finished downloads; newest or by name.</summary>
    public static List<FileSystemInfo> List(string folder, bool byName, int max = 40)
    {
        try
        {
            var all = new DirectoryInfo(folder).EnumerateFileSystemInfos()
                .Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                .Where(f => f.Extension is not (".crdownload" or ".part" or ".partial" or ".tmp" or ".download"));
            return [.. (byName ? all.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase) : all.OrderByDescending(f => f.LastWriteTime)).Take(max)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return [];
        }
    }

    private void Read()
    {
        _files = List(Folder, ByName);
        Render();
    }

    public override void OnAction(string action)
    {
        if (action == "folder") Open(Folder);
        else if (action is "sort:date" or "sort:name")
        {
            Context.Settings["sort"] = action[5..];
            Context.SaveSettings();
            Read();
        }
        else if (action.StartsWith("open:", StringComparison.Ordinal) && int.TryParse(action[5..], CultureInfo.InvariantCulture, out int i) && i >= 0 && i < _files.Count)
            Open(_files[i].FullName);
    }

    public override void OnInput(string action, string text)
    {
        string folder = Environment.ExpandEnvironmentVariables(text.Trim().Trim('"'));
        if (action != "set" || folder.Length == 0 || !Directory.Exists(folder)) return;
        Context.Settings["folder"] = folder;
        Context.SaveSettings();
        Watch();
        Read();
    }

    private void Open(string path)
    {
        // Only what is really in the folder: a file or a folder, opened as Explorer would.
        if (!File.Exists(path) && !Directory.Exists(path)) return;
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Context.Log("stack open: " + e.Message); }
    }

    private static int Glyph(FileSystemInfo f) => f is DirectoryInfo ? 0xE8B7 : f.Extension.ToLowerInvariant() switch
    {
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".heic" or ".bmp" => 0xEB9F,
        ".mp3" or ".wav" or ".flac" or ".m4a" or ".ogg" => 0xE8D6,
        ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" => 0xE714,
        ".zip" or ".7z" or ".rar" or ".tar" or ".gz" => 0xF012,
        ".exe" or ".msi" or ".msix" => 0xECAA,
        ".pdf" => 0xEA90,
        _ => 0xE8A5,
    };

    private string Age(DateTime at)
    {
        var age = DateTime.Now - at;
        return age.TotalHours < 1 ? T($"{Math.Max(1, (int)age.TotalMinutes)} min ago", $"{Math.Max(1, (int)age.TotalMinutes)} dk önce")
            : age.TotalDays < 1 ? T($"{(int)age.TotalHours} h ago", $"{(int)age.TotalHours} sa önce")
            : at.ToString("d MMM", CultureInfo.CurrentCulture);
    }

    private void Render()
    {
        string name = Path.GetFileName(Folder.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : Folder;
        var first = _files.FirstOrDefault();
        JsonObject view;
        double width;
        if (Context.Variant == "details" && !Context.Globals.Compact)
        {
            view = View.Button(View.OpenPanel, View.Row(8, View.Glyph(0xE896, 16, "accent"), View.Column(0,
                View.Text(first is null ? Ui.Short(name, 18) : Ui.Short(first.Name, 22), "body"),
                View.Text(first is null ? T("Empty", "Boş") : Age(first.LastWriteTime), "caption", "dim"))));
            width = 180;
        }
        else
        {
            view = View.Button(View.OpenPanel, View.Column(0, View.Glyph(_files.Count > 0 ? 0xE8B7 : 0xE8D5, 18, "accent"),
                Context.Globals.Compact ? null : View.Text(_files.Count.ToString(CultureInfo.InvariantCulture), "caption", "dim")));
            width = 48;
        }
        var rows = _files.Take(12).Select((f, i) => View.Button("open:" + i, View.Row(8, View.Glyph(Glyph(f), 14, "dim"), View.Text(Ui.Short(f.Name, 34), "body"), View.Text(Age(f.LastWriteTime), "caption", "dim"))));
        var panel = Ui.Panel(6, new JsonObject?[] { Ui.Header(name, Directory.Exists(Folder) ? T($"{_files.Count} items", $"{_files.Count} öğe") : T("Folder not found", "Klasör bulunamadı")) }
            .Concat(rows)
            .Append(Ui.Chips([Ui.Chip("sort:date", T("Newest", "En yeni"), !ByName), Ui.Chip("sort:name", T("Name", "Ad"), ByName), Ui.Chip("folder", T("Open folder", "Klasörü aç"), false)]))
            .Append(View.Input("set", "", T("Another folder (path)", "Başka bir klasör (yol)"))));
        Context.Show(view, width, panel);
    }
}

/// <summary>One finished speed test.</summary>
public sealed record SpeedResult(DateTime At, double Download, double Upload, double Ping, double Jitter);

/// <summary>The speed test's arithmetic, as 1.x's.</summary>
public static class SpeedMath
{
    public static double Mbps(long bytes, double seconds) => seconds <= 0 ? 0 : bytes * 8 / seconds / 1_000_000;

    public static double Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return 0;
        var sorted = values.Order().ToList();
        int middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    public static double Jitter(IReadOnlyList<double> pings)
    {
        if (pings.Count < 2) return 0;
        double sum = 0;
        for (int i = 1; i < pings.Count; i++) sum += Math.Abs(pings[i] - pings[i - 1]);
        return sum / (pings.Count - 1);
    }

    /// <summary>The 90th percentile of the transfers that took long enough to measure (all, when none did).</summary>
    public static double Speed(IReadOnlyList<(long Bytes, double Seconds)> transfers, double minSeconds = 0.25)
    {
        var measured = transfers.Where(t => t.Seconds >= minSeconds).ToList();
        if (measured.Count == 0) measured = [.. transfers];
        if (measured.Count == 0) return 0;
        var speeds = measured.Select(t => Mbps(t.Bytes, t.Seconds)).Order().ToList();
        return speeds[Math.Clamp((int)Math.Ceiling(speeds.Count * 0.9) - 1, 0, speeds.Count - 1)];
    }

    /// <summary>Bigger while each transfer stays under about a second.</summary>
    public static long NextSize(long last, double seconds, long max) =>
        seconds <= 0 ? Math.Min(max, last * 4) : Math.Min(max, (long)(last * Math.Clamp(1.0 / seconds, 1, 8)));

    public static string Format(double mbps) =>
        mbps < 10 ? mbps.ToString("0.0", CultureInfo.CurrentCulture) : Math.Round(mbps).ToString(CultureInfo.CurrentCulture);
}

/// <summary>
/// 1.x's "speed-test": ping, jitter, download and upload against speed.cloudflare.com (no key), only when asked. The
/// last twenty results stay in data\speedtest-history.json, as in 1.x.
/// </summary>
public sealed class SpeedTestWidget : Widget
{
    private const string Base = "https://speed.cloudflare.com/";
    private static readonly HttpClient Http = Create();
    private string _phase = "";
    private double _live;
    private bool _running;
    private string? _error;
    private volatile bool _cancel;

    private static HttpClient Create()
    {
        var client = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) }) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(Net.Agent);
        return client;
    }

    public static List<SpeedResult> History(JsonObject data) =>
        [.. (data["results"] as JsonArray ?? []).OfType<JsonObject>().Select(o => DateTime.TryParse(Ui.Str(o, "at"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
            ? new SpeedResult(at, Net.Num(o["download"]) ?? 0, Net.Num(o["upload"]) ?? 0, Net.Num(o["ping"]) ?? 0, Net.Num(o["jitter"]) ?? 0) : null).OfType<SpeedResult>()];

    private List<SpeedResult> Results => History(Context.LoadData("speedtest-history"));

    public override void Start() => Render();

    public override void Stop() => _cancel = true;

    public override void OnAction(string action)
    {
        if (action == "run" && !_running) Run();
        else if (action == "stop") _cancel = true;
    }

    private void Progress(string phase, double live) => Context.Run(() => Task.FromResult(0), _ => { _phase = phase; _live = live; Render(); });

    private void Run()
    {
        _running = true;
        _cancel = false;
        _error = null;
        Render();
        Context.Run(Test, result =>
        {
            _running = false;
            if (result is not null)
            {
                var all = Results.Append(result).TakeLast(20);
                Context.SaveData(new JsonObject
                {
                    ["results"] = new JsonArray([.. all.Select(r => (JsonNode)new JsonObject
                    {
                        ["at"] = r.At.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                        ["download"] = Math.Round(r.Download, 2),
                        ["upload"] = Math.Round(r.Upload, 2),
                        ["ping"] = Math.Round(r.Ping, 1),
                        ["jitter"] = Math.Round(r.Jitter, 1),
                    })]),
                }, "speedtest-history");
            }
            Render();
        }, e =>
        {
            _running = false;
            _error = T("The test couldn't reach speed.cloudflare.com", "Test speed.cloudflare.com'a ulaşamadı");
            Context.Log("speed test: " + e.Message);
            Render();
        });
    }

    private async Task<SpeedResult?> Test()
    {
        var pings = new List<double>();
        for (int i = 0; i < 11 && !_cancel; i++)
        {
            var watch = Stopwatch.StartNew();
            using (var response = await Http.GetAsync(Base + "__down?bytes=0", HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                response.EnsureSuccessStatusCode();
            // The first one also opens the connection.
            if (i > 0) pings.Add(watch.Elapsed.TotalMilliseconds);
            if (pings.Count > 0) Progress("ping", SpeedMath.Median(pings));
        }
        if (_cancel) return null;
        double ping = SpeedMath.Median(pings), overhead = ping / 1000;
        double download = await Measure(TimeSpan.FromSeconds(8), 100_000_000, overhead, "download", async size =>
        {
            using var response = await Http.GetAsync(Base + "__down?bytes=" + size.ToString(CultureInfo.InvariantCulture), HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            await stream.CopyToAsync(Stream.Null).ConfigureAwait(false);
        }).ConfigureAwait(false);
        if (_cancel) return null;
        double upload = await Measure(TimeSpan.FromSeconds(6), 50_000_000, overhead, "upload", async size =>
        {
            using var content = new ByteArrayContent(new byte[size]);
            using var response = await Http.PostAsync(Base + "__up", content).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
        }).ConfigureAwait(false);
        return _cancel ? null : new SpeedResult(DateTime.Now, download, upload, ping, SpeedMath.Jitter(pings));
    }

    private async Task<double> Measure(TimeSpan budget, long max, double overhead, string phase, Func<int, Task> transfer)
    {
        var transfers = new List<(long, double)>();
        var total = Stopwatch.StartNew();
        long size = 100_000;
        while (total.Elapsed < budget && !_cancel)
        {
            var watch = Stopwatch.StartNew();
            await transfer((int)size).ConfigureAwait(false);
            double seconds = Math.Max(0.001, watch.Elapsed.TotalSeconds - overhead);
            transfers.Add((size, seconds));
            Progress(phase, SpeedMath.Speed(transfers));
            size = SpeedMath.NextSize(size, seconds, max);
        }
        return SpeedMath.Speed(transfers);
    }

    private string PhaseName => _phase switch
    {
        "ping" => T("Ping", "Ping"),
        "download" => T("Download", "İndirme"),
        "upload" => T("Upload", "Yükleme"),
        _ => T("Starting", "Başlıyor"),
    };

    private void Render()
    {
        var results = Results;
        var last = results.LastOrDefault();
        string number = _running ? (_phase == "ping" ? Math.Round(_live).ToString(CultureInfo.CurrentCulture) : SpeedMath.Format(_live)) : last is null ? "–" : SpeedMath.Format(last.Download);
        string unit = _running ? (_phase == "ping" ? "ms" : "Mbps") : "Mbps";
        JsonObject view;
        double width;
        if (Context.Variant == "details" && !Context.Globals.Compact && !_running && last is not null)
        {
            view = View.Button(View.OpenPanel, View.Row(10,
                View.Column(0, View.Text("↓ " + SpeedMath.Format(last.Download), "body"), View.Text("↑ " + SpeedMath.Format(last.Upload), "caption", "dim")),
                View.Text(Math.Round(last.Ping) + " ms", "caption", "dim")));
            width = 130;
        }
        else
        {
            view = View.Button(_running ? View.OpenPanel : last is null ? "run" : View.OpenPanel, View.Column(0, View.Text(number, "body", _running ? "accent" : "default"),
                View.Text(_running ? PhaseName : unit, "caption", "dim")));
            width = Context.Globals.Compact ? 48 : 64;
        }
        var rows = results.AsEnumerable().Reverse().Take(6).Select(r => View.Row(10, View.Text(r.At.ToString("d MMM HH:mm", CultureInfo.CurrentCulture), "caption", "dim"),
            View.Text("↓ " + SpeedMath.Format(r.Download), "body"), View.Text("↑ " + SpeedMath.Format(r.Upload), "caption"), View.Text(Math.Round(r.Ping) + " ms", "caption", "dim")));
        var panel = Ui.Panel(8, new JsonObject?[]
            {
                Ui.Header(T("Internet speed", "İnternet hızı"), _error ?? (_running ? PhaseName + "…" : "speed.cloudflare.com")),
                _running ? View.Text(number + " " + unit, "display", "accent") : last is null ? null : View.Row(16,
                    View.Column(0, View.Text(SpeedMath.Format(last.Download), "title"), View.Text(T("Mbps down", "Mbps indirme"), "caption", "dim")),
                    View.Column(0, View.Text(SpeedMath.Format(last.Upload), "title"), View.Text(T("Mbps up", "Mbps yükleme"), "caption", "dim")),
                    View.Column(0, View.Text(Math.Round(last.Ping).ToString(CultureInfo.CurrentCulture), "title"), View.Text(T("ms ping", "ms ping"), "caption", "dim"))),
                results.Count > 1 ? View.Spark(results.TakeLast(20).Select(r => r.Download / Math.Max(1, results.Max(x => x.Download))), "accent") : null,
                Ui.Chip(_running ? "stop" : "run", _running ? T("Stop", "Durdur") : T("Test now", "Şimdi test et"), true),
            }
            .Concat(rows));
        Context.Show(view, width, panel);
    }
}
