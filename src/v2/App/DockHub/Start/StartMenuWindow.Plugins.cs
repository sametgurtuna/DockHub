using System.Text.Json;
using System.Text.Json.Nodes;
using DockHub.Core.Design;
using DockHub.Core.Diagnostics;
using DockHub.Core.Plugins;
using DockHub.Core.Start;
using DockHub.Platform;
using DockHub.UI.Design;
using DockHub.Web;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using VirtualKey = Windows.System.VirtualKey;

namespace DockHub.Start;

/// <summary>
/// 1.x's launcher plugins in the Start menu: their commands are among the search's rows, and opening one puts the menu in
/// that plugin's mode (its name in the search box): what is typed goes to the plugin, which answers with a list or a form.
/// Enter runs a row's first action, Ctrl+Enter its second; Esc, or Backspace in an empty box, goes back.
/// </summary>
internal sealed partial class StartMenuWindow
{
    private const string PluginPrefix = "plugin:";
    private static readonly TimeSpan PluginDelay = TimeSpan.FromMilliseconds(150);

    private readonly Dictionary<string, Func<JsonNode?>> _formValues = [];
    private PluginManifest? _plugin;
    private PluginCommand? _command;
    private PluginView? _view;
    private DispatcherQueueTimer? _pluginTimer;
    private string? _pluginQuery;
    private int _pluginCall;
    private Border? _pluginChip;
    private FontIcon? _searchIcon;

    /// <summary>Measurement: the plugin's command shown now, and its rows.</summary>
    public string? PluginMode => _command?.Id;

    public IReadOnlyList<string> PluginRows => _plugin is null ? [] : _results.Select(r => r.Hit.Title).ToArray();

    public PluginViewKind? PluginShows => _view?.Kind;

    // ---------------------------------------------------------------- Among the results

    private IEnumerable<StartEntry> PluginCommands()
    {
        foreach (var plugin in _host.Plugins.Catalog.Enabled)
            foreach (var command in plugin.Commands)
                yield return new(PluginPrefix + plugin.Id + "/" + command.Id, command.Title, $"{command.Keywords} {command.Alias} {plugin.Name}");
    }

    private (PluginManifest Plugin, PluginCommand Command)? FindPlugin(StartHit hit)
    {
        if (hit.Kind != StartHitKind.Command || !hit.Target.StartsWith(PluginPrefix, StringComparison.Ordinal)) return null;
        string[] parts = hit.Target[PluginPrefix.Length..].Split('/', 2);
        return _host.Plugins.Catalog.Find(parts[0]) is { } plugin && plugin.Commands.FirstOrDefault(c => c.Id == parts[1]) is { } command ? (plugin, command) : null;
    }

    private static string DetailOf(PluginManifest plugin, PluginCommand command) =>
        command.Subtitle ?? (command.Alias is { } alias ? $"{plugin.Name} · {alias}" : plugin.Name);

    /// <summary>"gh dockhub": an alias and a space opens that command with the rest as its query.</summary>
    private bool OpenByAlias(string text)
    {
        int space = text.IndexOf(' ');
        if (space <= 0) return false;
        string alias = text[..space].ToLowerInvariant();
        foreach (var plugin in _host.Plugins.Catalog.Enabled)
            if (plugin.Commands.FirstOrDefault(c => c.HasView && c.Alias == alias) is { } command)
            {
                EnterPlugin(plugin, command, text[(space + 1)..]);
                return true;
            }
        return false;
    }

    private void RunPlugin(PluginManifest plugin, PluginCommand command)
    {
        if (command.HasView)
        {
            EnterPlugin(plugin, command, "");
            return;
        }
        Close();
        _ = _host.Plugins.RunQuietlyAsync(plugin, command);
    }

    // ---------------------------------------------------------------- The mode

    private void EnterPlugin(PluginManifest plugin, PluginCommand command, string query)
    {
        _plugin = plugin;
        _command = command;
        _view = null;
        _pluginQuery = null;
        _fileTimer.Stop();
        _fileSearch?.Cancel();
        ShowChip();
        ShowMessage(Strings.L("Loading…"));
        if (_search.Text == query) PluginSearch(query);
        else
        {
            // The change asks the plugin (Fill).
            _search.Text = query;
            _search.SelectionStart = query.Length;
        }
        _search.Focus(FocusState.Programmatic);
    }

