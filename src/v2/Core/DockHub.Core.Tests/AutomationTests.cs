using K = DockHub.Core.Automations.AutomationKinds;
using DockHub.Core.Automations;
using DockHub.Core.Focus;
using DockHub.Core.Scenes;
using DockHub.Core.Settings;
using DockHub.Core.Windowing;

namespace DockHub.Core.Tests;

public class AutomationTests
{
    private static readonly DateTime Monday9 = new(2026, 12, 7, 9, 0, 0);

    private static AutomationSignals At(DateTime now, params string[] apps) => new() { Now = now, Apps = new HashSet<string>(apps) };

    private static AutomationRule Rule(AutomationState trigger, bool undo = false, params AutomationState[] conditions) => new()
    {
        Id = "r" + Guid.NewGuid().ToString("N")[..6],
        Name = "test",
        Trigger = trigger,
        Conditions = conditions.Length == 0 ? null : conditions.ToList(),
        Actions = { new AutomationAction { Kind = K.Alert, Text = "Hi" } },
        UndoWhenOver = undo,
    };

    [Fact]
    public void States_read_the_signals()
    {
        var s = new AutomationSignals
        {
            Now = Monday9,
            Apps = new HashSet<string> { "steam" },
            Devices = new[] { "WH-1000XM5 Headphones" },
            Wifi = "Office",
            Battery = 15,
            HasBattery = true,
            Charging = false,
            Displays = 2,
            Focus = true,
        };
        Assert.True(AutomationLogic.Holds(new() { Kind = K.AppOpen, Text = "Steam.exe" }, s));
        Assert.False(AutomationLogic.Holds(new() { Kind = K.AppClosed, Text = "steam" }, s));
        Assert.True(AutomationLogic.Holds(new() { Kind = K.DeviceOn, Text = "xm5" }, s));
        Assert.True(AutomationLogic.Holds(new() { Kind = K.WifiOn, Text = "office" }, s));
        Assert.True(AutomationLogic.Holds(new() { Kind = K.WifiOn }, s));
        Assert.True(AutomationLogic.Holds(new() { Kind = K.WifiOff, Text = "Home" }, s));
        Assert.True(AutomationLogic.Holds(new() { Kind = K.BatteryBelow, Number = 20 }, s));
        Assert.False(AutomationLogic.Holds(new() { Kind = K.BatteryBelow, Number = 10 }, s));
        Assert.True(AutomationLogic.Holds(new() { Kind = K.OnBattery }, s));
        Assert.False(AutomationLogic.Holds(new() { Kind = K.PluggedIn }, s));
        Assert.True(AutomationLogic.Holds(new() { Kind = K.Displays, Number = 2 }, s));
        Assert.True(AutomationLogic.Holds(new() { Kind = K.FocusOn }, s));
        Assert.True(AutomationLogic.Holds(new() { Kind = K.At, Text = "9:00" }, s));
        Assert.False(AutomationLogic.Holds(new() { Kind = K.At, Text = "09:01" }, s));
        // A PC without a battery is never "on battery" or "low".
        Assert.False(AutomationLogic.Holds(new() { Kind = K.OnBattery }, new AutomationSignals { Charging = false }));
    }

