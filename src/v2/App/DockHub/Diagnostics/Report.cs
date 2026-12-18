using System.Diagnostics;
using System.Text.Json.Nodes;
using DockHub.Core.Diagnostics;

namespace DockHub.Diagnostics;

/// <summary>Everything DockHub knows about how it runs: what "Copy report" puts on the clipboard and --measure writes.</summary>
internal static class Report
{
    private static readonly CpuSampler Cpu = new();

    public static JsonObject Build(AppHost host)
    {
        var dock = host.Dock;
        using var self = Process.GetCurrentProcess();
        double? widgetMemory = null;
        if (host.Widgets.ProcessId is int pid)
        {
            try
            {
                using var widgets = Process.GetProcessById(pid);
                widgetMemory = Mb(widgets.WorkingSet64);
            }
            catch (ArgumentException) { }
        }

        var recovery = new JsonObject();
        foreach (var (kind, ms) in host.Widgets.RecoveryMs) recovery[kind] = Math.Round(ms);
        var items = new JsonArray();
        foreach (var item in dock.Items) items.Add(item.ToString());
        var log = new JsonArray();
        foreach (string line in Log.Snapshot().TakeLast(80)) log.Add(line);
        var load = host.Load;

        return new JsonObject
        {
            ["version"] = typeof(Report).Assembly.GetName().Version?.ToString(),
            ["windows"] = Environment.OSVersion.Version.ToString(),
            ["dpiScale"] = dock.DpiScale,
            ["glass"] = host.Glass.ToString(),
            ["glassStatus"] = dock.GlassStatus,
            ["theme"] = dock.IsDark ? "dark" : "light",
            ["edge"] = host.Shared.Edge.ToString(),
            ["size"] = host.Shared.Size.ToString(),
            ["taskbarHidden"] = host.Taskbar.IsHidden,
            ["dockHidden"] = dock.Hidden,
            ["display"] = dock.DisplayDevice ?? "primary",
            ["appBar"] = dock.Reserving ? dock.ReservedRect.ToString() : "off",
            ["window"] = $"{dock.WindowRect.X},{dock.WindowRect.Y} {dock.WindowRect.Width}x{dock.WindowRect.Height}",
            ["items"] = items,
            ["runningApps"] = new JsonArray([.. dock.RunningSummary().Select(s => (JsonNode)s)]),
            ["firstRun"] = load.FirstRun,
            ["migrated"] = load.Migrated,
            ["backup"] = load.Backup is { } b ? Path.GetFileName(b) : null,
            ["firstFrameMs"] = dock.FirstFrame is { } f ? Math.Round(f.TotalMilliseconds) : null,
            ["workingSetMb"] = Mb(self.WorkingSet64),
            ["privateMb"] = Mb(self.PrivateMemorySize64),
            ["widgetProcessMb"] = widgetMemory,
            ["widgetTypes"] = new JsonArray([.. host.Widgets.Types.Order().Select(t => (JsonNode)t)]),
            ["widgetState"] = host.Widgets.State.ToString(),
            ["cpuPercentLastMinute"] = Cpu.LastMinute(),
            ["powerSaving"] = host.PowerProfile.Saving,
            ["onBattery"] = host.PowerState.OnBattery,
            ["animationFrames"] = dock.Frames.Count,
            ["frameAverageMs"] = Math.Round(dock.Frames.AverageMs, 1),
            ["frameWorstMs"] = Math.Round(dock.Frames.WorstMs, 1),
            ["framesOver25Ms"] = dock.Frames.Slow,
            ["widgetRestarts"] = host.Widgets.Restarts,
            ["widgetRecoveryMs"] = recovery,
            ["log"] = log,
        };
    }

    private static double Mb(long bytes) => Math.Round(bytes / 1048576.0, 1);
}

/// <summary>DockHub's CPU use, sampled every ten seconds (one cheap wake-up).</summary>
internal sealed class CpuSampler
{
    private readonly Queue<(DateTime At, TimeSpan Cpu)> _samples = new();
    private readonly Timer _timer;

    public CpuSampler()
    {
        Sample();
        _timer = new Timer(_ => Sample(), null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
    }

    private void Sample()
    {
        using var self = Process.GetCurrentProcess();
        lock (_samples)
        {
            _samples.Enqueue((DateTime.UtcNow, self.TotalProcessorTime));
            while (_samples.Count > 7) _samples.Dequeue();
        }
    }

    public double? LastMinute()
    {
        using var self = Process.GetCurrentProcess();
        lock (_samples)
        {
            if (_samples.Count == 0) return null;
            var (at, cpu) = _samples.Peek();
            double wall = (DateTime.UtcNow - at).TotalMilliseconds;
            if (wall < 1000) return null;
            return Math.Round(100 * (self.TotalProcessorTime - cpu).TotalMilliseconds / wall / Environment.ProcessorCount, 2);
        }
    }
}