    private void LeavePlugin()
    {
        _plugin = null;
        _command = null;
        _view = null;
        _pluginCall++;
        _pluginTimer?.Stop();
        ShowChip();
        if (_search.Text.Length > 0) _search.Text = "";
        else Fill();
        _search.Focus(FocusState.Programmatic);
    }

    /// <summary>The command's name inside the search box, in the search icon's place.</summary>
    private void ShowChip()
    {
        if (_pluginChip is null || _searchIcon is null) return;
        bool on = _command is not null;
        _searchIcon.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        _pluginChip.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        double left = 38;
        if (_command is { } command)
        {
            _pluginChip.Child = _kit.Text(command.Title, TypeRamp.Caption, strong: true);
            _pluginChip.Measure(new Windows.Foundation.Size(260, 40));
            left = _pluginChip.DesiredSize.Width + 10;
        }
        _search.Padding = new Thickness(left, 9, _search.Padding.Right, 0);
        _search.PlaceholderText = _command is null ? Strings.SearchApps
            : _view?.Placeholder ?? _command.Placeholder ?? Strings.L("Type to search {0}", _plugin!.Name);
    }

    private Border PluginChip()
    {
        var chip = new Border
        {
            CornerRadius = new CornerRadius(Radius.Item - 3),
            Padding = new Thickness(9, 5, 9, 5),
            Margin = new Thickness(7, 0, 0, 0),
            MaxWidth = 250,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Of(_palette.Highlight),
            Visibility = Visibility.Collapsed,
        };
        string back = Strings.L("Back to all results (Esc)");
        ToolTipService.SetToolTip(chip, back);
        AutomationProperties.SetName(chip, back);
        chip.Tapped += (_, _) => LeavePlugin();
        return chip;
    }

    /// <summary>Asks the plugin once typing pauses; a form isn't replaced by what is typed.</summary>
    private void PluginSearch(string query)
    {
        if (_view?.Kind == PluginViewKind.Form) return;
        if (query == _pluginQuery)
        {
            if (_view is not null) ShowView(_view);
            return;
        }
        _pluginQuery = query;
        if (_pluginTimer is null)
        {
            _pluginTimer = _host.Ui.CreateTimer();
            _pluginTimer.Interval = PluginDelay;
            _pluginTimer.IsRepeating = false;
            _pluginTimer.Tick += (_, _) =>
            {
                if (!_closed && _plugin is { } plugin && _command is { } command)
                    _ = ShowAsync(_host.Plugins.RunAsync(plugin, command.Id, _pluginQuery ?? ""));
            };
        }
        _pluginTimer.Stop();
        _pluginTimer.Start();
    }

    /// <summary>Shows what the plugin answers, unless something newer was asked meanwhile.</summary>
    private async Task ShowAsync(Task<PluginView> asked)
    {
        int call = ++_pluginCall;
        try
        {
            var view = await asked;
            if (call == _pluginCall && !_closed && _plugin is not null) ShowView(view);
        }
        catch (Exception e)
        {
            Log.Error("start menu plugin", e);
        }
    }

    private void ShowView(PluginView view)
    {
        _view = view;
        switch (view.Kind)
        {
            case PluginViewKind.Close:
                Close();
                return;
            case PluginViewKind.Problem:
                ShowMessage(view.Error ?? Strings.L("The plugin failed."));
                return;
            case PluginViewKind.Form:
                ShowForm(view);
                return;
        }
        ShowChip();
        if (view.Items.Count == 0)
        {
            ShowMessage(view.Empty ?? Strings.L("No results"));
            return;
        }
        _content.Children.Clear();
        _results.Clear();
        _scroll.ChangeView(null, 0, null, true);
        string? fallback = _command?.Icon ?? _plugin?.Icon;
        for (int i = 0; i < view.Items.Count; i++) _content.Children.Add(PluginRow(view.Items[i], i, fallback));
        Select(0);
    }

    private void ShowMessage(string text)
    {
        _content.Children.Clear();
        _results.Clear();
        _content.Children.Add(Note(text));
    }

