using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DockHub.Spike;

internal sealed class App : Application
{
    private DockWindow? _dock;
    private bool _controlResources;

    public static new App Current => (App)Application.Current;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Log.Write($"launched after {Program.SinceProcessStart.TotalMilliseconds:0} ms (Main +{Program.SinceMain.ElapsedMilliseconds} ms)");
        _dock = new DockWindow(Program.Options);
        _dock.Show();
        if (Program.Options.MeasurePath is { } path) _ = new Measurement(_dock, path, Program.Options.ScreenshotDir).RunAsync();
    }

    /// <summary>
    /// The WinUI control styles (menus need them) load on first use, not at startup: the dock itself draws with plain
    /// elements and its own colors, so the first frame doesn't wait for the styles.
    /// </summary>
    public void EnsureControlResources()
    {
        if (_controlResources) return;
        _controlResources = true;
        var started = System.Diagnostics.Stopwatch.StartNew();
        Resources.MergedDictionaries.Add(new XamlControlsResources());
        Log.Write($"control styles loaded in {started.ElapsedMilliseconds} ms");
    }
}
