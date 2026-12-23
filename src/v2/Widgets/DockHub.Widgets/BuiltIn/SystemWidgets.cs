using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using DockHub.Core.Protocol;
using DockHub.Core.Settings;

namespace DockHub.Widgets.BuiltIn;

/// <summary>Free space on a drive (1.x's "disk": its drive in settings, the system drive by default), or on every drive.</summary>
public sealed class DiskWidget : Widget
{
    public override void Start()
    {
        Render();
        Context.Every(TimeSpan.FromSeconds(30), Render);
    }

    public override void OnAction(string action)
    {
        if (!action.StartsWith("drive:", StringComparison.Ordinal)) return;
        Context.Settings["drive"] = action[6..];
        Context.SaveSettings();
        Render();
    }

    private static string Tone(double used) => used >= 0.95 ? "bad" : used >= 0.85 ? "warn" : "accent";

    private void Render()
    {
        var drives = Machine.Drives();
        string chosen = Context.Settings.GetString("drive") ?? "";
        var drive = drives.FirstOrDefault(d => d.Name.StartsWith(chosen, StringComparison.OrdinalIgnoreCase) && chosen.Length > 0) ?? drives.FirstOrDefault();
        string name = drive is null ? "–" : drive.Name.TrimEnd('\\', '/') is { Length: > 0 } n ? n : "/";
        JsonObject view;
        double width;
        if (drive is null)
        {
            view = View.Button(View.OpenPanel, View.Glyph(0xEDA2, 18, "dim"));
            width = 44;
        }
        else if (Context.Variant == "all" && !Context.Globals.Compact)
        {
            var shown = drives.Take(4).ToList();
            view = View.Button(View.OpenPanel, View.Row(8, [.. shown.Select(d => View.Column(2, View.Text(d.Name.TrimEnd('\\', '/') is { Length: > 0 } x ? x : "/", "caption", "dim"), View.Bar(d.Used, Tone(d.Used))))]));
            width = 16 + shown.Count * 56;
        }
        else if (Context.Variant == "bar" && !Context.Globals.Compact)
        {
            view = View.Button(View.OpenPanel, View.Column(3, View.Row(6, View.Text(name, "caption", "dim"), View.Text(T($"{Machine.Size(drive.Free)} free", $"{Machine.Size(drive.Free)} boş"), "caption")), View.Bar(drive.Used, Tone(drive.Used))));
            width = 110;
        }
        else
        {
            view = View.Button(View.OpenPanel, View.Ring(drive.Used, 36, Tone(drive.Used), View.Text(name.Length <= 3 ? name : Ui.Percent(drive.Used), "caption")));
            width = 48;
        }
        var rows = drives.Select(d => View.Button("drive:" + d.Name.TrimEnd('\\', '/'), Ui.Panel(3,
            View.Row(8,
                View.Text((d.Name.TrimEnd('\\', '/') is { Length: > 0 } x ? x : "/") + (d.Label.Length > 0 ? " " + d.Label : ""), "body", d == drive ? "accent" : "default"),
                View.Text(T($"{Machine.Size(d.Free)} free of {Machine.Size(d.Total)}", $"{Machine.Size(d.Total)} alanın {Machine.Size(d.Free)} kadarı boş"), "caption", "dim")),
            View.Bar(d.Used, Tone(d.Used)))));
        var panel = Ui.Panel(10, new JsonObject?[] { Ui.Header(T("Disk space", "Disk alanı"), drives.Count > 1 ? T("Pick the drive the widget shows", "Widget'ın göstereceği sürücüyü seçin") : null) }
            .Concat(drives.Count == 0 ? [View.Text(T("No drive could be read.", "Hiçbir sürücü okunamadı."), "body", "dim")] : rows)
            .Append(drive is { Used: >= 0.9 } ? View.Text(T("Emptying the Recycle Bin or moving big files frees space.", "Geri Dönüşüm Kutusu'nu boşaltmak ya da büyük dosyaları taşımak yer açar."), "caption", "warn") : null));
        Context.Show(view, Context.Globals.Compact ? 48 : width, panel);
    }
}

/// <summary>Download and upload speed of every adapter together, every two seconds, with a minute of history.</summary>
public sealed class NetworkWidget : Widget
{
    private (long Received, long Sent) _last;
    private long _lastAt;
    private double _down, _up;
    private readonly Queue<double> _downs = new(), _ups = new();

