using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Protocol;
using DockHub.Core.Settings;
using DockHub.Widgets.BuiltIn;
using DockHub.Widgets.Runtime;

namespace DockHub.Widgets.Tests;

public class WidgetRunnerTests
{
    private sealed class Probe : Widget
    {
        public static int Starts;

        public override void Start()
        {
            Interlocked.Increment(ref Starts);
            Context.Show(View.Text(Context.Settings.GetString("label") ?? "probe"), 60);
        }

        public override void OnAction(string action)
        {
            if (action == "throw") throw new InvalidOperationException("boom");
            if (action == "bad-view") Context.Show(new JsonObject { ["k"] = "video" }, 60);
            if (action == "save")
            {
                Context.Settings["count"] = Context.Settings.GetInt("count", 0) + 1;
                Context.SaveSettings();
            }
            if (action == "same") Context.Show(View.Text(Context.Settings.GetString("label") ?? "probe"), 60);
        }
    }

    private sealed class Ticking : Widget
    {
        private int _ticks;

        public override void Start() => Context.Every(TimeSpan.FromMilliseconds(100), () => Context.Show(View.Text((++_ticks).ToString(CultureInfo.InvariantCulture)), 40));
    }

    private static readonly IReadOnlyList<WidgetKind> Kinds =
    [
        new("probe", "Probe", ["one", "two"], () => new Probe()),
        new("ticking", "Ticking", ["only"], () => new Ticking()),
        .. WidgetCatalog.BuiltIn,
    ];

    private sealed class Harness : IDisposable
    {
        public readonly ConcurrentQueue<JsonObject> Sent = new();
        public readonly WidgetRunner Runner;

        public Harness() => Runner = new WidgetRunner(Sent.Enqueue, Kinds);

        public void Run(params (string Id, string Type, JsonObject? Settings)[] instances)
        {
            var list = new JsonArray();
            foreach (var (id, type, settings) in instances)
                list.Add(new JsonObject { ["id"] = id, ["type"] = type, ["settings"] = settings?.DeepClone() });
            Runner.Handle(WidgetProtocol.Message(WidgetProtocol.Run, m => m["instances"] = list));
            Runner.Drain();
        }

        public void Act(string id, string action)
        {
            Runner.Handle(WidgetProtocol.Message(WidgetProtocol.Action, m => { m["id"] = id; m["action"] = action; }));
            Runner.Drain();
        }

        public List<JsonObject> Of(string type) => Sent.Where(m => WidgetProtocol.TypeOf(m) == type).ToList();

        public void Dispose() => Runner.Dispose();
    }

    [Fact]
    public void The_clock_runs_its_seconds_only_while_its_panel_is_open()
    {
        using var h = new Harness();
        h.Run(("c", "clock", null));
        string Panel() => h.Of(WidgetProtocol.View).Last()["panel"]!.ToJsonString();
        string closed = Panel();
        h.Act("c", DockHub.Core.Protocol.View.PanelOpened);
        string open = Panel();
        h.Act("c", DockHub.Core.Protocol.View.PanelClosed);
        Assert.True(open.Count(c => c == ':') > closed.Count(c => c == ':'), open);
        Assert.Equal(closed.Count(c => c == ':'), Panel().Count(c => c == ':'));
    }

    [Fact]
    public void The_daily_facts_are_the_open_todos_and_todays_reminders()
    {
        var now = new DateTime(2026, 12, 24, 9, 0, 0);
        var reminders = (JsonObject)JsonNode.Parse("""{"items":[{"id":"a","text":"Call mom","due":"2026-12-24T18:30:00"},{"id":"b","text":"Over","due":"2026-12-24T08:00:00"},{"id":"c","text":"Later","due":"2026-12-25T10:00:00"}]}""")!;
        Assert.Equal(new[] { "18:30 Call mom" }, DailyFacts.Reminders(reminders, now));
        Assert.Equal(new[] { "Buy milk" }, DailyFacts.Todos((JsonObject)JsonNode.Parse("""{"items":[{"id":"1","text":" Buy milk "},{"id":"2","text":" "}]}""")!));
        var entries = new[]
        {
            new CalendarEntry("Standup", now.AddHours(1), now.AddHours(2), false, null, null),
            new CalendarEntry("Holiday", now.Date.AddDays(-1), now.Date.AddDays(1), true, null, null),
            new CalendarEntry("Tomorrow", now.AddDays(1), now.AddDays(1), false, null, null),
        };
        Assert.Equal(new[] { "10:00 Standup", "Holiday" }, DailyFacts.Today(entries, now));
    }

