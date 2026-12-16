using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Services;

namespace CustomDock.Settings;

/// <summary>
/// Settings › Assistant: off until turned on; the provider, model, key (Credential Manager) or local address, a test,
/// the daily summary and the chat history.
/// </summary>
public partial class SettingsWindow
{
    private ComboBox? _assistantModel;
    private TextBlock? _assistantStatus;

    private static readonly IReadOnlyList<Option<AssistantProvider>> AssistantProviders = new[]
    {
        new Option<AssistantProvider>(AssistantProvider.Anthropic, "Claude (Anthropic)"),
        new Option<AssistantProvider>(AssistantProvider.OpenAI, "OpenAI"),
        new Option<AssistantProvider>(AssistantProvider.Ollama, "Ollama (on this PC)"),
        new Option<AssistantProvider>(AssistantProvider.OpenAICompatible, "LM Studio or another OpenAI-compatible server"),
        new Option<AssistantProvider>(AssistantProvider.ClaudeCode, "Claude Code (your Claude subscription)"),
        new Option<AssistantProvider>(AssistantProvider.Codex, "Codex (your ChatGPT subscription)"),
        new Option<AssistantProvider>(AssistantProvider.GeminiCli, "Gemini CLI (your Google account)"),
        new Option<AssistantProvider>(AssistantProvider.Antigravity, "Antigravity CLI (your Google account)"),
    };

    private void LoadAssistant()
    {
        BuildAssistant();
        _config.PropertyChanged += OnAssistantConfigChanged;
        Closed += (_, _) => _config.PropertyChanged -= OnAssistantConfigChanged;
    }