    public override void Start()
    {
        _last = Machine.Traffic();
        _lastAt = Stopwatch.GetTimestamp();
        Render();
        Context.Every(TimeSpan.FromSeconds(2), Sample);
    }

    private void Sample()
    {
        var now = Machine.Traffic();
        long at = Stopwatch.GetTimestamp();
        double seconds = Stopwatch.GetElapsedTime(_lastAt, at).TotalSeconds;
        if (seconds > 0.2)
        {
            _down = Math.Max(0, (now.Received - _last.Received) / seconds);
            _up = Math.Max(0, (now.Sent - _last.Sent) / seconds);
            Push(_downs, _down);
            Push(_ups, _up);
        }
        _last = now;
        _lastAt = at;
        Render();
    }

    private static void Push(Queue<double> q, double v)
    {
        q.Enqueue(v);
        while (q.Count > 30) q.Dequeue();
    }

    /// <summary>The history scaled to its own peak, so quiet and busy networks both show a shape.</summary>
    private static IEnumerable<double> Scaled(Queue<double> q)
    {
        double peak = Math.Max(q.DefaultIfEmpty(0).Max(), 16 * 1024);
        return q.Select(v => v / peak);
    }

    private void Render()
    {
        JsonObject Rate(string arrow, string tone, double speed)
        {
            string[] parts = Machine.Rate(speed).Split(' ');
            return View.Row(5, View.Text(arrow, "body", tone), View.Text(parts[0], "body"), View.Text(parts[1], "caption", "dim"));
        }
        JsonObject Rates() => View.Stack("v", 2, [Rate("↓", "blue", _down), Rate("↑", "pink", _up)], "start");
        JsonObject view = Context.Globals.Compact
            ? View.Button(View.OpenPanel, View.Column(0, View.Text(Machine.Rate(_down).Split(' ')[0], "body"), View.Text(Machine.Rate(_down).Split(' ')[1], "caption", "dim")))
            : Context.Variant == "chart"
                ? View.Button(View.OpenPanel, View.Row(12, Rates(), View.Column(0, View.Spark(Scaled(_downs), "blue"), View.Spark(Scaled(_ups), "pink"))))
                : View.Button(View.OpenPanel, Rates());
        var panel = Ui.Panel(8,
            Ui.Header(T("Network speed", "Ağ hızı"), T("All adapters together", "Tüm bağdaştırıcılar birlikte")),
            View.Row(16, Ui.Panel(0, View.Text(T("Download", "İndirme"), "caption", "dim"), View.Text(Machine.Rate(_down), "title", "blue")),
                Ui.Panel(0, View.Text(T("Upload", "Yükleme"), "caption", "dim"), View.Text(Machine.Rate(_up), "title", "pink"))),
            View.Text(T("Last minute, download", "Son bir dakika, indirme"), "caption", "dim"),
            View.Spark(Scaled(_downs), "blue"),
            View.Text(T("Upload", "Yükleme"), "caption", "dim"),
            View.Spark(Scaled(_ups), "pink"));
        Context.Show(view, Context.Globals.Compact ? 48 : Context.Variant == "chart" ? 170 : 96, panel);
    }
}

/// <summary>The connection: Wi-Fi or cable, the address on this network, the gateway, DNS and whether a VPN is on.</summary>
public sealed class NetworkInfoWidget : Widget
{
    public override void Start()
    {
        Render();
        Context.Every(TimeSpan.FromSeconds(10), Render);
    }

    private static string? Address(NetworkInterface n)
    {
        try
        {
            return n.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString()
                ?? n.GetIPProperties().UnicastAddresses.FirstOrDefault()?.Address.ToString();
        }
        catch (NetworkInformationException)
        {
            return null;
        }
    }