    [Fact]
    public void The_assistant_adds_a_reminder_and_takes_it_back()
    {
        using var h = new Harness();
        h.Run(("rem", "reminders", null));
        void Input(string action, string text)
        {
            h.Runner.Handle(WidgetProtocol.Message(WidgetProtocol.Action, m => { m["id"] = "rem"; m["action"] = action; m["text"] = text; }));
            h.Runner.Drain();
        }
        string Shown() => h.Of(WidgetProtocol.View).Last().ToJsonString();
        Input("add-at:helper", "2099-01-02T18:30|Call the dentist");
        Assert.Contains("Call the dentist", Shown());
        Input("add-at:bad", "soon|Nothing");
        Assert.DoesNotContain("Nothing\"", Shown());
        h.Act("rem", "remove:helper");
        Assert.DoesNotContain("Call the dentist", Shown());
    }

    [Fact]
    public async Task The_host_answers_what_its_widgets_know()
    {
        using var h = new Harness();
        h.Run(("facts-todo", "todo", null));
        h.Runner.Handle(WidgetProtocol.Message(WidgetProtocol.Action, m => { m["id"] = "facts-todo"; m["action"] = "add"; m["text"] = "Buy milk"; }));
        h.Runner.Handle(WidgetProtocol.Message(WidgetProtocol.Facts, m => m["news"] = false));
        for (int i = 0; i < 100 && h.Of(WidgetProtocol.Facts).Count == 0; i++) await Task.Delay(50);
        var facts = Assert.Single(h.Of(WidgetProtocol.Facts));
        Assert.Equal("Buy milk", Assert.Single(facts["todos"]!.AsArray())!.GetValue<string>());
        Assert.Null(facts["weather"]);
    }

    [Fact]
    public void A_pet_makes_a_sound_only_when_asked_to()
    {
        using var h = new Harness();
        h.Run(("quiet", "pet", null), ("loud", "pet", new JsonObject { ["sound"] = true, ["kind"] = "dog" }));
        h.Act("quiet", "pet");
        h.Act("loud", "pet");
        var state = Assert.Single(h.Of(WidgetProtocol.State));
        Assert.Equal(("loud", "sound:dog"), (state["id"]!.GetValue<string>(), state["name"]!.GetValue<string>()));
    }

    [Fact]
    public void Hello_names_the_protocol_and_the_types()
    {
        using var h = new Harness();
        var hello = h.Runner.Hello();
        Assert.Equal(WidgetProtocol.Version, hello["v"]!.GetValue<int>());
        Assert.Contains("clock", hello["types"]!.AsArray().Select(t => t!.GetValue<string>()));
    }

    [Fact]
    public void Running_widgets_send_their_views()
    {
        using var h = new Harness();
        h.Run(("a", "probe", new JsonObject { ["label"] = "A" }), ("b", "probe", null));
        var views = h.Of(WidgetProtocol.View);
        Assert.Equal(2, views.Count);
        Assert.Contains(views, v => v["id"]!.GetValue<string>() == "a" && v["root"]!["text"]!.GetValue<string>() == "A");
    }

    [Fact]
    public void Running_the_same_list_again_restarts_nothing_and_changes_restart_only_what_changed()
    {
        using var h = new Harness();
        Probe.Starts = 0;
        h.Run(("a", "probe", null), ("b", "probe", null));
        h.Run(("a", "probe", null), ("b", "probe", null));
        Assert.Equal(2, Probe.Starts);
        h.Run(("a", "probe", new JsonObject { ["label"] = "new" }), ("b", "probe", null));
        Assert.Equal(3, Probe.Starts);
    }

    [Fact]
    public void A_widget_that_throws_is_reported_and_the_others_go_on()
    {
        using var h = new Harness();
        h.Run(("bad", "probe", null), ("good", "probe", null));
        h.Act("bad", "throw");
        var error = Assert.Single(h.Of(WidgetProtocol.Error));
        Assert.Equal("bad", error["id"]!.GetValue<string>());
        Assert.Contains("boom", error["message"]!.GetValue<string>());
        Assert.Null(error["disabled"]);

        h.Act("good", "save");
        Assert.Single(h.Of(WidgetProtocol.Save));
    }

    [Fact]
    public void A_widget_stops_after_three_errors()
    {
        using var h = new Harness();
        h.Run(("bad", "probe", null));
        for (int i = 0; i < 5; i++) h.Act("bad", "throw");
        var errors = h.Of(WidgetProtocol.Error);
        Assert.Equal(WidgetRunner.MaxErrors, errors.Count);
        Assert.True(errors[^1]["disabled"]!.GetValue<bool>());
    }

