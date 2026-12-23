using System.Diagnostics;
using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;
using DockHub.Platform;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace DockHub;

/// <summary>
/// Command line: --exit (closes the running DockHub, 1.x or 2.0), --restore-taskbar (shows the Windows taskbar and
/// ends; the uninstaller runs it), --measure &lt;file.json&gt; [--screenshots &lt;folder&gt;]
/// [--quick] (a fixed test run that writes a report and exits), --glass shaped|acrylic|accent|color (this run only).
/// --install-widget &lt;file.dockwidget&gt; (Explorer runs it: the running DockHub asks before installing).
/// DOCKHUB_HOME points at another settings folder (tests, CI).
/// </summary>
internal sealed class Options
{
    public bool Exit { get; private init; }
    public bool RestoreTaskbar { get; private init; }
    public string? MeasurePath { get; private init; }
    public string? ScreenshotDir { get; private init; }
    public bool Quick { get; private init; }

    /// <summary>Measurement: only this half of the tour, "shell" or "features" (both without it).</summary>
    public string? Part { get; private init; }
    public GlassKind? Glass { get; private init; }
    public string? InstallWidget { get; private init; }

    public static Options Parse(string[] args)
    {
        string? Value(string name)
        {
            int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
        bool Has(string name) => args.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return new Options
        {
            Exit = Has("--exit"),
            RestoreTaskbar = Has("--restore-taskbar"),
            MeasurePath = Value("--measure"),
            ScreenshotDir = Value("--screenshots"),
            Quick = Has("--quick"),
            Part = Value("--part"),
            InstallWidget = Value("--install-widget"),
            Glass = Enum.TryParse<GlassKind>(Value("--glass"), ignoreCase: true, out var g) ? g : null,
        };
    }
}

internal static class Program
{
    /// <summary>From Main: the part of the startup that is DockHub's own (the rest is the runtime starting).</summary>
    public static readonly Stopwatch SinceMain = Stopwatch.StartNew();

    public static Options Options { get; private set; } = new();
    public static SettingsPaths Paths { get; private set; } = null!;
    public static SessionFile Session { get; private set; } = null!;
    public static SingleInstance Instance { get; private set; } = null!;

    public static TimeSpan SinceProcessStart => DateTime.Now - Process.GetCurrentProcess().StartTime;

    [STAThread]
    private static int Main(string[] args)
    {
        Options = Options.Parse(args);
        Paths = SettingsPaths.FromEnvironment();
        Log.WriteTo(Paths.Logs);
        Log.Info($"DockHub {typeof(Program).Assembly.GetName().Version} on Windows {Environment.OSVersion.Version}, settings in {Paths.Root}");

        if (Options.RestoreTaskbar)
        {
            Taskbar.ForceShow(new SessionFile(Paths.Session));
            return 0;
        }

        using var instance = new SingleInstance();
        Instance = instance;
        if (Options.Exit)
        {
            if (!instance.TryAcquire())
            {
                SingleInstance.SignalExit();
                instance.WaitForExit(TimeSpan.FromSeconds(15));
            }
            return 0;
        }
        // Left for the DockHub that runs, or for this one once it is up.
        if (Options.InstallWidget is { } package) Web.WebWidgetService.HandOver(Paths, package);
        if (!instance.TryAcquire(Options.MeasurePath is null ? TimeSpan.Zero : TimeSpan.FromSeconds(5)))
        {
            // Another DockHub (1.x or 2.0) runs: it is told the user started it again, and this one ends.
            Log.Info("another DockHub is running");
            SingleInstance.SignalActivate();
            return 3;
        }

        Session = new SessionFile(Paths.Session);
        // Before anything else: a DockHub that died with the taskbar hidden gets it back now.
        Taskbar.RecoverFromLastSession(Session);
        if (Session.LastEndedUnexpectedly) Log.Warn("the last session ended unexpectedly");

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Error("crash", e.ExceptionObject as Exception);
            AppHost.Current?.Emergency();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => AppHost.Current?.Emergency();
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("unobserved task error", e.Exception);
            e.SetObserved();
        };

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(callback =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App();
        });

        AppHost.Current?.Emergency();
        Log.Info("exited");
        return 0;
    }
}
