using System.Diagnostics;
using System.Globalization;
using System.Windows.Threading;
using CustomDock.Core;

namespace CustomDock.Services;

/// <summary>
/// Keeps an eye on DockHub's own cost: a reading of processor time and memory every 30 seconds (the last 20 minutes are
/// kept), a summary in log.txt every half hour, and the figures shown under About in settings and in the diagnostics
/// report. Reading the process takes well under a millisecond, so watching costs nothing measurable itself.
/// </summary>
public static class PerfMonitor
{
    private const int Keep = 40;
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LogEvery = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan IdleAfter = TimeSpan.FromMinutes(1);
    private static readonly List<PerfSample> s_samples = new();
    private static DispatcherTimer? s_timer;
    private static DateTime s_lastLog = DateTime.UtcNow;
    private static long s_peakWorkingSet;

    public static IReadOnlyList<PerfSample> Samples => s_samples;

    public static void Start()
    {
        if (s_timer is not null) return;
        Sample();
        s_timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Every };
        s_timer.Tick += (_, _) => Sample();
        s_timer.Start();
    }

    public static void Stop()
    {
        if (s_timer is null) return;
        s_timer.Stop();
        s_timer = null;
        Sample();
        Log.Info("Performance at exit: " + Summary());
    }

    /// <summary>Reads the process now.</summary>
    public static PerfSample? Read()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            return new PerfSample(DateTime.UtcNow, process.TotalProcessorTime, process.WorkingSet64, process.PrivateMemorySize64,
                IdleMemory.IdleTime() >= IdleAfter);
        }
        catch
        {
            return null;
        }
    }

    private static void Sample()
    {
        if (Read() is not { } sample) return;
        s_samples.Add(sample);
        if (s_samples.Count > Keep) s_samples.RemoveAt(0);
        s_peakWorkingSet = Math.Max(s_peakWorkingSet, sample.WorkingSet);
        if (DateTime.UtcNow - s_lastLog < LogEvery) return;
        s_lastLog = DateTime.UtcNow;
        Log.Info("Performance: " + Summary());
    }

    public static double? AverageCpu(bool idleOnly = false) => PerfMath.AverageCpu(s_samples, Environment.ProcessorCount, idleOnly);

    public static PerfSample? Latest => s_samples.Count > 0 ? s_samples[^1] : null;

    /// <summary>One line for log.txt and the diagnostics report (not translated, like the rest of the log).</summary>
    public static string Summary()
    {
        var inv = CultureInfo.InvariantCulture;
        string startup = AppInfo.StartupTime is { } t ? string.Format(inv, "{0:0} ms to the first dock frame", t.TotalMilliseconds) : "dock not rendered yet";
        string cpu = AverageCpu() is { } c ? string.Format(inv, "{0:0.00}% CPU", c) : "CPU not measured yet";
        string idle = AverageCpu(idleOnly: true) is { } i ? string.Format(inv, ", {0:0.00}% while idle", i) : "";
        string memory = Latest is { } s
            ? string.Format(inv, "{0:0} MB working set (peak {1:0} MB), {2:0} MB private, {3:0} MB managed heap",
                PerfMath.Megabytes(s.WorkingSet), PerfMath.Megabytes(s_peakWorkingSet), PerfMath.Megabytes(s.PrivateBytes),
                PerfMath.Megabytes(GC.GetTotalMemory(false)))
            : "memory not measured yet";
        int minutes = s_samples.Count > 1 ? (int)Math.Round((s_samples[^1].AtUtc - s_samples[0].AtUtc).TotalMinutes) : 0;
        return $"{startup}; last {minutes} min: {cpu}{idle}; {memory}";
    }
}