    private UIElement PluginIcon(string? icon)
    {
        var (glyph, emoji) = PluginRules.Icon(icon);
        return emoji is not null
            ? new TextBlock { Text = emoji, FontSize = 20, Width = 28, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            : _kit.Disc(glyph ?? Glyphs.Command, 28, _palette.Track, _palette.Text);
    }

    private Border PluginRow(PluginItem item, int index, string? fallback)
    {
        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _kit.Text(item.Title) } };
        string detail = item.Subtitle.Length > 0 ? item.Subtitle : ActionHint(item);
        if (detail.Length > 0) lines.Children.Add(_kit.Text(detail, TypeRamp.Caption, _palette.TextDim));
        var grid = new Grid { ColumnSpacing = Spacing.M };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = (FrameworkElement)PluginIcon(item.Icon ?? fallback);
        Grid.SetColumn(lines, 1);
        grid.Children.Add(icon);
        grid.Children.Add(lines);
        if (item.Accessory is { } accessory)
        {
            var mark = _kit.Text(accessory, TypeRamp.Caption, _palette.TextDim);
            mark.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(mark, 2);
            grid.Children.Add(mark);
        }
        var row = _kit.Row(grid);
        ToolTipService.SetToolTip(row, item.Subtitle.Length > 0 && item.Actions.Count > 0 ? item.Title + "\n" + ActionHint(item) : item.Title);
        var hit = new StartHit(StartHitKind.Command, item.Title, null, index.ToString(System.Globalization.CultureInfo.InvariantCulture), 0);
        _results.Add((hit, row));
        _kit.Hover(row, () => RunItem(hit, second: false), () => RestOf(row));
        if (item.Actions.Count > 1)
            row.RightTapped += (_, e) =>
            {
                e.Handled = true;
                var menu = new MenuFlyout();
                foreach (var action in item.Actions)
                {
                    var entry = new MenuFlyoutItem { Text = action.Title ?? DefaultTitle(action) };
                    entry.Click += (_, _) => DoAction(action);
                    menu.Items.Add(entry);
                }
                // The menu holds the focus while it is open: that isn't leaving the Start menu.
                _holdOpen++;
                menu.Closed += (_, _) => _holdOpen--;
                menu.ShowAt(row, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = e.GetPosition(row) });
            };
        return row;
    }

    private static string ActionHint(PluginItem item)
    {
        if (item.Actions.Count == 0) return "";
        string first = item.Actions[0].Title ?? DefaultTitle(item.Actions[0]);
        return item.Actions.Count > 1
            ? Strings.L("Enter: {0} · Ctrl+Enter: {1}", first, item.Actions[1].Title ?? DefaultTitle(item.Actions[1]))
            : Strings.L("Enter: {0}", first);
    }

    private static string DefaultTitle(PluginAction action) => action.Type switch
    {
        "copy" => Strings.L("Copy"),
        "paste" => Strings.L("Paste"),
        "open" => Strings.L("Open"),
        _ => Strings.L("Run"),
    };

    private void RunItem(StartHit hit, bool second)
    {
        if (_view is not { Kind: PluginViewKind.List } view || !int.TryParse(hit.Target, out int index) || index >= view.Items.Count) return;
        var actions = view.Items[index].Actions;
        if (actions.Count > 0) DoAction(second && actions.Count > 1 ? actions[1] : actions[0]);
    }

    private void DoAction(PluginAction action)
    {
        switch (action.Type)
        {
            case "copy":
                Close();
                WebViews.Copy(action.Value);
                break;
            case "paste":
                Close();
                WebViews.Copy(action.Value);
                // The window behind the menu needs a moment to take the keyboard back.
                var timer = _host.Ui.CreateTimer();
                timer.Interval = TimeSpan.FromMilliseconds(150);
                timer.IsRepeating = false;
                timer.Tick += (_, _) => ScriptWindow.Paste();
                timer.Start();
                break;
            case "open":
                Close();
                ShellLaunch.Start(action.Value);
                break;
            case "run" when _plugin is { } plugin:
                _pluginTimer?.Stop();
                ShowMessage(Strings.L("Working…"));
                _ = ShowAsync(_host.Plugins.ActionAsync(plugin, action.Value, action.Data, null));
                break;
        }
    }

    /// <summary>Hidden while something of the screen is picked, then back with the focus.</summary>
    public void StepAside(bool aside)
    {
        if (_closed) return;
        if (aside)
        {
            _holdOpen++;
            _window.AppWindow.Hide();
            return;
        }
        _window.AppWindow.Show();
        _window.Activate();
        WindowTracker.Activate(_hwnd);
        _holdOpen--;
        _search.Focus(FocusState.Programmatic);
    }

    // ---------------------------------------------------------------- Forms

    private void ShowForm(PluginView view)
    {
        _content.Children.Clear();
        _results.Clear();
        _formValues.Clear();
        if (view.Title is { } title) _content.Children.Add(Heading(title));
        Control? first = null;
        foreach (var field in view.Fields)
        {
            Control input;
            string? text = field.Value is JsonValue v && v.TryGetValue<string>(out var s) ? s : field.Value?.ToJsonString();
            switch (field.Type)
            {
                case "toggle":
                    var toggle = new CheckBox { Content = field.Label, IsChecked = field.Value?.GetValueKind() == JsonValueKind.True };
                    _formValues[field.Id] = () => JsonValue.Create(toggle.IsChecked == true);
                    input = toggle;
                    break;
                case "choice":
                    var box = new ComboBox { Header = field.Label, MinWidth = 220 };
                    foreach (string option in field.Options!) box.Items.Add(option);
                    box.SelectedIndex = Math.Max(0, field.Options.ToList().IndexOf(text ?? ""));
                    // Its list is a window of its own.
                    box.DropDownOpened += (_, _) => _holdOpen++;
                    box.DropDownClosed += (_, _) => _holdOpen--;
                    _formValues[field.Id] = () => JsonValue.Create(box.SelectedItem as string);
                    input = box;
                    break;
                default:
                    bool lines = field.Type == "textarea";
                    var edit = new TextBox
                    {
                        Header = field.Label,
                        Text = text ?? "",
                        PlaceholderText = field.Placeholder ?? "",
                        AcceptsReturn = lines,
                        TextWrapping = lines ? TextWrapping.Wrap : TextWrapping.NoWrap,
                        MinHeight = lines ? 90 : 0,
                        MaxHeight = lines ? 200 : double.PositiveInfinity,
                    };
                    _formValues[field.Id] = () => JsonValue.Create(edit.Text);
                    input = edit;
                    break;
            }
            input.Margin = new Thickness(0, 4, 0, 4);
            _content.Children.Add(input);
            first ??= input;
        }
        var submit = _kit.Pill(view.SubmitTitle ?? Strings.L("Submit"), SubmitForm, accent: true);
        submit.Margin = new Thickness(0, 10, 0, 8);
        submit.HorizontalAlignment = HorizontalAlignment.Left;
        ToolTipService.SetToolTip(submit, "Ctrl+Enter");
        _content.Children.Add(submit);
        _content.UpdateLayout();
        first?.Focus(FocusState.Programmatic);
    }

    private void SubmitForm()
    {
        if (_plugin is not { } plugin || _view is not { Kind: PluginViewKind.Form, Submit: { } submit }) return;
        var values = new JsonObject();
        foreach (var (id, read) in _formValues) values[id] = read();
        _view = null;
        _search.Focus(FocusState.Programmatic);
        ShowMessage(Strings.L("Working…"));
        _ = ShowAsync(_host.Plugins.ActionAsync(plugin, submit, null, values));
    }

    // ---------------------------------------------------------------- Keys

    /// <summary>The keys that work differently inside a plugin; true when taken.</summary>
    private bool OnPluginKey(KeyRoutedEventArgs e)
    {
        if (_plugin is null) return false;
        bool form = _view?.Kind == PluginViewKind.Form;
        object? focused = FocusManager.GetFocusedElement(_root.XamlRoot);
        switch (e.Key)
        {
            case VirtualKey.Escape when !form && _search.Text.Length > 0:
                _search.Text = "";
                break;
            case VirtualKey.Escape:
            case VirtualKey.Back when ReferenceEquals(focused, _search) && _search.Text.Length == 0:
                LeavePlugin();
                break;
            // A line break in a text field, a button or a list keeps its Enter; Ctrl+Enter sends the form from anywhere.
            case VirtualKey.Enter when form && (IsDown(VirtualKey.Control) || focused is TextBox { AcceptsReturn: false }):
                SubmitForm();
                break;
            default:
                return form;
        }
        e.Handled = true;
        return true;
    }
}