    [Fact]
    public void A_bad_view_counts_as_an_error()
    {
        using var h = new Harness();
        h.Run(("a", "probe", null));
        h.Act("a", "bad-view");
        Assert.Contains("unknown node kind", Assert.Single(h.Of(WidgetProtocol.Error))["message"]!.GetValue<string>());
    }

    [Fact]
    public void The_same_view_is_not_sent_twice()
    {
        using var h = new Harness();
        h.Run(("a", "probe", null));
        h.Act("a", "same");
        h.Act("a", "same");
        Assert.Single(h.Of(WidgetProtocol.View));
    }

    [Fact]
    public void Saved_settings_go_back_to_the_dock()
    {
        using var h = new Harness();
        h.Run(("a", "probe", new JsonObject { ["count"] = 4 }));
        h.Act("a", "save");
        var save = Assert.Single(h.Of(WidgetProtocol.Save));
        Assert.Equal(5, save["settings"]!["count"]!.GetValue<int>());
    }

    [Fact]
    public void Settings_a_widget_saved_and_the_dock_sends_back_restart_nothing()
    {
        using var h = new Harness();
        h.Run(("p", "probe", new JsonObject { ["label"] = "x" }));
        int starts = Probe.Starts;
        h.Act("p", "save");
        var saved = (JsonObject)h.Of(WidgetProtocol.Save).Last()["settings"]!;
        h.Run(("p", "probe", saved));
        Assert.Equal(starts, Probe.Starts);
        h.Run(("p", "probe", new JsonObject { ["label"] = "y" }));
        Assert.Equal(starts + 1, Probe.Starts);
    }

    [Fact]
    public void Unknown_types_are_refused_for_good()
    {
        using var h = new Harness();
        h.Run(("w", "hologram", null));
        var error = Assert.Single(h.Of(WidgetProtocol.Error));
        Assert.True(error["disabled"]!.GetValue<bool>());
    }

    [Fact]
    public void Removed_widgets_stop_ticking()
    {
        using var h = new Harness();
        h.Run(("t", "ticking", null));
        // Waits for two ticks (timers come late on a busy machine), then removes the widget.
        var until = DateTime.UtcNow.AddSeconds(5);
        while (h.Of(WidgetProtocol.View).Count < 2 && DateTime.UtcNow < until) Thread.Sleep(20);
        Assert.True(h.Of(WidgetProtocol.View).Count >= 2);
        h.Run();
        Assert.Empty(h.Runner.PeriodsOf("t"));
        int count = h.Of(WidgetProtocol.View).Count;
        Thread.Sleep(400);
        Assert.Equal(count, h.Of(WidgetProtocol.View).Count);
    }

    [Fact]
    public void Power_saving_slows_ticks_down()
    {
        using var h = new Harness();
        h.Run(("t", "ticking", null));
        Assert.Equal([TimeSpan.FromMilliseconds(100)], h.Runner.PeriodsOf("t"));

        h.Runner.Handle(WidgetProtocol.Message(WidgetProtocol.Power, m => m["saving"] = true));
        Assert.Equal([TimeSpan.FromMilliseconds(300)], h.Runner.PeriodsOf("t"));
        // Timers can only come late on a busy machine, never early: at most 5 ticks in 1.2 s at 300 ms.
        int before = h.Of(WidgetProtocol.View).Count;
        Thread.Sleep(1200);
        Assert.InRange(h.Of(WidgetProtocol.View).Count - before, 0, 5);

        h.Runner.Handle(WidgetProtocol.Message(WidgetProtocol.Power, m => m["saving"] = false));
        Assert.Equal([TimeSpan.FromMilliseconds(100)], h.Runner.PeriodsOf("t"));
    }