    [Fact]
    public void Old_profile_rules_become_automations_once()
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse("""
            {"profiles":[
              {"id":"work","name":"Work","autoApp":"Steam.exe","autoTimeFrom":"09:00","autoTimeTo":"17:30","autoWeekdaysOnly":true,"autoDisplayCount":2,"items":[]},
              {"id":"home","name":"Home","autoTimeFrom":"9","items":[]}],
             "automations":[{"id":"mine","name":"Mine","trigger":{"kind":"focusOn"},"actions":[]}]}
            """)!.AsObject();
        var shared = new SharedConfig(root);
        Assert.True(shared.MoveProfileRules());
        var rules = shared.Automations;
        Assert.Equal(4, rules.Count);
        Assert.Equal("Mine", rules[0].Name);
        Assert.Equal((K.AppOpen, "steam", true), (rules[1].Trigger.Kind, rules[1].Trigger.Text, rules[1].UndoWhenOver));
        Assert.Equal((K.Hours, "09:00", "17:30", true), (rules[2].Trigger.Kind, rules[2].Trigger.Text, rules[2].Trigger.To, rules[2].Trigger.WeekdaysOnly));
        Assert.Equal((K.Displays, 2, false), (rules[3].Trigger.Kind, rules[3].Trigger.Number, rules[3].UndoWhenOver));
        Assert.All(rules.Skip(1), r => Assert.Equal(("work", K.Profile, "work"), (r.FromProfile, r.Actions[0].Kind, r.Actions[0].Text)));
        var profile = root["profiles"]![0]!.AsObject();
        Assert.False(profile.ContainsKey("autoApp") || profile.ContainsKey("autoDisplayCount") || profile.ContainsKey("autoTimeFrom"));
        // Moved once: nothing is added at the next start.
        Assert.False(shared.MoveProfileRules());
        Assert.Equal(4, shared.Automations.Count);
    }

    [Fact]
    public void Pet_sounds_are_short_wav_files()
    {
        foreach (bool dog in new[] { false, true })
        {
            byte[] wav = DockHub.Core.Pets.PetSoundSynth.Wav(dog);
            Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
            Assert.Equal(22050, BitConverter.ToInt32(wav, 24));
            Assert.Equal(wav.Length - 44, BitConverter.ToInt32(wav, 40));
            Assert.InRange((wav.Length - 44) / 2 / 22050.0, 0.2, 0.5);
        }
    }

    [Fact]
    public void Hours_may_pass_midnight_and_skip_weekends()
    {
        var night = new AutomationState { Kind = K.Hours, Text = "22:00", To = "06:00", WeekdaysOnly = true };
        Assert.True(AutomationLogic.InHours(night, new DateTime(2026, 12, 8, 23, 0, 0)));   // Tuesday night
        Assert.True(AutomationLogic.InHours(night, new DateTime(2026, 12, 9, 2, 0, 0)));    // belongs to Tuesday
        Assert.False(AutomationLogic.InHours(night, new DateTime(2026, 12, 12, 23, 0, 0))); // Saturday
        Assert.False(AutomationLogic.InHours(night, new DateTime(2026, 12, 8, 12, 0, 0)));
    }

    [Fact]
    public void A_rule_starts_once_when_its_trigger_begins()
    {
        var engine = new AutomationEngine();
        var rule = Rule(new() { Kind = K.AppOpen, Text = "steam" });
        var rules = new[] { rule };

        Assert.Empty(engine.Check(rules, At(Monday9)));
        Assert.Equal(AutomationStep.Start, Assert.Single(engine.Check(rules, At(Monday9, "steam"))).Step);
        Assert.Empty(engine.Check(rules, At(Monday9, "steam")));
        // No undo: closing the app does nothing, opening it again starts again.
        Assert.Empty(engine.Check(rules, At(Monday9)));
        Assert.Single(engine.Check(rules, At(Monday9, "steam")));
    }

    [Fact]
    public void A_lasting_rule_ends_and_starts_at_once_if_already_true()
    {
        var engine = new AutomationEngine();
        var rule = Rule(new() { Kind = K.AppOpen, Text = "steam" }, undo: true);
        var rules = new[] { rule };

        // Steam is already open when DockHub starts: the profile applies straight away.
        Assert.Equal(AutomationStep.Start, Assert.Single(engine.Check(rules, At(Monday9, "steam"))).Step);
        Assert.Contains(rule.Id, engine.Running);
        Assert.Equal(AutomationStep.End, Assert.Single(engine.Check(rules, At(Monday9))).Step);
        Assert.Empty(engine.Running);
        Assert.Empty(engine.Check(rules, At(Monday9)));
    }

    [Fact]
    public void A_one_time_rule_does_not_repeat_after_a_restart()
    {
        var rule = Rule(new() { Kind = K.AppOpen, Text = "steam" });
        Assert.Empty(new AutomationEngine().Check(new[] { rule }, At(Monday9, "steam")));
    }

    [Fact]
    public void Conditions_must_hold_when_the_trigger_begins()
    {
        var engine = new AutomationEngine();
        var rule = Rule(new() { Kind = K.AppOpen, Text = "code" }, undo: true,
            new AutomationState { Kind = K.Hours, Text = "09:00", To = "17:00" });
        var rules = new[] { rule };

        Assert.Empty(engine.Check(rules, At(Monday9.AddHours(-2))));
        Assert.Empty(engine.Check(rules, At(Monday9.AddHours(-2), "code")));
        // Still open when work starts: the trigger didn't begin, so nothing happens.
        Assert.Empty(engine.Check(rules, At(Monday9, "code")));
        Assert.Empty(engine.Check(rules, At(Monday9)));
        Assert.Single(engine.Check(rules, At(Monday9, "code")));
        // Ended without ever starting: no undo.
        Assert.Empty(new AutomationEngine().Check(rules, At(Monday9.AddHours(-2))));
    }

    [Fact]
    public void Startup_and_shortcuts_fire_when_they_happen()
    {
        var engine = new AutomationEngine();
        var startup = Rule(new() { Kind = K.Startup });
        var shortcut = Rule(new() { Kind = K.Shortcut, Text = "Ctrl+Alt+G" });
        var rules = new[] { startup, shortcut };

        var first = engine.Check(rules, new AutomationSignals { Startup = true });
        Assert.Equal(startup.Id, Assert.Single(first).Rule.Id);
        Assert.Empty(engine.Check(rules, new AutomationSignals()));

        for (int press = 0; press < 2; press++)
        {
            var pressed = engine.Check(rules, new AutomationSignals { Shortcuts = new HashSet<string> { shortcut.Id } });
            Assert.Equal(shortcut.Id, Assert.Single(pressed).Rule.Id);
            Assert.Empty(engine.Check(rules, new AutomationSignals()));
        }
    }

    [Fact]
    public void Turning_a_running_rule_off_ends_it()
    {
        var engine = new AutomationEngine();
        var rule = Rule(new() { Kind = K.FocusOn }, undo: true);
        Assert.Single(engine.Check(new[] { rule }, new AutomationSignals { Focus = true }));
        rule.Disabled = true;
        Assert.Equal(AutomationStep.End, Assert.Single(engine.Check(new[] { rule }, new AutomationSignals { Focus = true })).Step);
        Assert.Empty(engine.Check(new[] { rule }, new AutomationSignals { Focus = false }));
    }

    [Fact]
    public void Problems_keep_a_rule_from_running()
    {
        var rule = Rule(new() { Kind = K.At, Text = "soon" });
        Assert.NotNull(AutomationLogic.Problem(rule));
        rule.Trigger.Text = "07:30";
        Assert.Null(AutomationLogic.Problem(rule));

        rule.Actions = new() { new AutomationAction { Kind = K.Profile } };
        Assert.NotNull(AutomationLogic.Problem(rule));
        rule.Actions = new() { new AutomationAction { Kind = K.OpenLink, Text = "file:///C:/Windows/System32/cmd.exe" } };
        Assert.NotNull(AutomationLogic.Problem(rule));
        rule.Actions = new() { new AutomationAction { Kind = K.OpenLink, Text = "ms-settings:bluetooth" } };
        Assert.Null(AutomationLogic.Problem(rule));
        rule.Actions = new();
        Assert.NotNull(AutomationLogic.Problem(rule));

        Assert.NotNull(AutomationLogic.Problem(Rule(new() { Kind = K.Shortcut, Text = "G" })));
        var empty = Rule(new() { Kind = K.Startup });
        empty.Actions = new();
        Assert.Empty(new AutomationEngine().Check(new[] { empty }, new AutomationSignals { Startup = true }));
    }

}
