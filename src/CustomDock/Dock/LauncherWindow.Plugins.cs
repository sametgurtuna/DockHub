using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CustomDock.Core;
using CustomDock.Native;
using CustomDock.Plugins;

namespace CustomDock.Dock;

/// <summary>
/// Launcher plugins: their commands appear among the results, and opening one puts the launcher in that plugin's
/// mode (a chip before the text box): what is typed goes to the plugin, which answers with a list or a form.
/// Enter runs an item's first action, Ctrl+Enter its second; Esc or Backspace in an empty box goes back.
/// </summary>
public sealed partial class LauncherWindow
{
    private static readonly TimeSpan PluginDelay = TimeSpan.FromMilliseconds(150);

    private readonly Border _pluginChip;
    private readonly StackPanel _form;
    private PluginManifest? _plugin;
    private PluginCommand? _command;
    private PluginView? _view;
    private DispatcherTimer? _pluginTimer;
    private string _pluginQuery = "";
    private int _pluginCall;
    private readonly Dictionary<string, Func<JsonNode?>> _formValues = new();

    private Border BuildPluginChip()
    {
        var text = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        var chip = new Border
        {
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = text,
            Cursor = Cursors.Hand,
            ToolTip = L.T("Back to all results (Esc)"),
        };
        chip.SetResourceReference(Border.BackgroundProperty, "SubtleFillHoverBrush");
        chip.MouseLeftButtonUp += (_, _) => LeavePlugin();
        return chip;
    }

    // ------------------------------------------------------------------ Commands among the results

    private static IEnumerable<LauncherResult> PluginCommands()
    {
        foreach (var plugin in PluginCatalog.Enabled)
        {
            foreach (var command in plugin.Commands)
            {
                var (glyph, emoji) = PluginRules.Icon(command.Icon ?? plugin.Icon);
                var p = plugin;
                var c = command;
                yield return new LauncherResult
                {
                    Title = command.Title,
                    Subtitle = command.Subtitle ?? (command.Alias is { } alias ? $"{plugin.Name} · {alias}" : plugin.Name),
                    Keywords = $"{command.Keywords} {command.Alias} {plugin.Name}",
                    Glyph = glyph ?? "",
                    Emoji = emoji,
                    Weight = 2,
                    StaysOpen = command.HasView,
                    Run = admin =>
                    {
                        if (s_instance is { } launcher && c.HasView) launcher.EnterPlugin(p, c, "");
                        else _ = RunActionCommandAsync(p, c);
                    },
                };
            }
        }
    }

    /// <summary>"gh dockhub": an alias and a space opens that command with the rest as its query.</summary>
    private bool OpenByAlias(string text)
    {
        int space = text.IndexOf(' ');
        if (space <= 0) return false;
        string alias = text[..space].ToLowerInvariant();
        foreach (var plugin in PluginCatalog.Enabled)
            foreach (var command in plugin.Commands)
                if (command.HasView && command.Alias == alias)
                {
                    EnterPlugin(plugin, command, text[(space + 1)..]);
                    return true;
                }
        return false;
    }

    private static async Task RunActionCommandAsync(PluginManifest plugin, PluginCommand command)
    {
        var view = await PluginHost.For(plugin).RunAsync(command.Id, "");
        if (view.Kind == PluginViewKind.Problem)
            AppServices.Notifications.Show(plugin.Name, view.Error ?? L.T("The plugin failed."), "plugin");
    }

    // ------------------------------------------------------------------ Plugin mode

    private void EnterPlugin(PluginManifest plugin, PluginCommand command, string query)
    {
        _plugin = plugin;
        _command = command;
        _view = null;
        _pluginQuery = "\0";
        _asyncTimer?.Stop();
        _asyncSearch?.Cancel();
        ((TextBlock)_pluginChip.Child).Text = command.Title;
        _pluginChip.Visibility = Visibility.Visible;
        _hint.Text = command.Placeholder ?? L.T("Type to search {0}", plugin.Name);
        ShowRows(new[] { Message(L.T("Loading…"), "") });
        if (_query.Text == query) PluginSearch(query);
        else
        {
            _query.Text = query;
            _query.CaretIndex = query.Length;
        }
    }

    private void LeavePlugin()
    {
        _plugin = null;
        _command = null;
        _view = null;
        _pluginCall++;
        _pluginTimer?.Stop();
        _pluginChip.Visibility = Visibility.Collapsed;
        _form.Visibility = Visibility.Collapsed;
        _form.Children.Clear();
        _list.Visibility = Visibility.Visible;
        _hint.Text = L.T("Search apps, files and settings, calculate, or type : for emoji");
        if (_query.Text.Length > 0) _query.Clear();
        else Search();
        _query.Focus();
    }

