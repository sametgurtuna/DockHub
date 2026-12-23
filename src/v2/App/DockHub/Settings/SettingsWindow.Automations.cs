using System.Text.Json;
using DockHub.Automations;
using DockHub.Core.Automations;
using DockHub.Core.Design;
using DockHub.Core.Input;
using DockHub.Platform;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using K = DockHub.Core.Automations.AutomationKinds;

namespace DockHub.Settings;

/// <summary>1.x's Settings › Automations: the rules, an editor in place, and ready-made ones to start from.</summary>
internal sealed partial class SettingsWindow
{
    /// <summary>The rule being edited (a copy); saved or dropped as one step.</summary>
    private AutomationRule? _draft;
    private bool _draftNew, _routinesWatched;

    /// <summary>Focus and automations tell the page what they did; only once one of their pages was opened.</summary>
    private void WatchRoutines()
    {
        if (_routinesWatched) return;
        _routinesWatched = true;
        _host.Automations.Ran += OnRoutineChanged;
        _host.Focus.Changed += OnRoutineChanged;
        _host.Focus.Sounds.Changed += OnRoutineChanged;
    }

    private void CloseRoutines()
    {
        if (!_routinesWatched) return;
        _host.Automations.Ran -= OnRoutineChanged;
        _host.Focus.Changed -= OnRoutineChanged;
        _host.Focus.Sounds.Changed -= OnRoutineChanged;
    }

    private void OnRoutineChanged()
    {
        if (_page is "automations" or "focus" && _draft is null) _host.Ui.TryEnqueue(Build);
    }

    private void AutomationsPage(StackPanel p)
    {
        WatchRoutines();
        p.Children.Add(Header(Strings.L("Automations")));
        p.Children.Add(_kit.Note(Strings.L("When something happens, DockHub does what you choose.")));
        if (_draft is { } made && _draftNew) p.Children.Add(Editor(made));
        else p.Children.Add(Row(Strings.L("New automation"), Strings.L("Pick what starts it, when it may run and what it does."),
            Button(Strings.L("New automation"), () => Edit(new AutomationRule { Actions = { new AutomationAction { Kind = K.OpenApp } } }, isNew: true))));

        foreach (var rule in Shared.Automations)
        {
            if (!_draftNew && _draft?.Id == rule.Id)
            {
                p.Children.Add(Editor(_draft));
                continue;
            }
            string about = AutomationText.Summary(rule, _host);
            if (AutomationLogic.Problem(rule) is { } problem) about += "\n" + Strings.L(problem);
            else if (_host.Automations.LastRun.TryGetValue(rule.Id, out var last)) about += "\n" + Strings.L("Ran at {0}", last.ToString("t"));
            var edit = Button(Strings.L("Edit"), () => Edit(Copy(rule), isNew: false));
            var on = Toggle(!rule.Disabled, v =>
            {
                _host.Automations.Reset(rule.Id);
                rule.Disabled = !v;
                Shared.SaveAutomation(rule);
            });
            p.Children.Add(Row(AutomationText.Name(rule, _host), about, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { edit, on } }));
        }

