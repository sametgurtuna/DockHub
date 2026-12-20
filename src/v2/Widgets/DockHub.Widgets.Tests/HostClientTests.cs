using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using DockHub.Core.Hosting;

namespace DockHub.Widgets.Tests;

/// <summary>The dock's client and the real widget process, end to end, as on Windows (here through "dotnet exec").</summary>
public class HostClientTests
{
    private static ProcessStartInfo StartInfo(string pipe)
    {
        var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true };
        foreach (string arg in new[] { "exec", Path.Combine(AppContext.BaseDirectory, "DockHub.WidgetHost.dll"), "--pipe", pipe, "--parent", Environment.ProcessId.ToString() })
            info.ArgumentList.Add(arg);
        return info;
    }

    private sealed class Session : IDisposable
    {
        public readonly ConcurrentQueue<HostEvent> Events = new();
        public readonly WidgetHostClient Client = new(StartInfo);

        public Session(params WidgetInstance[] more)
        {
            Client.Event += Events.Enqueue;
            Client.Run([new WidgetInstance("clock", "clock", null, null), new WidgetInstance("cpu", "system", "bars", null), .. more], new JsonObject { ["timeFormat"] = "TwentyFourHour" }, false);
            Client.Start();
        }

        public bool WaitFor(Func<HostEvent, bool> match, TimeSpan limit)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < limit)
            {
                if (Events.Any(match)) return true;
                Thread.Sleep(50);
            }
            return false;
        }

        public void Dispose() => Client.Dispose();
    }

    [Fact]
    public void Widgets_come_up_from_the_real_process()
    {
        using var s = new Session();
        Assert.True(s.WaitFor(e => e is WidgetViewEvent { Id: "clock" }, TimeSpan.FromSeconds(20)), "no clock view");
        Assert.True(s.WaitFor(e => e is WidgetViewEvent { Id: "cpu" }, TimeSpan.FromSeconds(5)), "no cpu view");
        Assert.Equal(HostState.Running, s.Client.State);
        Assert.NotNull(s.Client.ProcessId);
    }

    [Fact]
    public void Widgets_of_types_the_host_lacks_are_never_sent()
    {
        // A widget type this host doesn't have (a newer DockHub wrote it): it stays in config.json, the host never hears of it.
        using var s = new Session(new WidgetInstance("w1", "hologram", "big", new JsonObject { ["size"] = 3 }));
        Assert.True(s.WaitFor(e => e is WidgetViewEvent { Id: "clock" }, TimeSpan.FromSeconds(20)), "no clock view");
        Thread.Sleep(500);
        Assert.Contains("clock", s.Client.Types);
        Assert.Contains("system", s.Client.Types);
        Assert.Equal("digital", s.Client.VariantsOf("clock")[0]);
        Assert.Contains("bars", s.Client.VariantsOf("system"));
        Assert.DoesNotContain(s.Events, e => e is WidgetErrorEvent { Id: "w1" } or WidgetViewEvent { Id: "w1" });
        Assert.Empty(s.Client.Quarantined);
    }

    [Fact]
    public void A_crashed_process_is_replaced_and_the_widgets_come_back()
    {
        using var s = new Session();
        Assert.True(s.WaitFor(e => e is WidgetViewEvent, TimeSpan.FromSeconds(20)));
        int? first = s.Client.ProcessId;
        s.Client.Fault("crash");
        Assert.True(s.WaitFor(_ => s.Client.RecoveryMs.ContainsKey("crash"), TimeSpan.FromSeconds(20)), "widgets did not come back");
        Assert.Equal(1, s.Client.Restarts);
        Assert.NotEqual(first, s.Client.ProcessId);
    }

    [Fact]
    public void A_hung_widget_thread_is_named_and_the_process_replaced()
    {
        using var s = new Session();
        Assert.True(s.WaitFor(e => e is WidgetViewEvent, TimeSpan.FromSeconds(20)));
        s.Client.Fault("hang");
        Assert.True(s.WaitFor(e => e is WidgetErrorEvent { Id: "hang-test" }, TimeSpan.FromSeconds(20)), "the stuck owner was not named");
        Assert.True(s.WaitFor(_ => s.Client.RecoveryMs.ContainsKey("hang"), TimeSpan.FromSeconds(20)), "widgets did not come back");
        Assert.InRange(s.Client.RecoveryMs["hang"], 1500, 8000);
    }

    [Fact]
    public void Pressing_a_widget_reaches_it_and_saved_settings_come_back()
    {
        using var s = new Session();
        Assert.True(s.WaitFor(e => e is WidgetViewEvent { Id: "clock" }, TimeSpan.FromSeconds(20)));
        s.Client.Press("clock", "seconds");
        Assert.True(s.WaitFor(e => e is WidgetSaveEvent { Id: "clock" } save && save.Settings["seconds"]!.GetValue<bool>(), TimeSpan.FromSeconds(5)));
    }
}