    /// <summary>Asks the plugin again once typing pauses.</summary>
    private void PluginSearch(string query)
    {
        _hint.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_view?.Kind == PluginViewKind.Form || query == _pluginQuery) return;
        _pluginQuery = query;
        if (_pluginTimer is null)
        {
            _pluginTimer = new DispatcherTimer { Interval = PluginDelay };
            _pluginTimer.Tick += (_, _) =>
            {
                _pluginTimer.Stop();
                if (_plugin is { } plugin && _command is { } command)
                    _ = ShowAsync(() => PluginHost.For(plugin).RunAsync(command.Id, _pluginQuery));
            };
        }
        _pluginTimer.Stop();
        _pluginTimer.Start();
    }

    /// <summary>Shows what the plugin answers, unless something newer was asked meanwhile.</summary>
    private async Task ShowAsync(Func<Task<PluginView>> ask)
    {
        int call = ++_pluginCall;
        var view = await ask();
        if (call != _pluginCall || _closing || _plugin is null) return;
        ShowView(view);
    }

    private void ShowView(PluginView view)
    {
        _view = view;
        _form.Visibility = Visibility.Collapsed;
        _list.Visibility = Visibility.Visible;
        switch (view.Kind)
        {
            case PluginViewKind.Close:
                CloseLauncher();
                return;
            case PluginViewKind.Problem:
                ShowRows(new[] { Message(view.Error ?? L.T("The plugin failed."), "") });
                return;
            case PluginViewKind.Form:
                ShowForm(view);
                return;
        }
        if (view.Placeholder is { } placeholder) _hint.Text = placeholder;
        if (view.Items.Count == 0)
        {
            ShowRows(new[] { Message(view.Empty ?? L.T("No results"), "") });
            return;
        }
        var fallback = _command?.Icon ?? _plugin?.Icon;
        ShowRows(view.Items.Select(item =>
        {
            var (glyph, emoji) = PluginRules.Icon(item.Icon ?? fallback);
            var first = item.Actions.FirstOrDefault();
            return new LauncherResult
            {
                Title = item.Title,
                Subtitle = item.Subtitle.Length > 0 ? item.Subtitle : ActionHint(item),
                Glyph = glyph ?? "",
                Emoji = emoji,
                Accessory = item.Accessory,
                StaysOpen = true,
                Run = second =>
                {
                    var action = second && item.Actions.Count > 1 ? item.Actions[1] : first;
                    if (action is not null) DoAction(action);
                },
            };
        }).ToList());
    }

    private static string ActionHint(PluginItem item)
    {
        if (item.Actions.Count == 0) return "";
        string first = item.Actions[0].Title ?? DefaultTitle(item.Actions[0]);
        return item.Actions.Count > 1
            ? L.T("Enter: {0} · Ctrl+Enter: {1}", first, item.Actions[1].Title ?? DefaultTitle(item.Actions[1]))
            : L.T("Enter: {0}", first);
    }

    private static string DefaultTitle(PluginAction action) => action.Type switch
    {
        "copy" => L.T("Copy"),
        "paste" => L.T("Paste"),
        "open" => L.T("Open"),
        _ => L.T("Run"),
    };

    private static LauncherResult Message(string text, string glyph)
        => new() { Title = text, Glyph = glyph, StaysOpen = true, Run = _ => { } };

    private void ShowRows(IReadOnlyList<LauncherResult> rows)
    {
        _results = rows.ToList();
        _list.Items.Clear();
        foreach (var row in _results) _list.Items.Add(BuildRow(row));
        _list.SelectedIndex = _results.Count > 0 ? 0 : -1;
    }

    private void DoAction(PluginAction action)
    {
        switch (action.Type)
        {
            case "copy":
                CloseLauncher();
                Clipboard.SetText(action.Value);
                break;
            case "paste":
                CloseLauncher();
                Clipboard.SetText(action.Value);
                // Give the window behind the launcher a moment to take the keyboard back.
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    InputHelper.SendKeyCombo(InputHelper.VK_CONTROL, InputHelper.VK_V);
                };
                timer.Start();
                break;
            case "open":
                CloseLauncher();
                Open(action.Value);
                break;
            case "run" when _plugin is { } plugin:
                ShowRows(new[] { Message(L.T("Working…"), "") });
                _ = ShowAsync(() => PluginHost.For(plugin).ActionAsync(action.Value, action.Data, null));
                break;
        }
    }

    // ------------------------------------------------------------------ Forms

    private void ShowForm(PluginView view)
    {
        _list.Visibility = Visibility.Collapsed;
        _results = new List<LauncherResult>();
        _list.Items.Clear();
        _form.Children.Clear();
        _formValues.Clear();
        _form.Visibility = Visibility.Visible;
        if (view.Title is { } title)
        {
            var heading = new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) };
            heading.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            _form.Children.Add(heading);
        }

        FrameworkElement? firstInput = null;
        foreach (var field in view.Fields)
        {
            var label = new TextBlock { Text = field.Label, FontSize = 12, Margin = new Thickness(0, 6, 0, 4) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            FrameworkElement input;
            switch (field.Type)
            {
                case "toggle":
                {
                    var box = new CheckBox { Content = field.Label, IsChecked = field.Value?.GetValueKind() == System.Text.Json.JsonValueKind.True, Margin = new Thickness(0, 8, 0, 2) };
                    _formValues[field.Id] = () => JsonValue.Create(box.IsChecked == true);
                    input = box;
                    break;
                }
                case "choice":
                {
                    var combo = new ComboBox { ItemsSource = field.Options, MinWidth = 200, HorizontalAlignment = HorizontalAlignment.Left };
                    string? current = field.Value is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
                    combo.SelectedItem = current is not null && field.Options!.Contains(current) ? current : field.Options![0];
                    _formValues[field.Id] = () => JsonValue.Create(combo.SelectedItem as string);
                    _form.Children.Add(label);
                    input = combo;
                    break;
                }
                default:
                {
                    bool multiLine = field.Type == "textarea";
                    var text = new TextBox
                    {
                        Text = field.Value is JsonValue v && v.TryGetValue<string>(out var s) ? s : field.Value?.ToJsonString() ?? "",
                        AcceptsReturn = multiLine,
                        TextWrapping = multiLine ? TextWrapping.Wrap : TextWrapping.NoWrap,
                        MinHeight = multiLine ? 80 : 0,
                        MaxHeight = multiLine ? 200 : double.PositiveInfinity,
                        VerticalScrollBarVisibility = multiLine ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
                        ToolTip = field.Placeholder,
                    };
                    _formValues[field.Id] = () => JsonValue.Create(text.Text);
                    _form.Children.Add(label);
                    input = text;
                    break;
                }
            }
            input.PreviewKeyDown += OnFormKeyDown;
            _form.Children.Add(input);
            firstInput ??= input;
        }

        var submit = new Button
        {
            Content = view.SubmitTitle ?? L.T("Submit"),
            Margin = new Thickness(0, 14, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(16, 6, 16, 6),
            ToolTip = L.T("Ctrl+Enter"),
        };
        submit.SetResourceReference(StyleProperty, "AccentButton");
        submit.Click += (_, _) => SubmitForm();
        _form.Children.Add(submit);
        firstInput?.Focus();
    }

    private void OnFormKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || sender is not TextBox { AcceptsReturn: true }))
        {
            SubmitForm();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            LeavePlugin();
            e.Handled = true;
        }
    }

    private void SubmitForm()
    {
        if (_plugin is not { } plugin || _view is not { Kind: PluginViewKind.Form, Submit: { } submit }) return;
        var values = new JsonObject();
        foreach (var (id, read) in _formValues) values[id] = read();
        _form.Visibility = Visibility.Collapsed;
        _list.Visibility = Visibility.Visible;
        _view = null;
        _query.Focus();
        ShowRows(new[] { Message(L.T("Working…"), "") });
        _ = ShowAsync(() => PluginHost.For(plugin).ActionAsync(submit, null, values));
    }

    // ------------------------------------------------------------------ Keys

    /// <summary>Handles the keys that work differently inside a plugin; true when handled.</summary>
    private bool OnPluginKeyDown(KeyEventArgs e)
    {
        if (_plugin is null) return false;
        switch (e.Key)
        {
            case Key.Escape when _query.Text.Length > 0 && _view?.Kind != PluginViewKind.Form:
                _query.Clear();
                e.Handled = true;
                return true;
            case Key.Escape:
            case Key.Back when _query.Text.Length == 0:
                LeavePlugin();
                e.Handled = true;
                return true;
            case Key.Enter when _view?.Kind == PluginViewKind.Form:
                SubmitForm();
                e.Handled = true;
                return true;
        }
        return false;
    }
}