    private void Render()
    {
        var adapter = Machine.MainAdapter();
        bool wifi = adapter?.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
        int glyph = adapter is null ? 0xF384 : wifi ? 0xE701 : 0xE839;
        string address = adapter is null ? T("Offline", "Bağlantı yok") : Address(adapter) ?? "–";
        bool vpn = false;
        try
        {
            vpn = NetworkInterface.GetAllNetworkInterfaces().Any(n => n.OperationalStatus == OperationalStatus.Up
                && (n.NetworkInterfaceType == NetworkInterfaceType.Ppp || n.Description.Contains("VPN", StringComparison.OrdinalIgnoreCase)
                    || n.Description.Contains("WireGuard", StringComparison.OrdinalIgnoreCase) || n.Description.Contains("TAP-", StringComparison.Ordinal)));
        }
        catch (NetworkInformationException) { }
        string tone = adapter is null ? "bad" : "accent";
        JsonObject view = Context.Globals.Compact
            ? View.Button(View.OpenPanel, View.Glyph(glyph, 18, tone))
            : Context.Variant == "details"
                ? View.Button(View.OpenPanel, View.Column(0, View.Text(address, "body"), View.Text(adapter is null ? "" : wifi ? "Wi-Fi" : T("Cable", "Kablo") + (vpn ? " + VPN" : ""), "caption", "dim")))
                : View.Button(View.OpenPanel, View.Row(6, View.Glyph(glyph, 16, tone), View.Text(adapter is null ? T("Offline", "Bağlantı yok") : wifi ? "Wi-Fi" : T("Cable", "Kablo"), "body")));

        var lines = new List<JsonObject?> { Ui.Header(T("Wi-Fi and IP", "Wi-Fi ve IP"), adapter?.Name) };
        if (adapter is not null)
        {
            IPInterfaceProperties? ip = null;
            try { ip = adapter.GetIPProperties(); } catch (NetworkInformationException) { }
            JsonObject Line(string name, string? value) => View.Row(10, View.Text(name, "caption", "dim"), View.Text(value ?? "–", "body"));
            lines.Add(Line(T("Kind", "Tür"), wifi ? "Wi-Fi" : adapter.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? T("Cable (Ethernet)", "Kablo (Ethernet)") : adapter.NetworkInterfaceType.ToString()));
            lines.Add(Line(T("Address", "Adres"), address));
            lines.Add(Line(T("Gateway", "Ağ geçidi"), ip?.GatewayAddresses.FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString()));
            lines.Add(Line("DNS", string.Join(", ", ip?.DnsAddresses.Where(d => d.AddressFamily == AddressFamily.InterNetwork).Take(2).Select(d => d.ToString()) ?? [])));
            if (adapter.Speed > 0) lines.Add(Line(T("Link", "Bağlantı"), adapter.Speed >= 1_000_000_000 ? $"{adapter.Speed / 1_000_000_000.0:0.#} Gb/s" : $"{adapter.Speed / 1_000_000} Mb/s"));
            lines.Add(Line("VPN", vpn ? T("On", "Açık") : T("Off", "Kapalı")));
        }
        else lines.Add(View.Text(T("No network is connected.", "Bağlı bir ağ yok."), "body", "warn"));
        Context.Show(view, Context.Globals.Compact ? 44 : Context.Variant == "details" ? 112 : 92, Ui.Panel(6, lines));
    }
}

/// <summary>
/// The time to reach a host (1.x's "ping": target in settings, 1.1.1.1 by default) every five seconds, with losses
/// and a trend. The ping runs off the widget thread.
/// </summary>
public sealed class PingWidget : Widget
{
    public const string DefaultTarget = "1.1.1.1";
    private readonly Queue<long?> _replies = new();
    private bool _busy;

    private string Target => Context.Settings.GetString("target") is { Length: > 0 } t ? t : DefaultTarget;

    public override void Start()
    {
        Render();
        Send();
        Context.Every(TimeSpan.FromSeconds(5), Send);
    }

    public override void OnInput(string action, string text)
    {
        if (action != "target") return;
        text = text.Trim();
        // A host name or address only: no spaces, no scheme, nothing long.
        if (text.Length is 0 or > 100 || text.Any(c => char.IsWhiteSpace(c) || c is '/' or '\\' or '@')) return;
        Context.Settings["target"] = text;
        Context.SaveSettings();
        _replies.Clear();
        Render();
        Send();
    }

