using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace DockHub.Spike;

/// <summary>Command line: --measure &lt;file.json&gt; [--screenshots &lt;folder&gt;], --glass shaped|acrylic|accent|color, --no-reserve.</summary>
internal sealed class Options
{
    public string? MeasurePath { get; private init; }
    public string? ScreenshotDir { get; private init; }
    public GlassMode Glass { get; private init; } = GlassMode.Shaped;
    public bool Reserve { get; private init; } = true;

    public static Options Parse(string[] args)
    {
        string? Value(string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
        return new Options
        {
            MeasurePath = Value("--measure"),
            ScreenshotDir = Value("--screenshots"),
            Glass = Enum.TryParse<GlassMode>(Value("--glass"), ignoreCase: true, out var g) ? g : GlassMode.Shaped,
            Reserve = !args.Contains("--no-reserve"),
        };
    }
}

internal static class Program
{
    /// <summary>From Main: the part of the startup that is DockHub's own (the rest is the runtime starting).</summary>
    public static readonly Stopwatch SinceMain = Stopwatch.StartNew();
    public static Options Options { get; private set; } = new();

    [STAThread]
    private static void Main(string[] args)
    {
        Options = Options.Parse(args);
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(callback =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
    }

    /// <summary>Time since the process started (the OS's own start time).</summary>
    public static TimeSpan SinceProcessStart => DateTime.Now - Process.GetCurrentProcess().StartTime;
}
