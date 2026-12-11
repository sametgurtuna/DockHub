using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using CustomDock.Core;

namespace CustomDock.Services;

/// <summary>
/// "DockHub.exe --measure-startup result.json": the repeatable measurement CI runs. After the first dock frame it
/// waits ten seconds (the services that start late have started by then), reads the process again and writes the
/// startup time, the processor use over those seconds and the memory to the file, then quits cleanly.
/// </summary>
internal static class StartupMeasurement
{
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(10);

    public static void Run(Dispatcher dispatcher, string file, TimeSpan sinceProcessStart, TimeSpan ownStartup, Action exit)
    {
        var before = PerfMonitor.Read();
        var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = Settle };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var after = PerfMonitor.Read();
            var result = new Dictionary<string, object?>
            {
                ["version"] = AppInfo.Version,
                ["startupMs"] = Math.Round(sinceProcessStart.TotalMilliseconds),
                ["ownStartupMs"] = Math.Round(ownStartup.TotalMilliseconds),
                ["cpuPercentAfterStartup"] = before is { } b && after is { } a
                    ? Math.Round(PerfMath.CpuPercent(b, a, Environment.ProcessorCount), 3) : null,
                ["workingSetMb"] = after is { } s ? Math.Round(PerfMath.Megabytes(s.WorkingSet), 1) : null,
                ["privateMb"] = after is { } p ? Math.Round(PerfMath.Megabytes(p.PrivateBytes), 1) : null,
                ["services"] = AppServices.CreatedServices().ToArray(),
            };
            try
            {
                File.WriteAllText(file, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
                Log.Info("Startup measurement written to " + file);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not write the startup measurement");
            }
            exit();
        };
        timer.Start();
    }
}