    private void Send()
    {
        if (_busy) return;
        _busy = true;
        string target = Target;
        Context.Run(async () =>
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(target, 2000).ConfigureAwait(false);
            return reply.Status == IPStatus.Success ? reply.RoundtripTime : (long?)null;
        }, ms => Add(ms), _ => Add(null));
    }

    private void Add(long? ms)
    {
        _busy = false;
        _replies.Enqueue(ms);
        while (_replies.Count > 24) _replies.Dequeue();
        Render();
    }

    private void Render()
    {
        long? last = _replies.Count > 0 ? _replies.Last() : null;
        var ok = _replies.Where(r => r is not null).Select(r => r!.Value).ToList();
        double loss = _replies.Count == 0 ? 0 : 1 - (double)ok.Count / _replies.Count;
        string text = _replies.Count == 0 ? "…" : last is { } ms ? $"{ms} ms" : T("No reply", "Yanıt yok");
        string tone = last is null ? (_replies.Count == 0 ? "dim" : "bad") : last > 150 ? "warn" : "good";
        double peak = Math.Max(100, ok.DefaultIfEmpty(0).Max());
        var trend = _replies.Select(r => r is { } v ? v / peak : 1.0);
        JsonObject view = Context.Globals.Compact || Context.Variant == "number"
            ? View.Button(View.OpenPanel, View.Column(0, View.Text(last?.ToString(CultureInfo.InvariantCulture) ?? "–", "title", tone), View.Text("ms", "caption", "dim")))
            : View.Button(View.OpenPanel, View.Column(2, View.Row(6, View.Text("Ping", "caption", "dim"), View.Text(text, "caption", tone)), View.Spark(trend, tone)));
        var panel = Ui.Panel(8,
            Ui.Header("Ping", Target),
            View.Text(text, "display", tone),
            View.Row(14,
                Ui.Panel(0, View.Text(T("Average", "Ortalama"), "caption", "dim"), View.Text(ok.Count > 0 ? $"{ok.Average():0} ms" : "–", "body")),
                Ui.Panel(0, View.Text(T("Best", "En iyi"), "caption", "dim"), View.Text(ok.Count > 0 ? $"{ok.Min()} ms" : "–", "body")),
                Ui.Panel(0, View.Text(T("Lost", "Kayıp"), "caption", "dim"), View.Text(Ui.Percent(loss), "body", loss > 0 ? "warn" : "default"))),
            View.Spark(trend, tone),
            View.Input("target", "", T("Host to ping, e.g. 8.8.8.8", "Ping atılacak adres, ör. 8.8.8.8")));
        Context.Show(view, Context.Globals.Compact || Context.Variant == "number" ? 48 : 100, panel);
    }
}

/// <summary>The Recycle Bin: how much it holds; the panel opens it and empties it after asking.</summary>
public sealed class RecycleBinWidget : Widget
{
    private bool _asking;

    public override void Start()
    {
        Render();
        Context.Every(TimeSpan.FromSeconds(10), Render);
    }

    public override void OnAction(string action)
    {
        switch (action)
        {
            case "empty":
                _asking = true;
                break;
            case "cancel":
                _asking = false;
                break;
            case "confirm":
                _asking = false;
                if (!Machine.EmptyRecycleBin()) Context.Log("the Recycle Bin wasn't emptied");
                break;
            case "open" when OperatingSystem.IsWindows():
                try { Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true })?.Dispose(); }
                catch (System.ComponentModel.Win32Exception e) { Context.Log("open the Recycle Bin: " + e.Message); }
                break;
        }
        Render();
    }

    private void Render()
    {
        var bin = Machine.RecycleBin();
        long items = bin?.Items ?? 0;
        bool full = items > 0;
        int glyph = full ? 0xEF88 : 0xE74D;
        string count = items.ToString(CultureInfo.CurrentCulture);
        JsonObject view = Context.Variant == "details" && !Context.Globals.Compact
            ? View.Button(View.OpenPanel, View.Row(6, View.Glyph(glyph, 16, full ? "accent" : "dim"),
                View.Lines(View.Text(full ? T($"{count} items", $"{count} öğe") : T("Empty", "Boş"), "body"), View.Text(full ? Machine.Size(bin!.Value.Bytes) : T("Recycle Bin", "Geri Dönüşüm"), "caption", "dim"))))
            : View.Button(View.OpenPanel, View.Glyph(glyph, 20, full ? "accent" : "dim"));
        var panel = Ui.Panel(10,
            Ui.Header(T("Recycle Bin", "Geri Dönüşüm Kutusu"), bin is null ? T("Not available here", "Burada yok") : full ? T($"{count} items, {Machine.Size(bin.Value.Bytes)}", $"{count} öğe, {Machine.Size(bin.Value.Bytes)}") : T("Empty", "Boş")),
            _asking
                ? Ui.Panel(8, View.Wrap(T("Delete everything in the Recycle Bin for good?", "Geri Dönüşüm Kutusu'ndaki her şey kalıcı olarak silinsin mi?")),
                    View.Row(8, Ui.Action("confirm", Ui.Delete, T("Empty it", "Boşalt"), "bad"), Ui.Action("cancel", Ui.Close, T("Cancel", "Vazgeç"))))
                : View.Row(8, Ui.Action("open", 0xE8DA, T("Open", "Aç")), full ? Ui.Action("empty", Ui.Delete, T("Empty", "Boşalt"), "warn") : null));
        Context.Show(view, Context.Variant == "details" && !Context.Globals.Compact ? 110 : 44, panel);
    }
}

