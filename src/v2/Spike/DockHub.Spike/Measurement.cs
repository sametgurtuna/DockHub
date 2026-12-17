using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DockHub.Spike;

/// <summary>
/// --measure: a fixed, repeatable run for CI and for comparing machines. Startup, a screenshot of every glass over a
/// colorful background (with --screenshots), the widget process crashed and hung, ten idle seconds, then the report
/// is written and the dock exits.
/// </summary>
internal sealed class Measurement(DockWindow dock, string path, string? screenshotDir)
{
    public async Task RunAsync()
    {
        var result = new JsonObject();
        try
        {
            if (await Task.WhenAny(dock.FirstFrameShown, Task.Delay(TimeSpan.FromSeconds(20))) != dock.FirstFrameShown)
                result["warning"] = "no frame within 20 s";
            result["ownStartupMs"] = Program.SinceMain.ElapsedMilliseconds;
            await Task.Delay(1500);

            if (screenshotDir is not null)
            {
                Directory.CreateDirectory(screenshotDir);
                dock.ToggleTestBackground();
                await Task.Delay(1500);
                ShotScreen("screen");
                foreach (var mode in Enum.GetValues<GlassMode>())
                {
                    dock.SetGlass(mode);
                    await Task.Delay(1200);
                    Shot($"dock-{mode.ToString().ToLowerInvariant()}");
                }
                dock.SetGlass(GlassMode.Shaped);
                dock.SimulateHover(2);
                await Task.Delay(900);
                Shot("dock-shaped-magnified");
                dock.EndHover();
                await Task.Delay(800);
                dock.ToggleTestBackground();
            }

            dock.Widgets.Crash();
            await Until(() => dock.Widgets.RecoveryMs.ContainsKey("crash"), TimeSpan.FromSeconds(10));
            dock.Widgets.Hang();
            await Until(() => dock.Widgets.RecoveryMs.ContainsKey("hang"), TimeSpan.FromSeconds(10));
            await Task.Delay(1500);

            // Ten seconds of doing nothing: the dock should sleep. The widget process is measured over the same seconds.
            using var self = Process.GetCurrentProcess();
            using var widgets = dock.Widgets.ProcessId is int pid ? Process.GetProcessById(pid) : null;
            var cpu0 = self.TotalProcessorTime;
            var widgetCpu0 = widgets?.TotalProcessorTime ?? TimeSpan.Zero;
            int patches0 = dock.WidgetPatches, rebuilds0 = dock.WidgetRebuilds;
            var clock = Stopwatch.StartNew();
            await Task.Delay(10_000);
            self.Refresh();
            widgets?.Refresh();
            double seconds = clock.Elapsed.TotalSeconds;
            double cpuMs = (self.TotalProcessorTime - cpu0).TotalMilliseconds;
            result["idleCpuPercent"] = Math.Round(100 * cpuMs / 1000 / seconds / Environment.ProcessorCount, 2);
            result["idleCpuMsPerSecond"] = Math.Round(cpuMs / seconds, 1);
            if (widgets is not null)
                result["widgetIdleCpuMsPerSecond"] = Math.Round((widgets.TotalProcessorTime - widgetCpu0).TotalMilliseconds / seconds, 1);
            result["idleWidgetPatches"] = dock.WidgetPatches - patches0;
            result["idleWidgetRebuilds"] = dock.WidgetRebuilds - rebuilds0;
            result["processors"] = Environment.ProcessorCount;

            foreach (var (key, value) in dock.Report()) result[key] = value?.DeepClone();
        }
        catch (Exception e)
        {
            result["error"] = e.ToString();
        }
        await File.WriteAllTextAsync(path, result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        dock.Exit();
    }

    /// <summary>The whole primary screen: shows where the dock, the taskbar and the test background ended up.</summary>
    private void ShotScreen(string name)
    {
        var b = Microsoft.UI.Windowing.DisplayArea.Primary.OuterBounds;
        Save(name, new Native.RECT { Left = b.X, Top = b.Y, Right = b.X + b.Width, Bottom = b.Y + b.Height });
    }

    private void Shot(string name)
    {
        var w = dock.WindowRect;
        var screen = Microsoft.UI.Windowing.DisplayArea.Primary.OuterBounds;
        int width = (int)Math.Min(1200 * dock.Scale, screen.Width);
        int height = (int)Math.Min(260 * dock.Scale, screen.Height);
        int centerX = w.X + w.Width / 2;
        int bottom = Math.Min(w.Y + w.Height + (int)(12 * dock.Scale), screen.Y + screen.Height);
        int left = Math.Clamp(centerX - width / 2, screen.X, screen.X + screen.Width - width);
        Save(name, new Native.RECT { Left = left, Right = left + width, Bottom = bottom, Top = bottom - height });
    }

    private void Save(string name, Native.RECT rect)
    {
        if (screenshotDir is null) return;
        try
        {
            var pixels = Native.CaptureScreen(rect);
            Png.Write(Path.Combine(screenshotDir, name + ".png"), pixels, rect.Width, rect.Height);
            Log.Write("screenshot " + name);
        }
        catch (Exception e)
        {
            Log.Write($"screenshot {name} failed: {e.Message}");
        }
    }

    private static async Task Until(Func<bool> done, TimeSpan limit)
    {
        var clock = Stopwatch.StartNew();
        while (!done() && clock.Elapsed < limit) await Task.Delay(100);
    }
}
