using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Services;

namespace CustomDock.Settings;

/// <summary>Settings › Automations: the rules, an inline editor and a few ready-made ones.</summary>
public partial class SettingsWindow
{
    /// <summary>The rule being edited (a copy), and whether it is new.</summary>
    private AutomationRule? _draft;
    private bool _draftIsNew;

    private void LoadAutomations()
    {
        void OnChanged(object? s, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(AppConfig.Automations) && _draft is null) RefreshAutomations();
        }
        _config.PropertyChanged += OnChanged;
        AppServices.Automations.Ran += OnAutomationRan;
        Closed += (_, _) =>
        {
            _config.PropertyChanged -= OnChanged;
            AppServices.Automations.Ran -= OnAutomationRan;
        };
        BuildAutomationTemplates();
        RefreshAutomations();
    }

    private void OnAutomationRan(AutomationRule rule)
    {
        if (_draft is null) RefreshAutomations();
    }

    private void RefreshAutomations()
    {
        AutomationRows.Children.Clear();
        if (_draft is not null && _draftIsNew) AutomationRows.Children.Add(BuildAutomationEditor(_draft));
        foreach (var rule in _config.Automations ?? new())
        {
            var r = rule;
            if (_draft is not null && !_draftIsNew && _draft.Id == r.Id)
            {
                AutomationRows.Children.Add(BuildAutomationEditor(_draft));
                continue;
            }

            var toggle = new CheckBox { IsChecked = !r.Disabled, VerticalAlignment = VerticalAlignment.Center, ToolTip = L.T("On") };
            toggle.SetResourceReference(StyleProperty, "ToggleSwitch");
            toggle.Click += (_, _) =>
            {
                AppServices.Automations.Reset(r.Id);
                SaveAutomations(list => { if (list.FirstOrDefault(x => x.Id == r.Id) is { } x) x.Disabled = toggle.IsChecked != true; });
            };
            var edit = new Button { Content = L.T("Edit"), Margin = new Thickness(0, 0, 12, 0) };
            edit.Click += (_, _) => EditAutomation(Copy(r), isNew: false);

            string description = AutomationText.Summary(r, _config.Profiles);
            if (AutomationLogic.Problem(r) is { } problem) description += "\n" + L.T(problem);
            else if (AppServices.Automations.LastRun.TryGetValue(r.Id, out var last)) description += "\n" + L.T("Ran at {0}", last.ToString("t"));

            AutomationRows.Children.Add(new SettingRow
            {
                Glyph = AutomationText.Glyph(r.Trigger.Kind),
                Header = AutomationText.Name(r, _config.Profiles),
                Description = description,
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { edit, toggle } },
            });
        }

        AutomationsEmpty.Visibility = _config.Automations is null && _draft is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private static AutomationRule Copy(AutomationRule rule)
        => JsonSerializer.Deserialize<AutomationRule>(JsonSerializer.Serialize(rule, JsonStore.Options), JsonStore.Options)!;

    /// <summary>Changes a copy of the list and stores it, so the change is one undoable, synced step.</summary>
    private void SaveAutomations(Action<List<AutomationRule>> change)
    {
        var list = (_config.Automations ?? new()).Select(Copy).ToList();
        change(list);
        _config.Automations = list;
    }

    private void EditAutomation(AutomationRule draft, bool isNew)
    {
        _draft = draft;
        _draftIsNew = isNew;
        RefreshAutomations();
    }

    private void OnNewAutomationClick(object sender, RoutedEventArgs e)
        => EditAutomation(new AutomationRule { Trigger = new AutomationState { Kind = AutomationKinds.AppOpen }, Actions = { new AutomationAction { Kind = AutomationKinds.Profile } } }, isNew: true);

    /// <summary>Opens the editor with a rule that switches to <paramref name="profileId"/> (from Settings › Profiles).</summary>
    private void NewProfileAutomation(string profileId)
    {
        NavigateTo("automations");
        EditAutomation(new AutomationRule
        {
            Trigger = new AutomationState { Kind = AutomationKinds.AppOpen },
            Actions = { new AutomationAction { Kind = AutomationKinds.Profile, Text = profileId } },
            UndoWhenOver = true,
        }, isNew: true);
    }

    private void BuildAutomationTemplates()
    {
        AutomationTemplates.Children.Clear();
        foreach (var (name, make) in AutomationText.Templates())
        {
            var button = new Button { Content = L.T(name), Margin = new Thickness(0, 0, 8, 8) };
            button.Click += (_, _) =>
            {
                var rule = make();
                rule.Name = L.T(name);
                EditAutomation(rule, isNew: true);
            };
            AutomationTemplates.Children.Add(button);
        }
    }

    // ---------------- Editor

    private FrameworkElement BuildAutomationEditor(AutomationRule draft)
    {
        var panel = new StackPanel();
        var problemText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 8, 0, 0) };
        problemText.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
        var save = new Button { Content = L.T("Save"), Margin = new Thickness(0, 0, 8, 0) };
        save.SetResourceReference(StyleProperty, "AccentButton");
        var undo = new CheckBox { Content = L.T("Undo it when this ends"), IsChecked = draft.UndoWhenOver, Margin = new Thickness(0, 10, 0, 0) };
        undo.Click += (_, _) => draft.UndoWhenOver = undo.IsChecked == true;

        void Validate()
        {
            var problem = AutomationLogic.Problem(draft);
            problemText.Text = problem is null ? "" : L.T(problem);
            problemText.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
            save.IsEnabled = problem is null;
            undo.Visibility = AutomationKinds.Lasts(draft.Trigger.Kind) ? Visibility.Visible : Visibility.Collapsed;
            undo.ToolTip = L.T("For example, switch back to the profile you had, or set the volume back.");
        }

        var name = new TextBox { Width = 280, MinHeight = 30, VerticalContentAlignment = VerticalAlignment.Center, Text = draft.Name, HorizontalAlignment = HorizontalAlignment.Left };
        name.TextChanged += (_, _) => draft.Name = name.Text;
        panel.Children.Add(Heading("Name"));
        panel.Children.Add(name);

        // When
        panel.Children.Add(Heading("When"));
        var triggerParams = new WrapPanel();
        var trigger = KindBox(AutomationKinds.Triggers, k => AutomationText.TriggerLabel(k), draft.Trigger.Kind);
        trigger.SelectionChanged += (_, _) =>
        {
            if (trigger.SelectedItem is not ComboBoxItem { Tag: string kind }) return;
            draft.Trigger = new AutomationState { Kind = kind };
            StateEditor(triggerParams, draft.Trigger, Validate);
            Validate();
        };
        StateEditor(triggerParams, draft.Trigger, Validate);
        panel.Children.Add(Line(trigger, triggerParams));

        // Only if
        panel.Children.Add(Heading("Only if"));
        var conditions = new StackPanel();
        void FillConditions()
        {
            conditions.Children.Clear();
            foreach (var condition in draft.Conditions ?? new List<AutomationState>())
            {
                var c = condition;
                var paramsPanel = new WrapPanel();
                var kind = KindBox(AutomationKinds.Conditions, k => AutomationText.ConditionLabel(k), c.Kind);
                kind.SelectionChanged += (_, _) =>
                {
                    if (kind.SelectedItem is not ComboBoxItem { Tag: string k }) return;
                    int index = draft.Conditions!.IndexOf(c);
                    var replaced = new AutomationState { Kind = k };
                    draft.Conditions[index] = replaced;
                    c = replaced;
                    StateEditor(paramsPanel, replaced, Validate);
                };
                StateEditor(paramsPanel, c, Validate);
                conditions.Children.Add(Line(kind, paramsPanel, RemoveButton(() =>
                {
                    draft.Conditions!.Remove(c);
                    if (draft.Conditions.Count == 0) draft.Conditions = null;
                    FillConditions();
                    Validate();
                })));
            }
            var add = new Button { Content = L.T("Add a condition"), HorizontalAlignment = HorizontalAlignment.Left };
            add.Click += (_, _) =>
            {
                (draft.Conditions ??= new()).Add(new AutomationState { Kind = AutomationKinds.Hours, Text = "09:00", To = "17:00", WeekdaysOnly = true });
                FillConditions();
                Validate();
            };
            conditions.Children.Add(add);
        }
        FillConditions();
        panel.Children.Add(conditions);

        // Do
        panel.Children.Add(Heading("Do"));
        var actions = new StackPanel();
        void FillActions()
        {
            actions.Children.Clear();
            foreach (var action in draft.Actions)
            {
                var a = action;
                var paramsPanel = new WrapPanel();
                var kind = KindBox(AutomationKinds.Actions, k => AutomationText.ActionLabel(k), a.Kind);
                kind.SelectionChanged += (_, _) =>
                {
                    if (kind.SelectedItem is not ComboBoxItem { Tag: string k }) return;
                    int index = draft.Actions.IndexOf(a);
                    var replaced = new AutomationAction { Kind = k };
                    draft.Actions[index] = replaced;
                    a = replaced;
                    ActionEditor(paramsPanel, replaced, Validate);
                };
                ActionEditor(paramsPanel, a, Validate);
                actions.Children.Add(Line(kind, paramsPanel, RemoveButton(() =>
                {
                    draft.Actions.Remove(a);
                    FillActions();
                    Validate();
                })));
            }
            var add = new Button { Content = L.T("Add an action"), HorizontalAlignment = HorizontalAlignment.Left };
            add.Click += (_, _) =>
            {
                draft.Actions.Add(new AutomationAction { Kind = AutomationKinds.Alert });
                FillActions();
                Validate();
            };
            actions.Children.Add(add);
        }
        FillActions();
        panel.Children.Add(actions);
        panel.Children.Add(undo);
        panel.Children.Add(problemText);

        // Buttons
        var cancel = new Button { Content = L.T("Cancel"), Margin = new Thickness(0, 0, 8, 0) };
        cancel.Click += (_, _) =>
        {
            _draft = null;
            RefreshAutomations();
        };
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(draft.Name)) draft.Name = AutomationText.Name(draft, _config.Profiles);
            draft.Name = draft.Name.Trim();
            if (!AutomationKinds.Lasts(draft.Trigger.Kind)) draft.UndoWhenOver = false;
            AppServices.Automations.Reset(draft.Id);
            var saved = draft;
            _draft = null;
            SaveAutomations(list =>
            {
                int index = list.FindIndex(x => x.Id == saved.Id);
                if (index >= 0) list[index] = saved;
                else list.Add(saved);
            });
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0), Children = { save, cancel } };
        var run = new Button { Content = L.T("Run now"), Margin = new Thickness(0, 0, 8, 0), ToolTip = L.T("Does the actions once, to try them.") };
        run.Click += (_, _) => AppServices.Automations.RunNow(draft);
        buttons.Children.Add(run);
        if (!_draftIsNew)
        {
            var delete = new Button { Content = L.T("Delete") };
            delete.Click += (_, _) =>
            {
                AppServices.Automations.Reset(draft.Id);
                var id = draft.Id;
                _draft = null;
                SaveAutomations(list => list.RemoveAll(x => x.Id == id));
            };
            buttons.Children.Add(delete);
        }
        panel.Children.Add(buttons);
        Validate();

        var card = new Border
        {
            Padding = new Thickness(20, 12, 20, 16),
            Margin = new Thickness(0, 0, 0, 8),
            CornerRadius = new CornerRadius(6),
            Child = panel,
        };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        return card;
    }

    private static TextBlock Heading(string text)
    {
        var block = new TextBlock { Text = L.T(text), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 6) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        return block;
    }

    private static FrameworkElement Line(params FrameworkElement[] parts)
    {
        var line = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        foreach (var part in parts)
        {
            part.Margin = new Thickness(0, 0, 8, 4);
            part.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(part);
        }
        return line;
    }

    private static Button RemoveButton(Action remove)
    {
        var button = new Button { Content = "", Width = 30, Height = 30, ToolTip = L.T("Remove") };
        button.SetResourceReference(FontFamilyProperty, "IconFont");
        button.Click += (_, _) => remove();
        return button;
    }

    private static ComboBox KindBox(IEnumerable<string> kinds, Func<string, string> label, string selected)
    {
        var box = new ComboBox { MinWidth = 220 };
        foreach (var kind in kinds)
        {
            var item = new ComboBoxItem { Content = label(kind), Tag = kind };
            box.Items.Add(item);
            if (kind == selected) box.SelectedItem = item;
        }
        if (box.SelectedIndex < 0) box.SelectedIndex = 0;
        return box;
    }

    private static TextBox Field(string? text, double width, Action<string> changed, string? hint = null)
    {
        var box = new TextBox { Width = width, MinHeight = 30, VerticalContentAlignment = VerticalAlignment.Center, Text = text ?? "", ToolTip = hint };
        box.TextChanged += (_, _) => changed(box.Text);
        return box;
    }

    /// <summary>An editable list: suggestions to pick from, or type anything.</summary>
    private static ComboBox Suggest(string? text, IEnumerable<string> suggestions, double width, Action<string> changed, string? hint = null)
    {
        var box = new ComboBox { IsEditable = true, Width = width, Text = text ?? "", ToolTip = hint };
        foreach (var s in suggestions.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.OrdinalIgnoreCase)) box.Items.Add(s);
        box.Text = text ?? "";
        box.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => changed(box.Text)));
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is string s) changed(s); };
        return box;
    }

    private static ComboBox Choice<T>(IEnumerable<(T Value, string Label)> options, object? current, Action<T> changed)
    {
        var box = new ComboBox { MinWidth = 120 };
        foreach (var (value, label) in options)
        {
            var item = new ComboBoxItem { Content = label, Tag = value };
            box.Items.Add(item);
            if (Equals(value, current)) box.SelectedItem = item;
        }
        if (box.SelectedIndex < 0 && box.Items.Count > 0)
        {
            box.SelectedIndex = 0;
            if (box.SelectedItem is ComboBoxItem { Tag: T first }) changed(first);
        }
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is ComboBoxItem { Tag: T value }) changed(value); };
        return box;
    }

    private static CheckBox Weekdays(AutomationState state, Action validate)
    {
        var box = new CheckBox { Content = L.T("Weekdays only"), IsChecked = state.WeekdaysOnly };
        box.Click += (_, _) => { state.WeekdaysOnly = box.IsChecked == true; validate(); };
        return box;
    }

    private static IEnumerable<string> RunningAppNames()
    {
        var names = new List<string>();
        try
        {
            foreach (var group in AppServices.Shell.RunningApps.Groups)
                foreach (var window in group.Windows)
                    if (!string.IsNullOrEmpty(window.WinFileName)) names.Add(ProfileRules.NormalizeApp(window.WinFileName));
        }
        catch
        {
            // The shell isn't ready: type the name.
        }
        return names;
    }

    private static IEnumerable<string> AudioDeviceNames()
    {
        try { return AppServices.Audio.Devices.Select(d => d.Name).ToList(); }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>The fields a trigger or condition needs.</summary>
    private void StateEditor(Panel target, AutomationState state, Action validate)
    {
        target.Children.Clear();
        void Add(FrameworkElement element)
        {
            element.Margin = new Thickness(0, 0, 8, 4);
            element.VerticalAlignment = VerticalAlignment.Center;
            target.Children.Add(element);
        }
        void Text(string value) { state.Text = value.Trim().Length == 0 ? null : value.Trim(); validate(); }

        switch (state.Kind)
        {
            case AutomationKinds.AppOpen or AutomationKinds.AppClosed:
                Add(Suggest(state.Text, RunningAppNames(), 180, Text, L.T("Executable name, for example steam or cs2. The profile stays while any of its windows is open.")));
                break;
            case AutomationKinds.At:
                state.Text ??= "08:30";
                Add(Field(state.Text, 70, Text, "08:30"));
                Add(Weekdays(state, validate));
                break;
            case AutomationKinds.Hours:
                state.Text ??= "09:00";
                state.To ??= "17:00";
                Add(Field(state.Text, 70, Text, "09:00"));
                Add(new TextBlock { Text = L.T("and") });
                Add(Field(state.To, 70, v => { state.To = v.Trim(); validate(); }, "17:30"));
                Add(Weekdays(state, validate));
                break;
            case AutomationKinds.DeviceOn or AutomationKinds.DeviceOff:
            {
                var box = Suggest(state.Text, AudioDeviceNames(), 220, Text, L.T("Part of the device's name, as Windows shows it."));
                Add(box);
                _ = FillBluetoothNames(box);
                break;
            }
            case AutomationKinds.WifiOn or AutomationKinds.WifiOff:
                Add(Field(state.Text, 180, Text, L.T("The network's name; leave empty for any network.")));
                break;
            case AutomationKinds.BatteryBelow:
                state.Number ??= 20;
                Add(Choice(new[] { 50, 30, 20, 15, 10, 5 }.Select(n => (n, $"{n}%")), state.Number, n => { state.Number = n; validate(); }));
                break;
            case AutomationKinds.Displays:
                state.Number ??= 2;
                Add(Choice(Enumerable.Range(1, 4).Select(n => (n, n == 1 ? L.T("1 display") : L.T("{0} displays", n))), state.Number, n => { state.Number = n; validate(); }));
                break;
            case AutomationKinds.Shortcut:
            {
                var box = new HotkeyBox { Gesture = HotkeyGesture.Parse(state.Text) };
                box.GestureChanged += g => { state.Text = g?.ToString(); validate(); };
                Add(box);
                break;
            }
        }
    }

    private static async Task FillBluetoothNames(ComboBox box)
    {
        try
        {
            foreach (var device in await AppServices.BluetoothDevices.PairedAsync())
                if (!box.Items.Contains(device.Name)) box.Items.Add(device.Name);
        }
        catch
        {
            // No Bluetooth: audio devices and typing are enough.
        }
    }

    /// <summary>The fields an action needs.</summary>
    private void ActionEditor(Panel target, AutomationAction action, Action validate)
    {
        target.Children.Clear();
        void Add(FrameworkElement element)
        {
            element.Margin = new Thickness(0, 0, 8, 4);
            element.VerticalAlignment = VerticalAlignment.Center;
            target.Children.Add(element);
        }
        void Text(string value) { action.Text = value.Trim().Length == 0 ? null : value.Trim(); validate(); }

        switch (action.Kind)
        {
            case AutomationKinds.Profile:
                if (_config.Profiles.Count == 0)
                {
                    var note = new TextBlock { Text = L.T("Save a profile first in Settings › Profiles."), TextWrapping = TextWrapping.Wrap };
                    note.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
                    Add(note);
                }
                else
                {
                    Add(Choice(_config.Profiles.Select(p => (p.Id, p.Name)), action.Text, id => { action.Text = id; validate(); }));
                }
                break;
            case AutomationKinds.OpenApp:
            {
                Add(Field(action.Text, 240, Text, L.T("An app's path or name, for example notepad")));
                var browse = new Button { Content = L.T("Browse…") };
                browse.Click += (_, _) =>
                {
                    var dialog = new Microsoft.Win32.OpenFileDialog { Filter = L.T("Programs") + " (*.exe;*.lnk)|*.exe;*.lnk|" + L.T("All files") + "|*.*" };
                    if (dialog.ShowDialog(this) == true && target.Children[0] is TextBox box) box.Text = dialog.FileName;
                };
                Add(browse);
                break;
            }
            case AutomationKinds.OpenLink:
                Add(Field(action.Text, 280, Text, "https://… " + L.T("or") + " ms-settings:…"));
                break;
            case AutomationKinds.Volume:
                action.Number ??= 50;
                Add(Choice(Enumerable.Range(0, 11).Select(n => (n * 10, $"{n * 10}%")), action.Number, n => { action.Number = n; validate(); }));
                break;
            case AutomationKinds.Mute:
                action.Number ??= 1;
                Add(Choice(new[] { (1, L.T("Mute")), (0, L.T("Unmute")) }, action.Number, n => { action.Number = n; validate(); }));
                break;
            case AutomationKinds.SoundOutput:
                Add(Suggest(action.Text, AudioDeviceNames(), 240, Text, L.T("Part of the device's name, as Windows shows it.")));
                break;
            case AutomationKinds.PowerMode:
                Add(Choice(Enum.GetValues<PowerMode>().Select(m => (m.ToString(), L.T(PowerModeOverlays.EnglishName(m)))), action.Text ?? nameof(PowerMode.Balanced),
                    m => { action.Text = m; validate(); }));
                break;
            case AutomationKinds.Theme:
                action.Number ??= 1;
                Add(Choice(new[] { (1, L.T("Dark")), (0, L.T("Light")) }, action.Number, n => { action.Number = n; validate(); }));
                break;
            case AutomationKinds.StageManager:
                action.Number ??= 1;
                Add(Choice(new[] { (1, L.T("On")), (0, L.T("Off")) }, action.Number, n => { action.Number = n; validate(); }));
                break;
            case AutomationKinds.Focus:
                action.Number ??= -1;
                Add(Choice(new[] { -1, 25, 50, 90, 0 }.Select(n => (n, AutomationText.FocusChoice(n))), action.Number, n => { action.Number = n; validate(); }));
                break;
            case AutomationKinds.Alert:
                Add(Field(action.Text, 200, Text, L.T("Title")));
                Add(Field(action.Detail, 240, v => { action.Detail = v.Trim().Length == 0 ? null : v.Trim(); validate(); }, L.T("Detail (optional)")));
                break;
        }
    }
}