/// <summary>
/// One number for how the PC is doing (1.x's system health: 100 is fine), from the processor over the last minute,
/// memory, the system drive and the time since a restart, with what to look at in the panel.
/// </summary>
public sealed class HealthWidget : Widget
{
    private readonly SystemSampler _sampler = new();
    private readonly Queue<double> _cpu = new();

    public override void Start()
    {
        _sampler.Cpu();
        Render();
        Context.Every(TimeSpan.FromSeconds(5), () =>
        {
            if (_sampler.Cpu() is double c)
            {
                _cpu.Enqueue(c * 100);
                while (_cpu.Count > 12) _cpu.Dequeue();
            }
            Render();
        });
    }

    /// <summary>1.x's score: each part takes points off past its threshold.</summary>
    public static int Score(double cpu, double memory, double disk, double uptimeDays)
    {
        double penalty = Math.Min(20, Math.Max(0, cpu - 60) * 0.5)
            + Math.Min(30, Math.Max(0, memory - 70))
            + Math.Min(40, Math.Max(0, disk - 80) * 2)
            + (uptimeDays >= 14 ? 10 : uptimeDays >= 7 ? 5 : 0);
        return (int)Math.Clamp(Math.Round(100 - penalty), 0, 100);
    }

    private void Render()
    {
        double cpu = _cpu.Count > 0 ? _cpu.Average() : 0;
        double memory = (SystemSampler.Memory() ?? 0) * 100;
        double disk = (Machine.Drives().FirstOrDefault()?.Used ?? 0) * 100;
        double days = Environment.TickCount64 / 86_400_000.0;
        int score = Score(cpu, memory, disk, days);
        string tone = score >= 80 ? "good" : score >= 50 ? "warn" : "bad";
        string level = score >= 80 ? T("Good", "İyi") : score >= 50 ? T("Needs a look", "Göz atın") : T("Poor", "Kötü");
        JsonObject view = Context.Variant == "icon" || Context.Globals.Compact
            ? View.Button(View.OpenPanel, View.Ring(score / 100.0, 34, tone, View.Glyph(0xE95E, 12, tone)))
            : View.Button(View.OpenPanel, View.Row(6, View.Ring(score / 100.0, 32, tone, View.Text(score.ToString(CultureInfo.InvariantCulture), "caption")),
                View.Lines(View.Text(level, "body", tone), View.Text(T("Health", "Sağlık"), "caption", "dim"))));
        var issues = new List<JsonObject>();
        if (disk >= 90) issues.Add(View.Wrap(T($"The system drive is {disk:0}% full. Empty the Recycle Bin or move big files.", $"Sistem sürücüsü %{disk:0} dolu. Geri Dönüşüm Kutusu'nu boşaltın ya da büyük dosyaları taşıyın."), "warn"));
        if (memory >= 90) issues.Add(View.Wrap(T($"Memory is {memory:0}% used. Closing apps you don't need frees it.", $"Belleğin %{memory:0} kadarı kullanımda. Gerekmeyen uygulamaları kapatmak yer açar."), "warn"));
        if (cpu >= 85) issues.Add(View.Wrap(T($"The processor has been {cpu:0}% busy for a minute.", $"İşlemci bir dakikadır %{cpu:0} meşgul."), "warn"));
        if (days >= 7) issues.Add(View.Wrap(T($"On for {(int)days} days. A restart clears things up.", $"{(int)days} gündür açık. Yeniden başlatmak toparlar."), "warn"));
        JsonObject Part(string name, double value) => Ui.Panel(2, View.Row(8, View.Text(name, "caption", "dim"), View.Text($"{value:0}%", "caption")), View.Bar(value / 100, value >= 90 ? "warn" : "accent"));
        var panel = Ui.Panel(10, new JsonObject?[]
        {
            Ui.Header(T("System health", "Sistem sağlığı"), level),
            View.Row(12, View.Ring(score / 100.0, 56, tone, View.Text(score.ToString(CultureInfo.InvariantCulture), "title")),
                Ui.Panel(4, Part(T("Processor", "İşlemci"), cpu), Part(T("Memory", "Bellek"), memory), Part(T("System drive", "Sistem sürücüsü"), disk))),
        }.Concat(issues.Count > 0 ? issues : [View.Text(T("Nothing needs a look.", "Bakılması gereken bir şey yok."), "body", "good")]));
        Context.Show(view, Context.Variant == "icon" || Context.Globals.Compact ? 44 : 112, panel);
    }
}