        p.Children.Add(_kit.Heading(Strings.L("Ideas")));
        foreach (var pair in AutomationText.Templates().Chunk(3))
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 4) };
            foreach (var (name, make) in pair)
                line.Children.Add(Button(Strings.L(name), () =>
                {
                    var rule = make();
                    rule.Name = Strings.L(name);
                    Edit(rule, isNew: true);
                }));
            p.Children.Add(line);
        }
    }

    private static AutomationRule Copy(AutomationRule rule) => JsonSerializer.Deserialize<AutomationRule>(JsonSerializer.Serialize(rule))!;

    private void Edit(AutomationRule? draft, bool isNew)
    {
        _draft = draft;
        _draftNew = isNew && draft is not null;
        Build();
    }

    /// <summary>Opens the editor on an idea (measurement).</summary>
    public void TryAutomation(int idea)
    {
        var (name, make) = AutomationText.Templates().ElementAt(idea);
        var rule = make();
        rule.Name = Strings.L(name);
        Show("automations");
        Edit(rule, isNew: true);
    }

    private Border Editor(AutomationRule draft)
    {
        var panel = new StackPanel { Spacing = 6 };
        var problemText = _kit.Note("");
        var undo = new CheckBox { Content = Strings.L("Undo it when this ends"), IsChecked = draft.UndoWhenOver };
        undo.Click += (_, _) => draft.UndoWhenOver = undo.IsChecked == true;
        ToolTipService.SetToolTip(undo, Strings.L("For example, switch back to the workspace you had, or set the volume back."));

        var save = _kit.Pill(Strings.L("Save"), () =>
        {
            if (string.IsNullOrWhiteSpace(draft.Name)) draft.Name = AutomationText.Name(draft, _host);
            draft.Name = draft.Name.Trim();
            if (!K.Lasts(draft.Trigger.Kind)) draft.UndoWhenOver = false;
            _host.Automations.Reset(draft.Id);
            _draft = null;
            Write(() => Shared.SaveAutomation(draft));
            Edit(null, false);
        }, accent: true);

        void Check()
        {
            string? problem = AutomationLogic.Problem(draft);
            problemText.Text = problem is null ? "" : Strings.L(problem);
            save.IsEnabled = problem is null;
            undo.Visibility = K.Lasts(draft.Trigger.Kind) ? Visibility.Visible : Visibility.Collapsed;
        }

        panel.Children.Add(_kit.Subheading(Strings.L("Name")));
        panel.Children.Add(Live(draft.Name, 280, v => draft.Name = v));

        panel.Children.Add(_kit.Subheading(Strings.L("When")));
        panel.Children.Add(Part(K.Triggers, AutomationText.TriggerLabel, draft.Trigger.Kind, kind =>
        {
            draft.Trigger = new AutomationState { Kind = kind };
            Check();
        }, host => StateFields(host, draft.Trigger, Check), null));

        panel.Children.Add(_kit.Subheading(Strings.L("Only if")));
        foreach (var item in draft.Conditions?.ToArray() ?? Array.Empty<AutomationState>())
        {
            var condition = item;
            panel.Children.Add(Part(K.Conditions, AutomationText.ConditionLabel, condition.Kind, kind =>
            {
                var next = new AutomationState { Kind = kind };
                draft.Conditions![draft.Conditions.IndexOf(condition)] = next;
                condition = next;
            }, host => StateFields(host, condition, Check), () =>
            {
                draft.Conditions!.Remove(condition);
                if (draft.Conditions.Count == 0) draft.Conditions = null;
                Build();
            }));
        }
        panel.Children.Add(Button(Strings.L("Add a condition"), () =>
        {
            (draft.Conditions ??= new List<AutomationState>()).Add(new AutomationState { Kind = K.Hours, Text = "09:00", To = "17:00", WeekdaysOnly = true });
            Build();
        }));

        panel.Children.Add(_kit.Subheading(Strings.L("Do")));
        foreach (var item in draft.Actions.ToArray())
        {
            var action = item;
            panel.Children.Add(Part(K.Actions, AutomationText.ActionLabel, action.Kind, kind =>
            {
                var next = new AutomationAction { Kind = kind };
                draft.Actions[draft.Actions.IndexOf(action)] = next;
                action = next;
            }, host => ActionFields(host, action, Check), () =>
            {
                draft.Actions.Remove(action);
                Build();
            }));
        }
        panel.Children.Add(Button(Strings.L("Add an action"), () =>
        {
            draft.Actions.Add(new AutomationAction { Kind = K.Alert });
            Build();
        }));
        panel.Children.Add(undo);
        panel.Children.Add(problemText);

        var run = Button(Strings.L("Run now"), () => _ = _host.Automations.RunNowAsync(Copy(draft)));
        ToolTipService.SetToolTip(run, Strings.L("Does the actions once, to try them."));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { save, Button(Strings.L("Cancel"), () => Edit(null, false)), run } };
        if (!_draftNew)
            buttons.Children.Add(Button(Strings.L("Delete"), () =>
            {
                _host.Automations.Reset(draft.Id);
                _draft = null;
                Write(() => Shared.RemoveAutomation(draft.Id));
                Build();
            }));
        panel.Children.Add(buttons);
        Check();
        return _kit.Card(panel, Spacing.L);
    }

    /// <summary>One line of the editor: its kind, the fields that kind needs, and a cross where it can go.</summary>
    private FrameworkElement Part(IReadOnlyList<string> kinds, Func<string, string> label, string current, Action<string> change, Action<StackPanel> fields, Action? remove)
    {
        var values = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        fields(values);
        var kind = Choice(current, kinds.Select(k => (k, label(k))).ToArray(), k =>
        {
            change(k);
            values.Children.Clear();
            fields(values);
        });
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { kind, values } };
        if (remove is not null) line.Children.Add(IconButton(Glyphs.Close, Strings.Remove, true, remove));
        return new ScrollViewer { Content = line, HorizontalScrollMode = ScrollMode.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollMode = ScrollMode.Disabled };
    }

    /// <summary>A box that suggests names as you type, and takes any other.</summary>
    private static AutoSuggestBox Suggest(string? text, double width, Action<string> set, Func<Task<IEnumerable<string>>> names, string? hint = null)
    {
        var box = new AutoSuggestBox { Text = text ?? "", Width = width };
        if (hint is not null) ToolTipService.SetToolTip(box, hint);
        string[] all = Array.Empty<string>();
        void Offer() => box.ItemsSource = all.Where(n => n.Contains(box.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        box.TextChanged += (_, _) =>
        {
            set(box.Text);
            Offer();
        };
        box.GotFocus += async (_, _) =>
        {
            try
            {
                if (all.Length == 0) all = (await names()).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            }
            catch (Exception)
            {
                // Nothing to suggest: the name is typed.
            }
            Offer();
            box.IsSuggestionListOpen = all.Length > 0;
        };
        return box;
    }

    private Task<IEnumerable<string>> OpenAppNames() => Task.FromResult<IEnumerable<string>>(
        _host.Dock.RunningApps.SelectMany(a => a.Windows).Select(w => w.Exe).OfType<string>().Select(AppRules.NormalizeApp).ToArray());

    private static async Task<IEnumerable<string>> OutputNames() => (await AudioOutputs.ListAsync()).Select(o => o.Name).ToArray();

    private static async Task<IEnumerable<string>> DeviceNames() =>
        (await PairedDevices.ListAsync()).Select(d => d.Name).Concat(await OutputNames()).ToArray();

    private static string? Clean(string text) => text.Trim().Length == 0 ? null : text.Trim();

    private void StateFields(StackPanel p, AutomationState state, Action check)
    {
        void Text(string v) { state.Text = Clean(v); check(); }
        void Weekdays()
        {
            var box = new CheckBox { Content = Strings.L("Weekdays only"), IsChecked = state.WeekdaysOnly };
            box.Click += (_, _) => state.WeekdaysOnly = box.IsChecked == true;
            p.Children.Add(box);
        }
        switch (state.Kind)
        {
            case K.AppOpen or K.AppClosed:
                p.Children.Add(Suggest(state.Text, 200, Text, OpenAppNames, Strings.L("Executable name, for example steam or cs2.")));
                break;
            case K.At:
                state.Text ??= "08:30";
                p.Children.Add(Live(state.Text, 80, Text, "08:30"));
                Weekdays();
                break;
            case K.Hours:
                state.Text ??= "09:00";
                state.To ??= "17:00";
                p.Children.Add(Live(state.Text, 80, Text, "09:00"));
                p.Children.Add(new TextBlock { Text = Strings.L("and"), VerticalAlignment = VerticalAlignment.Center });
                p.Children.Add(Live(state.To, 80, v => { state.To = v.Trim(); check(); }, "17:30"));
                Weekdays();
                break;
            case K.DeviceOn or K.DeviceOff:
                p.Children.Add(Suggest(state.Text, 240, Text, DeviceNames, Strings.L("Part of the device's name, as Windows shows it.")));
                break;
            case K.WifiOn or K.WifiOff:
                p.Children.Add(Live(state.Text ?? "", 220, Text, Strings.L("any network")));
                break;
            case K.BatteryBelow:
                state.Number ??= 20;
                p.Children.Add(Choice(state.Number.Value, new[] { 50, 30, 20, 15, 10, 5 }.Select(n => (n, $"{n}%")).ToArray(), n => { state.Number = n; check(); }, 100));
                break;
            case K.Displays:
                state.Number ??= 2;
                p.Children.Add(Choice(state.Number.Value, Enumerable.Range(1, 4).Select(n => (n, n == 1 ? Strings.L("1 display") : Strings.L("{0} displays", n))).ToArray(),
                    n => { state.Number = n; check(); }, 130));
                break;
            case K.Shortcut:
                p.Children.Add(RecordButton(() => Hotkey.Parse(state.Text), h => { state.Text = h?.ToString(); check(); }));
                break;
        }
    }

    private void ActionFields(StackPanel p, AutomationAction action, Action check)
    {
        void Text(string v) { action.Text = Clean(v); check(); }
        void Switch(int standard, (int, string)[] options, double width = 130)
        {
            action.Number ??= standard;
            p.Children.Add(Choice(action.Number.Value, options, n => { action.Number = n; check(); }, width));
        }
        switch (action.Kind)
        {
            case K.Profile when _host.V2.Workspaces.Count == 0:
                p.Children.Add(new TextBlock { Text = Strings.L("Make a workspace first in Settings › Workspaces."), VerticalAlignment = VerticalAlignment.Center });
                break;
            case K.Profile:
                // A 1.x profile's id shows, and is kept as, the workspace with its name.
                action.Text = AutomationRunner.WorkspaceOf(_host, action.Text)?.Id ?? _host.V2.Workspaces[0].Id;
                p.Children.Add(Choice(action.Text, _host.V2.Workspaces.Select(w => (w.Id, w.Name)).ToArray(), v => { action.Text = v; check(); }));
                break;
            case K.OpenApp:
            {
                var path = Live(action.Text ?? "", 260, Text, Strings.L("An app's path or name, for example notepad"));
                p.Children.Add(path);
                p.Children.Add(Button(Strings.L("Browse…"), () => _ = PickProgramAsync(path)));
                break;
            }
            case K.OpenLink:
                p.Children.Add(Live(action.Text ?? "", 300, Text, "https://…"));
                break;
            case K.Volume:
                Switch(50, Enumerable.Range(0, 11).Select(n => (n * 10, $"{n * 10}%")).ToArray(), 100);
                break;
            case K.Mute:
                Switch(1, new[] { (1, Strings.L("Mute")), (0, Strings.L("Unmute")) });
                break;
            case K.SoundOutput:
                p.Children.Add(Suggest(action.Text, 260, Text, OutputNames, Strings.L("Part of the device's name, as Windows shows it.")));
                break;
            case K.PowerMode:
                action.Text ??= nameof(PowerMode.Balanced);
                p.Children.Add(Choice(action.Text, Enum.GetValues<PowerMode>().Select(m => (m.ToString(), Strings.L(AutomationText.PowerName(m)))).ToArray(), v => { action.Text = v; check(); }));
                break;
            case K.Theme:
                Switch(1, new[] { (1, Strings.L("Dark")), (0, Strings.L("Light")) });
                break;
            case K.StageManager:
                Switch(1, new[] { (1, Strings.L("On")), (0, Strings.L("Off")) });
                break;
            case K.Focus:
                Switch(-1, new[] { -1, 25, 50, 90, 0 }.Select(n => (n, AutomationText.FocusChoice(n))).ToArray(), 200);
                break;
            case K.Alert:
                p.Children.Add(Live(action.Text ?? "", 180, Text, Strings.L("Title")));
                p.Children.Add(Live(action.Detail ?? "", 220, v => action.Detail = Clean(v), Strings.L("Detail (optional)")));
                break;
        }
    }

    private async Task PickProgramAsync(TextBox into)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, Win32Interop.GetWindowFromWindowId(_window.AppWindow.Id));
            foreach (string type in new[] { ".exe", ".lnk", ".bat", "*" }) picker.FileTypeFilter.Add(type);
            if (await picker.PickSingleFileAsync() is { } file) into.Text = file.Path;
        }
        catch (Exception e)
        {
            DockHub.Core.Diagnostics.Log.Warn("automation program: " + e.Message);
        }
    }
}
