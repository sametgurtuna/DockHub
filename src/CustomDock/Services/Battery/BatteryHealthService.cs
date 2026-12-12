using System.Diagnostics;
using System.Management;
using System.Windows.Threading;
using CustomDock.Core;
using Forms = System.Windows.Forms;

namespace CustomDock.Services;

/// <summary>
/// Keeps the laptop's charge level every ten minutes while DockHub runs (on this PC only, in
/// data\battery-history.json, for 30 days) and reads the battery's health from WMI and Windows' battery report, for
/// the battery health report.
/// </summary>
public static class BatteryHealthService
{
    private const string StoreName = "battery-history";
    private static readonly TimeSpan SampleInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ReportTimeout = TimeSpan.FromSeconds(20);

    private static DispatcherTimer? s_timer;
    private static List<BatterySample>? s_samples;

    public static bool HasBattery
    {
        get
        {
            var status = Forms.SystemInformation.PowerStatus.BatteryChargeStatus;
            return status != Forms.BatteryChargeStatus.NoSystemBattery && status != Forms.BatteryChargeStatus.Unknown;
        }
    }

    /// <summary>Starts recording on PCs with a battery.</summary>
    public static void Start()
    {
        if (s_timer is not null || !HasBattery) return;
        s_timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = SampleInterval };
        s_timer.Tick += (_, _) => Record();
        s_timer.Start();
        Microsoft.Win32.SystemEvents.PowerModeChanged += (_, e) =>
        {
            // The charger going in or out is a point worth having on the chart.
            if (e.Mode == Microsoft.Win32.PowerModes.StatusChange) Record();
        };
        Record();
    }

    /// <summary>The recorded levels of the last 30 days, oldest first.</summary>
    public static IReadOnlyList<BatterySample> Samples => Load();

    private static List<BatterySample> Load()
    {
        if (s_samples is not null) return s_samples;
        var store = JsonStore.LoadData<Store>(StoreName);
        s_samples = BatteryHealth.Prune(store.Samples.Select(s => new BatterySample(
            DateTimeOffset.FromUnixTimeSeconds(s.T).LocalDateTime, s.P, s.C)), DateTime.Now);
        return s_samples;
    }

    private static void Record()
    {
        try
        {
            var status = Forms.SystemInformation.PowerStatus;
            if (status.BatteryLifePercent is < 0 or > 1) return;
            var samples = Load();
            samples.Add(new BatterySample(DateTime.Now, (int)Math.Round(status.BatteryLifePercent * 100),
                status.PowerLineStatus == Forms.PowerLineStatus.Online));
            s_samples = BatteryHealth.Prune(samples, DateTime.Now);
            JsonStore.SaveData(StoreName, new Store
            {
                Samples = s_samples.Select(s => new StoredSample
                {
                    T = new DateTimeOffset(s.Time).ToUnixTimeSeconds(), P = s.Percent, C = s.Charging,
                }).ToList(),
            });
        }
        catch (Exception ex)
        {
            Log.Warn($"Battery history: {ex.Message}");
        }
    }

    /// <summary>
    /// The battery's health: Windows' battery report (capacity history and the last 30 days of use) with WMI's values
    /// where the report has none, and DockHub's own samples added to the charge levels.
    /// </summary>
    public static async Task<BatteryReport> ReadAsync()
    {
        var report = await Task.Run(() => ReadPowercfg().Merge(ReadWmi())).ConfigureAwait(true);
        return report with { Usage = BatteryHealth.Combine(Load(), report.Usage, DateTime.Now) };
    }

    private static BatteryReport ReadPowercfg()
    {
        string path = Path.Combine(Path.GetTempPath(), $"DockHub-battery-{Environment.ProcessId}.xml");
        try
        {
            var info = new ProcessStartInfo("powercfg.exe", $"/batteryreport /xml /duration {BatteryHealth.HistoryDays} /output \"{path}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var process = Process.Start(info);
            if (process is null) return BatteryReport.Empty;
            _ = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(ReportTimeout))
            {
                try { process.Kill(); } catch { /* already gone */ }
                return BatteryReport.Empty;
            }
            return File.Exists(path) ? BatteryHealth.ParseReport(File.ReadAllText(path)) : BatteryReport.Empty;
        }
        catch (Exception ex)
        {
            Log.Warn($"Battery report: {ex.Message}");
            return BatteryReport.Empty;
        }
        finally
        {
            try { File.Delete(path); } catch { /* best effort */ }
        }
    }

    private static BatteryReport ReadWmi()
    {
        long? First(string query, string property)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(@"root\WMI", query);
                foreach (ManagementBaseObject item in searcher.Get())
                {
                    using (item)
                    {
                        if (item[property] is { } value) return Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
                    }
                }
            }
            catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or InvalidCastException or FormatException or OverflowException)
            {
                // Not every battery driver offers every class.
            }
            return null;
        }

        long? design = First("SELECT DesignedCapacity FROM BatteryStaticData", "DesignedCapacity");
        long? full = First("SELECT FullChargedCapacity FROM BatteryFullChargedCapacity", "FullChargedCapacity");
        long? cycles = First("SELECT CycleCount FROM BatteryCycleCount", "CycleCount");
        return BatteryReport.Empty with
        {
            DesignCapacity = design,
            FullChargeCapacity = full,
            CycleCount = cycles is { } c and >= 0 and <= int.MaxValue ? (int)c : null,
        };
    }

    private sealed class Store
    {
        public List<StoredSample> Samples { get; set; } = new();
    }

    // Short names: 30 days of samples every ten minutes are a few thousand of these.
    private sealed class StoredSample
    {
        public long T { get; set; }
        public int P { get; set; }
        public bool C { get; set; }
    }
}