    private void OnAssistantConfigChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppConfig.AssistantEnabled) or nameof(AppConfig.AssistantProvider) or nameof(AppConfig.AssistantDailySummary))
            Dispatcher.BeginInvoke(BuildAssistant);
    }

    private static string KeyPage(AssistantProvider provider) => provider switch
    {
        AssistantProvider.Anthropic => "https://console.anthropic.com/settings/keys",
        AssistantProvider.OpenAI => "https://platform.openai.com/api-keys",
        AssistantProvider.Ollama => "https://ollama.com/download",
        _ => "https://lmstudio.ai",
    };

    private static CheckBox Toggle(bool value, Action<bool> set)
    {
        var toggle = new CheckBox { IsChecked = value };
        toggle.SetResourceReference(StyleProperty, "ToggleSwitch");
        toggle.Click += (_, _) => set(toggle.IsChecked == true);
        return toggle;
    }

    private void BuildAssistant()
    {
        var rows = AssistantRows;
        rows.Children.Clear();
        var provider = _config.AssistantProvider;

        rows.Children.Add(new SettingRow
        {
            Glyph = "\uE99A",
            Header = L.T("Turn on the assistant"),
            Description = L.T("Off by default. When on, your questions go only to the provider you choose below; with Ollama or LM Studio they stay on this PC. DockHub has no server of its own."),
            Content = Toggle(_config.AssistantEnabled, on => _config.AssistantEnabled = on),
        });
        if (!_config.AssistantEnabled) return;

        var providers = new ComboBox { Width = 280, ItemsSource = AssistantProviders };
        providers.SelectedItem = AssistantProviders.First(o => o.Value.Equals(provider));
        providers.SelectionChanged += (_, _) =>
        {
            if (providers.SelectedItem is Option<AssistantProvider> option && !option.Value.Equals(_config.AssistantProvider))
            {
                _config.AssistantModel = "";
                _config.AssistantAddress = "";
                _config.AssistantProvider = option.Value;
            }
        };
        rows.Children.Add(new SettingRow { Glyph = "\uE774", Header = L.T("Provider"), Description = L.T("Where the answers come from."), Content = providers });

        if (AssistantCli.IsCli(provider)) AddCliRows(rows, provider);

        if (AssistantWire.NeedsKey(provider) || provider == AssistantProvider.OpenAICompatible)
        {
            var key = new PasswordBox { Width = 240 };
            bool saved = AssistantService.Key(provider) is { Length: > 0 };
            key.ToolTip = saved ? L.T("Saved. Type to replace it, or clear it to remove it.") : null;
            if (saved) key.Password = "••••••••••••";
            bool touched = false;
            key.PasswordChanged += (_, _) => touched = true;
            key.LostFocus += (_, _) =>
            {
                if (!touched) return;
                touched = false;
                SecretStore.Set(AssistantWire.SecretName(provider), key.Password);
                SetAssistantStatus(string.IsNullOrWhiteSpace(key.Password) ? L.T("Key removed.") : L.T("Key saved in Credential Manager."));
            };
            var link = new Button { Content = L.T("Get a key"), Margin = new Thickness(8, 0, 0, 0) };
            link.Click += (_, _) => Widgets.WidgetUi.Open(KeyPage(provider));
            rows.Children.Add(new SettingRow
            {
                Glyph = "\uE8D7",
                Header = provider == AssistantProvider.OpenAICompatible ? L.T("API key (if the server asks for one)") : L.T("API key"),
                Description = L.T("Kept in Windows Credential Manager, never in DockHub's settings file, backups or sync. You pay the provider for what you use."),
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { key, link } },
            });
        }

        if (!AssistantWire.NeedsKey(provider) && !AssistantCli.IsCli(provider))
        {
            var address = new TextBox { Width = 240, Text = _config.AssistantAddress };
            address.ToolTip = AssistantWire.DefaultAddress(provider);
            address.LostFocus += (_, _) => _config.AssistantAddress = address.Text;
            var download = new Button { Content = provider == AssistantProvider.Ollama ? L.T("Get Ollama") : L.T("Get LM Studio"), Margin = new Thickness(8, 0, 0, 0) };
            download.Click += (_, _) => Widgets.WidgetUi.Open(KeyPage(provider));
            rows.Children.Add(new SettingRow
            {
                Glyph = "\uE968",
                Header = L.T("Server address"),
                Description = L.T("Empty: {0}", AssistantWire.DefaultAddress(provider)),
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { address, download } },
            });
        }

        _assistantModel = new ComboBox { Width = 240, IsEditable = true, Text = _config.AssistantModel };
        _assistantModel.LostFocus += (_, _) => _config.AssistantModel = _assistantModel.Text;
        _assistantModel.SelectionChanged += (_, _) =>
        {
            if (_assistantModel.SelectedItem is string model) _config.AssistantModel = model;
        };
        var refresh = new Button { Content = L.T("List models"), Margin = new Thickness(8, 0, 0, 0) };
        refresh.Click += async (_, _) => await LoadAssistantModelsAsync(refresh);
        string defaultModel = AssistantWire.DefaultModel(provider);
        var modelPanel = new StackPanel { Orientation = Orientation.Horizontal, Children = { _assistantModel } };
        if (!AssistantCli.IsCli(provider)) modelPanel.Children.Add(refresh);
        rows.Children.Add(new SettingRow
        {
            Glyph = "\uE950",
            Header = L.T("Model"),
            Description = AssistantCli.IsCli(provider) ? L.T("Empty: the program's own default. Or a model it knows, such as {0}.", CliModelExample(provider))
                : defaultModel.Length > 0 ? L.T("Empty: {0}, small, fast and cheap.", defaultModel) : L.T("The model the server has loaded."),
            Content = modelPanel,
        });

        var test = new Button { Content = L.T("Test the connection") };
        test.SetResourceReference(StyleProperty, "AccentButton");
        _assistantStatus = new TextBlock { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 260 };
        _assistantStatus.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        test.Click += async (_, _) =>
        {
            Keyboard.ClearFocus();
            test.IsEnabled = false;
            SetAssistantStatus(L.T("Asking…"));
            string? error = AssistantService.NotReady() ?? await AssistantService.TestAsync();
            SetAssistantStatus(error ?? L.T("It works."));
            test.IsEnabled = true;
        };
        rows.Children.Add(new SettingRow
        {
            Glyph = "\uE9D9",
            Header = L.T("Try it"),
            Description = L.T("Sends one short question to check the key, the address and the model."),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { test, _assistantStatus } },
        });

        rows.Children.Add(SectionHeader(L.T("Daily summary")));
        rows.Children.Add(new SettingRow
        {
            Glyph = "\uE706",
            Header = L.T("Summary of my day"),
            Description = L.T("Every morning, a few sentences about today's calendar, to-dos, weather and reminders, in the notch and as a notification. Only those go to the provider."),
            Content = Toggle(_config.AssistantDailySummary, on => _config.AssistantDailySummary = on),
        });
        if (_config.AssistantDailySummary)
        {
            var time = new TextBox { Width = 70, Text = _config.AssistantSummaryTime };
            time.LostFocus += (_, _) =>
            {
                _config.AssistantSummaryTime = time.Text;
                time.Text = _config.AssistantSummaryTime;
            };
            rows.Children.Add(new SettingRow { Glyph = "\uE823", Header = L.T("Time"), Description = L.T("When it comes (HH:mm). If the PC is off then, it comes when DockHub starts later that day."), Content = time });
            rows.Children.Add(new SettingRow
            {
                Glyph = "\uE12A",
                Header = L.T("Add news headlines"),
                Description = L.T("Three headlines from a news site in your language."),
                Content = Toggle(_config.AssistantSummaryNews, on => _config.AssistantSummaryNews = on),
            });
            var now = new Button { Content = L.T("Show it now") };
            now.Click += async (_, _) =>
            {
                now.IsEnabled = false;
                SetAssistantStatus(L.T("Writing…"));
                SetAssistantStatus(await AssistantSummary.ShowAsync(manual: true) ?? L.T("Shown in the notch."));
                now.IsEnabled = true;
            };
            rows.Children.Add(new SettingRow { Glyph = "\uE768", Header = L.T("Try the summary"), Content = now });
        }

        rows.Children.Add(SectionHeader(L.T("Chat")));
        var clear = new Button { Content = L.T("Delete the chat history") };
        clear.Click += (_, _) =>
        {
            AssistantService.Instance.Clear();
            SetAssistantStatus(L.T("Chat history deleted."));
        };
        rows.Children.Add(new SettingRow
        {
            Glyph = "\uE8BD",
            Header = L.T("Chat history"),
            Description = L.T("Add the Assistant widget to the dock to chat. The history stays on this PC. Changes are asked first and can be undone."),
            Content = clear,
        });
    }

    private static string CliModelExample(AssistantProvider provider) => provider switch
    {
        AssistantProvider.ClaudeCode => "haiku",
        AssistantProvider.Codex => "gpt-5-mini",
        AssistantProvider.GeminiCli => "flash",
        _ => "gemini-flash",
    };

    /// <summary>The command line's rows: where its program is (found or chosen), how to sign in, and what it may do.</summary>
    private void AddCliRows(StackPanel rows, AssistantProvider provider)
    {
        string name = AssistantCli.DisplayName(provider);
        string? found = AssistantCliRunner.Find(provider, _config.AssistantAddress);
        var path = new TextBox { Width = 240, Text = _config.AssistantAddress };
        path.ToolTip = L.T("Empty: found on PATH");
        path.LostFocus += (_, _) =>
        {
            if (path.Text.Trim() == _config.AssistantAddress) return;
            _config.AssistantAddress = path.Text;
            BuildAssistant();
        };
        var choose = new Button { Content = L.T("Choose…"), Margin = new Thickness(8, 0, 0, 0) };
        choose.Click += (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = name,
                Filter = L.T("Programs") + " (*.exe;*.cmd;*.bat)|*.exe;*.cmd;*.bat",
                FileName = AssistantCli.Program(provider),
            };
            if (dialog.ShowDialog(this) != true) return;
            _config.AssistantAddress = dialog.FileName;
            BuildAssistant();
        };
        var get = new Button { Content = L.T("Get {0}", name), Margin = new Thickness(8, 0, 0, 0) };
        get.Click += (_, _) => Widgets.WidgetUi.Open(AssistantCli.InstallPage(provider));
        rows.Children.Add(new SettingRow
        {
            Glyph = "\uE756",
            Header = L.T("Program"),
            Description = found is not null ? L.T("Found: {0}", found)
                : string.IsNullOrWhiteSpace(_config.AssistantAddress) ? L.T("{0} isn't installed, or it isn't on PATH. Install it, or choose its program.", name)
                : L.T("There's no file there."),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { path, choose, get } },
        });
        string about = L.T("Uses your own {0} subscription: sign in once by running {1} in a terminal. DockHub turns its tools off, so it can't run commands or change files; its use counts toward your plan.",
            name, AssistantCli.Program(provider));
        if (provider == AssistantProvider.Antigravity)
            about += " " + L.T("If answers never come, update the Antigravity CLI: some versions hang when another program starts them.");
        var info = new TextBlock { Text = about, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(46, 0, 16, 8) };
        info.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        rows.Children.Add(info);
    }

    private static TextBlock SectionHeader(string text)
    {
        var header = new TextBlock { Text = text };
        header.SetResourceReference(StyleProperty, "SectionHeader");
        return header;
    }

    private void SetAssistantStatus(string text)
    {
        if (_assistantStatus is not null) _assistantStatus.Text = text;
    }

    private async Task LoadAssistantModelsAsync(Button button)
    {
        if (_assistantModel is null) return;
        button.IsEnabled = false;
        try
        {
            var provider = _config.AssistantProvider;
            var models = await AssistantService.ModelsAsync(provider, _config.AssistantAddress, AssistantService.Key(provider));
            string current = _assistantModel.Text;
            _assistantModel.ItemsSource = models;
            _assistantModel.Text = current;
            if (models.Count > 0) _assistantModel.IsDropDownOpen = true;
            SetAssistantStatus(models.Count == 0 ? L.T("No models found.") : L.T("{0} models", models.Count));
        }
        catch (Exception ex)
        {
            SetAssistantStatus(ex.Message);
        }
        finally
        {
            button.IsEnabled = true;
        }
    }
}
