using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace DockHub.Spike;

/// <summary>The right-click menu with the tests, and the report the tester copies back.</summary>
internal sealed partial class DockWindow
{
    private TestBackground? _testBackground;
    private readonly CpuSampler _cpu = new();

    private void ShowMenu(Point at)
    {
        App.Current.EnsureControlResources();
        var menu = new MenuFlyout();

        var glass = new MenuFlyoutSubItem { Text = "Glass" };
        foreach (var mode in Enum.GetValues<GlassMode>())
        {
            var item = new RadioMenuFlyoutItem { Text = Label(mode), GroupName = "glass", IsChecked = mode == Mode };
            item.Click += (_, _) => SetGlass(mode);
            glass.Items.Add(item);
        }
        menu.Items.Add(glass);

        var reserve = new ToggleMenuFlyoutItem { Text = "Reserve screen space", IsChecked = Reserve };
        reserve.Click += (_, _) => SetReserve(!Reserve);
        menu.Items.Add(reserve);

        var background = new ToggleMenuFlyoutItem { Text = "Colorful test background", IsChecked = _testBackground is not null };
        background.Click += (_, _) => ToggleTestBackground();
        menu.Items.Add(background);

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Add an app", AddNextApp));
        menu.Items.Add(Item("Remove an app", RemoveLastApp));
        menu.Items.Add(Item("Hop while the UI thread is blocked", BounceWhileBlocked));

        var widgets = new MenuFlyoutSubItem { Text = "Widget process" };
        widgets.Items.Add(Item("Crash it", Widgets.Crash));
        widgets.Items.Add(Item("Hang it", Widgets.Hang));
        menu.Items.Add(widgets);

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Copy report", CopyReport));
        menu.Items.Add(Item("Exit", Exit));

        // A menu needs a window that can be active; the dock is made activatable only while it is open.
        _noActivate = false;
        Native.AddExStyle(Hwnd, 0, Native.WS_EX_NOACTIVATE);
        menu.Closed += (_, _) =>
        {
            _noActivate = true;
            Native.AddExStyle(Hwnd, Native.WS_EX_NOACTIVATE);
        };
        menu.ShowAt(_hitArea, new FlyoutShowOptions { Position = at, Placement = FlyoutPlacementMode.TopEdgeAlignedLeft });
    }

    private static MenuFlyoutItem Item(string text, Action action)
    {
        var item = new MenuFlyoutItem { Text = text };
        item.Click += (_, _) => action();
        return item;
    }

    private static string Label(GlassMode mode) => mode switch
    {
        GlassMode.Shaped => "Shaped glass (new)",
        GlassMode.Acrylic => "Acrylic (Windows App SDK)",
        GlassMode.Accent => "Blur like DockHub 1.x",
        _ => "Color only, no blur",
    };

    public void ToggleTestBackground()
    {
        if (_testBackground is null)
        {
            _testBackground = new TestBackground();
            _testBackground.Show();
        }
        else
        {
            _testBackground.Close();
            _testBackground = null;
        }
    }

    private void CopyReport()
    {
        var package = new DataPackage();
        package.SetText(Report().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Clipboard.SetContent(package);
        Log.Write("report copied");
    }

    /// <summary>Everything the spike knows: what the tester pastes back, and what --measure writes.</summary>
    public JsonObject Report()
    {
        var self = Process.GetCurrentProcess();
        double? widgetMemory = null;
        if (Widgets.ProcessId is int pid)
        {
            try { using var host = Process.GetProcessById(pid); widgetMemory = Mb(host.WorkingSet64); }
            catch (ArgumentException) { }
        }

        var recovery = new JsonObject();
        foreach (var (kind, ms) in Widgets.RecoveryMs) recovery[kind] = Math.Round(ms);
        var log = new JsonArray();
        foreach (string line in Log.Snapshot().TakeLast(60)) log.Add(line);

        return new JsonObject
        {
            ["windows"] = Environment.OSVersion.Version.ToString(),
            ["dpiScale"] = _scale,
            ["glass"] = Mode.ToString(),
            ["glassStatus"] = GlassStatus,
            ["reserve"] = Reserve,
            ["appBar"] = _appBar.Registered ? $"{_appBar.Rect.Left},{_appBar.Rect.Top},{_appBar.Rect.Right},{_appBar.Rect.Bottom}" : "off",
            ["window"] = $"{_windowRect.X},{_windowRect.Y} {_windowRect.Width}x{_windowRect.Height}",
            ["firstFrameMs"] = FirstFrame is { } f ? Math.Round(f.TotalMilliseconds) : null,
            ["workingSetMb"] = Mb(self.WorkingSet64),
            ["privateMb"] = Mb(self.PrivateMemorySize64),
            ["widgetProcessMb"] = widgetMemory,
            ["cpuPercentLastMinute"] = _cpu.LastMinute(),
            ["animationFrames"] = Frames.Count,
            ["frameAverageMs"] = Math.Round(Frames.AverageMs, 1),
            ["frameWorstMs"] = Math.Round(Frames.WorstMs, 1),
            ["framesOver25Ms"] = Frames.Slow,
            ["widgetRestarts"] = Widgets.Restarts,
            ["widgetRecoveryMs"] = recovery,
            ["log"] = log,
        };
    }

    private static double Mb(long bytes) => Math.Round(bytes / 1048576.0, 1);
}

/// <summary>The dock's CPU use, sampled every ten seconds (one cheap wake-up).</summary>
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
