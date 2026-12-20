using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using DockHub.Core.Protocol;
using DockHub.Core.Settings;

namespace DockHub.Widgets.BuiltIn;

/// <summary>
/// Windows' performance counters (the ones Task Manager reads), any user may read them: one query with its counters,
/// sampled when asked. Nothing on other systems.
/// </summary>
internal sealed class PerfQuery : IDisposable
{
    private const uint Double = 0x00000200;
    private const int MoreData = unchecked((int)0x800007D2);
    private nint _query;
    private readonly Dictionary<string, nint> _counters = [];

    public bool Available { get; }

    public PerfQuery(params string[] paths)
    {
        if (!OperatingSystem.IsWindows() || PdhOpenQueryW(null, 0, out _query) != 0) return;
        foreach (string path in paths)
            if (PdhAddEnglishCounterW(_query, path, 0, out nint counter) == 0) _counters[path] = counter;
        Available = _counters.Count > 0;
        // Rates need two samples: the first one now.
        if (Available) PdhCollectQueryData(_query);
    }

    public bool Collect() => Available && PdhCollectQueryData(_query) == 0;

    /// <summary>Each instance of a counter ("pid_12_luid_0x0_0xD1B5_phys_0_eng_3_engtype_3D", "\_TZ.CPUZ") and its value.</summary>
    public List<(string Name, double Value)> Read(string path)
    {
        var list = new List<(string, double)>();
        if (!_counters.TryGetValue(path, out nint counter)) return list;
        uint size = 0;
        if (PdhGetFormattedCounterArrayW(counter, Double, ref size, out uint count, 0) != MoreData || size == 0) return list;
        nint buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, Double, ref size, out count, buffer) != 0) return list;
            // PDH_FMT_COUNTERVALUE_ITEM_W: a name pointer, then { CStatus, padding, double }.
            int itemSize = IntPtr.Size + 16;
            for (int i = 0; i < count; i++)
            {
                nint item = buffer + i * itemSize;
                string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "";
                if (Marshal.ReadInt32(item + IntPtr.Size) != 0) continue;
                list.Add((name, BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item + IntPtr.Size + 8))));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return list;
    }

    public void Dispose()
    {
        if (_query != 0) PdhCloseQuery(_query);
        _query = 0;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQueryW(string? source, nint user, out nint query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounterW(nint query, string path, nint user, out nint counter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(nint query);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(nint query);

    [DllImport("pdh.dll")]
    private static extern int PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint size, out uint count, nint buffer);
}

/// <summary>GPU load and video memory, as Task Manager counts them.</summary>
public sealed record GpuStats(double Load, double UsedGb, double TotalGb, string Name);

/// <summary>1.x's "gpu" (numbers, rings, bars): the busiest engine of the busiest GPU, and dedicated memory.</summary>
public sealed class GpuWidget : Widget
{
    private const string Engine = @"\GPU Engine(*)\Utilization Percentage";
    private const string Memory = @"\GPU Adapter Memory(*)\Dedicated Usage";
    private PerfQuery? _query;
    private (string Name, double TotalGb) _adapter = ("", 0);
    private GpuStats? _stats;
    private bool _busy, _unavailable;
    private readonly List<double> _history = [];

    /// <summary>Sums each engine over the processes using it ("luid_…_eng_3"), then takes the busiest engine.</summary>
    public static double Load(IEnumerable<(string Name, double Value)> engines)
    {
        var sums = new Dictionary<string, double>();
        foreach (var (name, value) in engines)
        {
            int luid = name.IndexOf("luid_", StringComparison.Ordinal), type = name.IndexOf("_engtype", StringComparison.Ordinal);
            string key = luid >= 0 && type > luid ? name[luid..type] : name;
            sums[key] = sums.GetValueOrDefault(key) + value;
        }
        return sums.Count == 0 ? 0 : Math.Clamp(sums.Values.Max(), 0, 100);
    }

    public override void Start()
    {
        int seconds = Math.Clamp(Context.Settings.GetInt("updateIntervalSeconds", 2), 1, 30);
        Render();
        Sample();
        Context.Every(TimeSpan.FromSeconds(seconds), Sample);
    }

    public override void Stop() => _query?.Dispose();

    private void Sample()
    {
        if (_busy || _unavailable) return;
        _busy = true;
        Context.Run(() => Task.Run(() =>
        {
            if (_query is null)
            {
                _query = new PerfQuery(Engine, Memory);
                if (!_query.Available) return null;
                Thread.Sleep(250);
                _adapter = Adapter();
            }
            if (!_query.Collect()) return null;
            double used = _query.Read(Memory).Select(v => v.Value).DefaultIfEmpty(0).Max();
            return new GpuStats(Load(_query.Read(Engine)), used / (1024.0 * 1024 * 1024), _adapter.TotalGb, _adapter.Name);
        }), stats =>
        {
            _busy = false;
            if (stats is null) _unavailable = _query is { Available: false } || !OperatingSystem.IsWindows();
            else
            {
                _stats = stats;
                _history.Add(stats.Load / 100);
                if (_history.Count > 30) _history.RemoveAt(0);
            }
            Render();
        }, _ => _busy = false);
    }

    /// <summary>The display adapter with the most dedicated memory (the discrete one when there is one).</summary>
    private static (string, double) Adapter()
    {
        (string, double) best = ("", 0);
        if (!OperatingSystem.IsWindows()) return best;
        try
        {
            using var cls = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls is null) return best;
            foreach (string sub in cls.GetSubKeyNames().Where(n => n.All(char.IsDigit)))
            {
                using var key = cls.OpenSubKey(sub);
                if (key is null) continue;
                double bytes = key.GetValue("HardwareInformation.qwMemorySize") switch
                {
                    long q => q,
                    byte[] b when b.Length >= 8 => BitConverter.ToInt64(b, 0),
                    _ => key.GetValue("HardwareInformation.MemorySize") switch { int d => (uint)d, byte[] b when b.Length >= 4 => BitConverter.ToUInt32(b, 0), _ => 0 },
                };
                double gb = bytes / (1024.0 * 1024 * 1024);
                if (gb > best.Item2) best = (key.GetValue("DriverDesc") as string ?? "", gb);
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return best;
    }

    private static string Tone(double share) => share >= 0.85 ? "bad" : share >= 0.6 ? "warn" : "good";

    private void Render()
    {
        double load = (_stats?.Load ?? 0) / 100;
        double memory = _stats is { TotalGb: > 0 } s ? Math.Clamp(s.UsedGb / s.TotalGb, 0, 1) : 0;
        string loadText = _stats is null ? "–" : Ui.Percent(load);
        string memText = _stats is null ? "–" : _stats.TotalGb > 0 ? Ui.Percent(memory) : _stats.UsedGb.ToString("0.0", CultureInfo.CurrentCulture) + " GB";
        JsonObject view;
        double width;
        if (_unavailable)
        {
            view = View.Button(View.OpenPanel, View.Column(0, View.Text("GPU", "caption", "dim"), View.Text("–", "body", "dim")));
            width = 48;
        }
        else if (Context.Globals.Compact)
        {
            view = View.Button(View.OpenPanel, View.Ring(load, 30, Tone(load), View.Text(loadText, "caption")));
            width = 44;
        }
        else if (Context.Variant == "rings")
        {
            view = View.Button(View.OpenPanel, View.Row(8, View.Ring(load, 32, Tone(load), View.Text(loadText, "caption")), View.Ring(memory, 32, Tone(memory), View.Text(memText, "caption"))));
            width = 92;
        }
        else if (Context.Variant == "bars")
        {
            view = View.Button(View.OpenPanel, View.Column(4, View.Row(6, View.Text("GPU", "caption", "dim"), View.Bar(load, Tone(load))), View.Row(6, View.Text("VRAM", "caption", "dim"), View.Bar(memory, Tone(memory)))));
            width = 96;
        }
        else
        {
            view = View.Button(View.OpenPanel, View.Row(12, View.Column(0, View.Text(loadText, "body"), View.Text("GPU", "caption", "dim")), View.Column(0, View.Text(memText, "body"), View.Text("VRAM", "caption", "dim"))));
            width = 104;
        }
        var panel = Ui.Panel(8,
            Ui.Header(T("Graphics", "Ekran kartı"), _unavailable ? T("Windows doesn't report the GPU here", "Windows burada ekran kartını bildirmiyor") : _stats?.Name is { Length: > 0 } n ? n : null),
            _stats is null ? null : View.Row(8, View.Text(T("Load", "Yük"), "caption", "dim"), View.Bar(load, Tone(load)), View.Text(loadText, "caption")),
            _stats is null ? null : View.Row(8, View.Text(T("Memory", "Bellek"), "caption", "dim"), View.Bar(memory, Tone(memory)),
                View.Text(_stats.UsedGb.ToString("0.0", CultureInfo.CurrentCulture) + (_stats.TotalGb > 0 ? " / " + _stats.TotalGb.ToString("0", CultureInfo.CurrentCulture) : "") + " GB", "caption")),
            _history.Count > 1 ? View.Spark(_history, "accent") : null);
        Context.Show(view, width, panel);
    }
}

/// <summary>A sensor's name, its temperature and, for a graphics card, its fan.</summary>
public sealed record TemperatureReading(string Name, double Celsius, double? FanPercent = null);

/// <summary>
/// 1.x's "temperatures" (number, chart; fahrenheit): what Windows hands out without administrator rights, the ACPI
/// thermal zones and NVIDIA cards through nvidia-smi, every ten seconds.
/// </summary>
public sealed class TemperatureWidget : Widget
{
    private const string Zones = @"\Thermal Zone Information(*)\Temperature";
    private PerfQuery? _query;
    private List<TemperatureReading> _readings = [];
    private readonly List<double> _history = [];
    private bool _read, _busy;
    private static string? _smi;
    private static bool _lookedForSmi;

    public static bool Plausible(double celsius) => celsius is > 5 and < 125;

    private bool Fahrenheit => Context.Settings.GetBool("fahrenheit", false);

    public override void Start()
    {
        Render();
        Sample();
        Context.Every(TimeSpan.FromSeconds(10), Sample);
    }

    public override void Stop() => _query?.Dispose();

    public override void OnAction(string action)
    {
        if (action is not ("unit:c" or "unit:f")) return;
        Context.Settings["fahrenheit"] = action == "unit:f";
        Context.SaveSettings();
        Render();
    }

    private void Sample()
    {
        if (_busy) return;
        _busy = true;
        Context.Run(() => Task.Run(Read), readings =>
        {
            _busy = false;
            _read = true;
            _readings = readings;
            if (readings.Count > 0)
            {
                _history.Add(readings.Max(r => r.Celsius));
                if (_history.Count > 60) _history.RemoveAt(0);
            }
            Render();
        }, _ => _busy = false);
    }

    private List<TemperatureReading> Read()
    {
        var list = new List<TemperatureReading>();
        _query ??= new PerfQuery(Zones);
        if (_query.Collect())
        {
            int i = 0;
            foreach (var (_, kelvin) in _query.Read(Zones))
            {
                double c = kelvin - 273.15;
                i++;
                if (Plausible(c)) list.Add(new(i == 1 ? T("System", "Sistem") : T($"System {i}", $"Sistem {i}"), c));
            }
        }
        list.AddRange(Nvidia());
        return list;
    }

    /// <summary>"NVIDIA GeForce RTX 4070, 52, 30" lines from nvidia-smi.</summary>
    public static List<TemperatureReading> ParseSmi(string output)
    {
        var list = new List<TemperatureReading>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var f = line.Split(',', StringSplitOptions.TrimEntries);
            if (f.Length >= 2 && double.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double c) && Plausible(c))
                list.Add(new(f[0], c, f.Length >= 3 && double.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double fan) ? fan : null));
        }
        return list;
    }

    private static List<TemperatureReading> Nvidia()
    {
        if (!OperatingSystem.IsWindows()) return [];
        if (!_lookedForSmi)
        {
            _lookedForSmi = true;
            _smi = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe"),
            }.FirstOrDefault(File.Exists);
        }
        if (_smi is null) return [];
        try
        {
            using var process = Process.Start(new ProcessStartInfo(_smi, "--query-gpu=name,temperature.gpu,fan.speed --format=csv,noheader,nounits")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            });
            if (process is null) return [];
            string output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(3000)) process.Kill();
            return ParseSmi(output);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return [];
        }
    }

    private string Degrees(double c) => Math.Round(Fahrenheit ? c * 9 / 5 + 32 : c).ToString(CultureInfo.CurrentCulture) + "°";

    private static string Tone(double c) => c >= 80 ? "bad" : c >= 60 ? "warn" : "good";

    private void Render()
    {
        var hottest = _readings.MaxBy(r => r.Celsius);
        string number = hottest is null ? "–" : Degrees(hottest.Celsius);
        string tone = hottest is null ? "dim" : Tone(hottest.Celsius);
        JsonObject view;
        double width;
        if (Context.Variant == "chart" && !Context.Globals.Compact && _history.Count > 1)
        {
            view = View.Button(View.OpenPanel, View.Row(8, View.Text(number, "body", tone), View.Spark(_history.Select(c => Math.Clamp((c - 20) / 80, 0, 1)), tone)));
            width = 120;
        }
        else
        {
            view = View.Button(View.OpenPanel, View.Column(0, View.Text(number, "body", tone), View.Text(hottest is null ? (_read ? T("No sensor", "Sensör yok") : "…") : Ui.Short(hottest.Name, 8), "caption", "dim")));
            width = Context.Globals.Compact ? 48 : 64;
        }
        var rows = _readings.Select(r => View.Row(10, View.Text(Ui.Short(r.Name, 28), "body"), View.Text(Degrees(r.Celsius), "body", Tone(r.Celsius)),
            r.FanPercent is { } fan ? View.Text(T($"fan {fan:0}%", $"fan %{fan:0}"), "caption", "dim") : null));
        var panel = Ui.Panel(8, new JsonObject?[]
            {
                Ui.Header(T("Temperatures", "Sıcaklıklar"), _read && _readings.Count == 0 ? T("Windows reports no sensor here without administrator rights", "Windows burada yönetici izni olmadan sensör bildirmiyor") : null),
            }
            .Concat(rows)
            .Append(_history.Count > 1 ? View.Spark(_history.Select(c => Math.Clamp((c - 20) / 80, 0, 1)), tone) : null)
            .Append(Ui.Chips([Ui.Chip("unit:c", "°C", !Fahrenheit), Ui.Chip("unit:f", "°F", Fahrenheit)])));
        Context.Show(view, width, panel);
    }
}