/// <summary>
/// Rings for the battery, the system drive, memory and the processor (1.x's "status": showBattery, showDisk,
/// showMemory, showCpu in settings); a ring that can't be read (no battery) is left out.
/// </summary>
public sealed class StatusWidget : Widget
{
    private readonly SystemSampler _sampler = new();
    private double? _cpu;

    public override void Start()
    {
        _sampler.Cpu();
        Render();
        Context.Every(TimeSpan.FromSeconds(3), () =>
        {
            _cpu = _sampler.Cpu() ?? _cpu;
            Render();
        });
    }

    public override void OnAction(string action)
    {
        string key = action switch { "battery" => "showBattery", "disk" => "showDisk", "memory" => "showMemory", "cpu" => "showCpu", _ => "" };
        if (key.Length == 0) return;
        Context.Settings[key] = !Context.Settings.GetBool(key, true);
        Context.SaveSettings();
        Render();
    }

    private void Render()
    {
        var battery = Machine.PowerState();
        var parts = new List<(string Key, string Name, int Glyph, double Value)>();
        if (battery is not null) parts.Add(("battery", T("Battery", "Pil"), battery.Charging ? 0xEBB5 : 0xEBA9, battery.Percent / 100.0));
        if (Machine.Drives().FirstOrDefault() is { } d) parts.Add(("disk", T("Disk", "Disk"), 0xEDA2, d.Used));
        if (SystemSampler.Memory() is double m) parts.Add(("memory", T("Memory", "Bellek"), 0xE964, m));
        parts.Add(("cpu", T("Processor", "İşlemci"), 0xE950, _cpu ?? 0));
        string Tone(string key, double v) => key == "battery" ? (v < 0.2 && battery?.Charging != true ? "bad" : "good") : v >= 0.9 ? "bad" : "good";
        var shown = parts.Where(p => Context.Settings.GetBool("show" + char.ToUpperInvariant(p.Key[0]) + p.Key[1..], true)).ToList();
        if (shown.Count == 0) shown = parts.Take(1).ToList();
        if (Context.Globals.Compact) shown = shown.Take(1).ToList();
        string Name(string key) => key switch { "battery" => T("Battery", "Pil"), "disk" => "Disk", "memory" => "RAM", _ => "CPU" };
        JsonObject Ring(string key, int glyph, double v) => Context.Variant switch
        {
            _ when Context.Globals.Compact => View.Ring(v, 34, Tone(key, v), View.Glyph(glyph, 14)),
            "icons" => View.Ring(v, 32, Tone(key, v), View.Glyph(glyph, 14)),
            "percent" => Ui.Gauge(v, Tone(key, v), View.Text(Ui.Points(v), "caption"), Name(key), 26),
            _ => Ui.Gauge(v, Tone(key, v), View.Glyph(glyph, 12), Ui.Percent(v), 26),
        };
        var view = View.Button(View.OpenPanel, View.Row(12, [.. shown.Select(p => Ring(p.Key, p.Glyph, p.Value))]));
        double width = Context.Globals.Compact ? 44 : shown.Count * 42 - 8;
        var panel = Ui.Panel(8, new JsonObject?[] { Ui.Header(T("Status", "Durum"), T("Tap one to show or hide it", "Göstermek ya da gizlemek için dokunun")) }
            .Concat(parts.Select(p =>
            {
                bool on = Context.Settings.GetBool("show" + char.ToUpperInvariant(p.Key[0]) + p.Key[1..], true);
                return View.Button(p.Key, View.Row(8, View.Glyph(on ? Ui.Checked : Ui.Box, 14, on ? "accent" : "dim"), View.Glyph(p.Glyph, 14, Tone(p.Key, p.Value)),
                    View.Text(p.Name, "body"), View.Text(Ui.Percent(p.Value) + (p.Key == "battery" && battery!.Charging ? T(", charging", ", şarj oluyor") : ""), "caption", "dim")));
            })));
        Context.Show(view, width, panel);
    }
}