    [Fact]
    public void A_stuck_widget_thread_is_seen_with_its_owner()
    {
        using var h = new Harness();
        Assert.Null(h.Runner.Busy);
        h.Runner.Hang();
        Thread.Sleep(200);
        var busy = h.Runner.Busy;
        Assert.NotNull(busy);
        Assert.Equal("hang-test", busy!.Value.Owner);
        Assert.True(busy.Value.For > TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public void The_built_in_widgets_render_valid_views()
    {
        using var h = new Harness();
        h.Run(("c1", "clock", null), ("c2", "clock", new JsonObject { ["seconds"] = true }), ("s", "system", null));
        foreach (string variant in new[] { "analog", "calendar" })
        {
            var list = new JsonArray { new JsonObject { ["id"] = variant, ["type"] = "clock", ["variant"] = variant } };
            list.Add(new JsonObject { ["id"] = "s-" + variant, ["type"] = "system", ["variant"] = variant == "analog" ? "rings" : "bars" });
            h.Runner.Handle(WidgetProtocol.Message(WidgetProtocol.Run, m => m["instances"] = list));
            h.Runner.Drain();
        }
        Assert.Empty(h.Of(WidgetProtocol.Error));
        Assert.True(h.Of(WidgetProtocol.View).Count >= 7);
    }

    [Fact]
    public void New_globals_restart_every_widget_and_reach_it()
    {
        using var h = new Harness();
        Probe.Starts = 0;
        h.Run(("a", "probe", null), ("b", "probe", null));
        Assert.Equal(2, Probe.Starts);
        var list = new JsonArray { new JsonObject { ["id"] = "a", ["type"] = "probe" }, new JsonObject { ["id"] = "b", ["type"] = "probe" } };
        var globals = new WidgetGlobals("System", "System", Compact: true).ToJson();
        h.Runner.Handle(WidgetProtocol.Message(WidgetProtocol.Run, m => { m["instances"] = list.DeepClone(); m["globals"] = globals.DeepClone(); }));
        h.Runner.Drain();
        Assert.Equal(4, Probe.Starts);
        h.Runner.Handle(WidgetProtocol.Message(WidgetProtocol.Run, m => { m["instances"] = list.DeepClone(); m["globals"] = globals.DeepClone(); }));
        h.Runner.Drain();
        Assert.Equal(4, Probe.Starts);
        Assert.True(WidgetGlobals.From(globals).Compact);
    }

    [Fact]
    public void Built_in_widgets_draw_small_on_a_side_edge()
    {
        using var h = new Harness();
        var list = new JsonArray();
        foreach (string variant in new[] { "digital", "analog", "calendar" })
            list.Add(new JsonObject { ["id"] = "c-" + variant, ["type"] = "clock", ["variant"] = variant });
        foreach (string variant in new[] { "numbers", "rings", "bars" })
            list.Add(new JsonObject { ["id"] = "s-" + variant, ["type"] = "system", ["variant"] = variant });
        h.Runner.Handle(WidgetProtocol.Message(WidgetProtocol.Run, m => { m["instances"] = list; m["globals"] = new WidgetGlobals("TwentyFourHour", "System", Compact: true).ToJson(); }));
        h.Runner.Drain();
        Assert.Empty(h.Of(WidgetProtocol.Error));
        var views = h.Of(WidgetProtocol.View);
        Assert.Equal(6, views.Count);
        Assert.All(views, v => Assert.True(v["width"]!.GetValue<double>() <= 44, $"{v["id"]} asked for {v["width"]}"));
    }

    [Fact]
    public void A_widget_on_a_bar_across_the_screen_draws_wide_while_the_dock_stands_on_a_side()
    {
        using var h = new Harness();
        var list = new JsonArray
        {
            new JsonObject { ["id"] = "dock", ["type"] = "clock", ["variant"] = "digital" },
            new JsonObject { ["id"] = "bar", ["type"] = "clock", ["variant"] = "digital", ["place"] = "bar", ["compact"] = false },
        };
        h.Runner.Handle(WidgetProtocol.Message(WidgetProtocol.Run, m => { m["instances"] = list; m["globals"] = new WidgetGlobals("TwentyFourHour", "System", Compact: true).ToJson(); }));
        h.Runner.Drain();
        Assert.Empty(h.Of(WidgetProtocol.Error));
        var views = h.Of(WidgetProtocol.View);
        double Width(string id) => views.Last(v => v.GetString("id") == id)["width"]!.GetValue<double>();
        Assert.True(Width("dock") <= 44, $"the dock's clock asked for {Width("dock")}");
        Assert.True(Width("bar") > 44, $"the bar's clock asked for {Width("bar")}");
    }

    [Fact]
    public void Clock_formats_follow_the_setting()
    {
        var time = new DateTime(2026, 12, 18, 21, 5, 9);
        var turkish = CultureInfo.GetCultureInfo("tr-TR");
        Assert.Equal("21:05", ClockWidget.Format(time, false, "TwentyFourHour", turkish));
        Assert.Equal("21:05:09", ClockWidget.Format(time, true, "TwentyFourHour", turkish));
        Assert.StartsWith("9:05", ClockWidget.Format(time, false, "TwelveHour", CultureInfo.InvariantCulture));
        Assert.Equal("21:05", ClockWidget.Format(time, false, "System", turkish));
        Assert.Equal("21", ClockWidget.Hours(time, "TwentyFourHour", turkish));
        Assert.Equal("9", ClockWidget.Hours(time, "TwelveHour", turkish));
    }
}
