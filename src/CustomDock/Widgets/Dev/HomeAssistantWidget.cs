using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Dock;
using CustomDock.Services;

namespace CustomDock.Widgets;

public sealed class HomeAssistantSettings : ObservableObject
{
    private string _url = "";
    private string _favorite = "";
    private string _entities = "";

    /// <summary>The Home Assistant address, like http://homeassistant.local:8123. The token is in Credential Manager.</summary>
    public string Url { get => _url; set => Set(ref _url, value ?? ""); }

    /// <summary>The entity on the dock: a tap on its icon toggles it.</summary>
    public string Favorite { get => _favorite; set => Set(ref _favorite, value ?? ""); }

    /// <summary>The entities in the panel, comma separated.</summary>
    public string Entities { get => _entities; set => Set(ref _entities, value ?? ""); }

    public IReadOnlyList<string> EntityList => Entities.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public string BaseUrl => HomeAssistantData.NormalizeUrl(Url);
}

/// <summary>Talks to Home Assistant with a long-lived access token (Credential Manager, "DockHub/homeassistant").</summary>
public static class HomeAssistantClient
{
    public const string SecretName = "homeassistant";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static event Action? TokenChanged;

    public static string? Token => SecretStore.Get(SecretName);

    public static void SetToken(string? token)
    {
        SecretStore.Set(SecretName, token?.Trim());
        TokenChanged?.Invoke();
    }

    public sealed class Failure(int status) : Exception($"Home Assistant {status}")
    {
        public int Status { get; } = status;
    }

    private static async Task<string> SendAsync(HttpMethod method, string url, string? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await Http.SendAsync(request);
        if (!response.IsSuccessStatusCode) throw new Failure((int)response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    public static async Task<List<HaEntity>> AllAsync(string baseUrl) =>
        HomeAssistantData.ParseStates(await SendAsync(HttpMethod.Get, HomeAssistantData.StatesUrl(baseUrl)));

    /// <summary>The given entities: one by one when there are few, otherwise all states at once. Missing ones are left out.</summary>
    public static async Task<List<HaEntity>> StatesAsync(string baseUrl, IReadOnlyCollection<string> ids)
    {
        if (ids.Count == 0) return new();
        if (ids.Count > 12) return (await AllAsync(baseUrl)).Where(e => ids.Contains(e.Id)).ToList();
        var states = await Task.WhenAll(ids.Select(async id =>
        {
            try
            {
                return HomeAssistantData.ParseState(await SendAsync(HttpMethod.Get, HomeAssistantData.StateUrl(baseUrl, id)));
            }
            catch (Failure f) when (f.Status == 404)
            {
                return null;
            }
        }));
        return states.OfType<HaEntity>().ToList();
    }

    /// <summary>What a tap does: toggle, run, press, lock or unlock.</summary>
    public static Task TapAsync(string baseUrl, HaEntity entity)
    {
        var (domain, service) = HomeAssistantData.TapService(entity);
        return SendAsync(HttpMethod.Post, HomeAssistantData.ServiceUrl(baseUrl, domain, service), HomeAssistantData.ServiceBody(entity.Id));
    }

    public static string Problem(Exception ex) => ex is Failure { Status: 401 or 403 }
        ? L.T("Home Assistant didn't accept the token.")
        : L.T("Couldn't reach Home Assistant.");

    public static bool IsExpected(Exception ex) => ex is Failure or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException;
}

/// <summary>
/// Home Assistant (1.6): one favorite entity on the dock (a tap on its icon toggles it) and a panel with the chosen
/// controls, scenes and sensors. With the user's address and a long-lived access token kept in Credential Manager.
/// </summary>
public sealed class HomeAssistantWidget : WidgetBase
{
    public const string Icon = "M12,3 L2,11.5 H4.5 V20 H10 V14 H14 V20 H19.5 V11.5 H22 Z";

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly StackPanel _layout;
    private readonly Border _disc;
    private readonly TextBlock _glyph;
    private readonly TextBlock _name;
    private readonly TextBlock _state;
    private readonly Popup _popup;
    private readonly StackPanel _panel;
    private HomeAssistantSettings _settings = new();
    private Dictionary<string, HaEntity> _entities = new();
    private string? _error;
    private bool _loading;

    public HomeAssistantWidget()
    {
        Background = Brushes.Transparent;
        (_disc, _glyph) = WidgetUi.IconDisc("\uE80F", "TextSecondaryBrush", 30);
        _disc.Cursor = System.Windows.Input.Cursors.Hand;
        _disc.Margin = new Thickness(0, 0, 8, 0);
        _disc.MouseLeftButtonUp += (_, e) =>
        {
            if (DockDragHelper.JustDragged) return;
            e.Handled = true;
            if (Favorite is { } favorite && HomeAssistantData.CanTap(favorite.Id)) _ = TapAsync(favorite);
            else ShowPanel();
        };
        _name = WidgetUi.Text("TitleText", "Home Assistant", 13);
        _name.MaxWidth = 130;
        _name.TextTrimming = TextTrimming.CharacterEllipsis;
        _state = WidgetUi.Text("CaptionText", "");
        _state.MaxWidth = 130;
        _state.TextTrimming = TextTrimming.CharacterEllipsis;
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _name, _state } };
        _layout = new StackPanel { Name = "Layout_favorite", Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { _disc, text } };

        var refresh = WidgetUi.IconButton("\uE72C", L.T("Refresh"), 28, 12);
        refresh.Click += (_, _) => _ = LoadAsync();
        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Standard, "Home Assistant", null, refresh);
        Content = new Grid { Background = Brushes.Transparent, Children = { _layout, _popup } };
        Cursor = System.Windows.Input.Cursors.Hand;
        MouseLeftButtonUp += (_, e) =>
        {
            if (DockDragHelper.JustDragged || e.Handled) return;
            e.Handled = true;
            ShowPanel();
        };
        _timer.Tick += (_, _) => _ = LoadAsync();
    }

    private HaEntity? Favorite => _settings.Favorite.Length > 0 && _entities.TryGetValue(_settings.Favorite, out var e) ? e : null;

    private bool Connected => _settings.BaseUrl.Length > 0 && !string.IsNullOrEmpty(HomeAssistantClient.Token);

    protected override void OnAttached()
    {
        if (IsPreview)
        {
            _settings = new HomeAssistantSettings { Favorite = "light.living_room", Entities = "light.living_room,scene.movie,sensor.outside" };
            _entities = new()
            {
                ["light.living_room"] = new("light.living_room", L.T("Living room"), "on", "", ""),
                ["scene.movie"] = new("scene.movie", L.T("Movie night"), "", "", ""),
                ["sensor.outside"] = new("sensor.outside", L.T("Outside"), "7.5", "°C", "temperature"),
            };
            Render();
            return;
        }
        _settings = GetSettings<HomeAssistantSettings>();
        _settings.PropertyChanged += OnSettingsChanged;
        HomeAssistantClient.TokenChanged += OnTokenChanged;
        _timer.Start();
        PauseWhileAway(_timer, () => _ = LoadAsync());
        _ = LoadAsync();
    }

    protected override void OnDetached()
    {
        _settings.PropertyChanged -= OnSettingsChanged;
        HomeAssistantClient.TokenChanged -= OnTokenChanged;
        _timer.Stop();
    }

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => _ = LoadAsync();

    private void OnTokenChanged() => Dispatcher.BeginInvoke(() => _ = LoadAsync());

    private List<string> WantedIds()
    {
        var ids = _settings.EntityList.ToList();
        if (_settings.Favorite.Length > 0 && !ids.Contains(_settings.Favorite)) ids.Insert(0, _settings.Favorite);
        return ids;
    }

    private async Task LoadAsync()
    {
        if (_loading || IsPreview) return;
        if (!Connected)
        {
            _entities.Clear();
            _error = null;
            Render();
            return;
        }
        _loading = true;
        try
        {
            var states = await HomeAssistantClient.StatesAsync(_settings.BaseUrl, WantedIds());
            _entities = states.ToDictionary(e => e.Id);
            _error = null;
        }
        catch (Exception ex) when (HomeAssistantClient.IsExpected(ex))
        {
            _error = HomeAssistantClient.Problem(ex);
            Log.Warn($"Home Assistant failed: {ex.Message}");
        }
        finally
        {
            _loading = false;
        }
        Render();
    }

    private async Task TapAsync(HaEntity entity)
    {
        if (IsPreview) return;
        try
        {
            await HomeAssistantClient.TapAsync(_settings.BaseUrl, entity);
            await Task.Delay(600);
        }
        catch (Exception ex) when (HomeAssistantClient.IsExpected(ex))
        {
            _error = HomeAssistantClient.Problem(ex);
            Log.Warn($"Home Assistant call failed: {ex.Message}");
        }
        await LoadAsync();
    }

    /// <summary>The state in words: on, off, open, locked... and numbers with their unit.</summary>
    public static string StateText(HaEntity entity)
    {
        if (HomeAssistantData.Group(entity.Id) == HaGroup.Scene) return entity.Domain == "scene" ? L.T("Scene") : L.T("Run");
        if (entity.Domain == "binary_sensor")
        {
            bool on = entity.State == "on";
            return entity.DeviceClass switch
            {
                "door" or "window" or "garage_door" or "opening" => on ? L.T("Opened") : L.T("Closed"),
                "motion" or "occupancy" or "presence" => on ? L.T("Detected") : L.T("No motion"),
                _ => on ? L.T("On") : L.T("Off"),
            };
        }
        return entity.State switch
        {
            "on" => L.T("On"),
            "off" => L.T("Off"),
            "open" or "opening" => L.T("Opened"),
            "closed" or "closing" => L.T("Closed"),
            "locked" => L.T("Locked"),
            "unlocked" => L.T("Unlocked"),
            "playing" => L.T("Playing"),
            "paused" => L.T("Paused"),
            "idle" or "standby" => L.T("Idle"),
            "home" => L.T("At home"),
            "not_home" => L.T("Away"),
            "heat" => L.T("Heating"),
            "cool" => L.T("Cooling"),
            "cleaning" => L.T("Cleaning"),
            "docked" => L.T("Docked"),
            "unavailable" => L.T("Unavailable"),
            "unknown" or "" => L.T("Unknown"),
            _ => HomeAssistantData.ValueText(entity, CultureInfo.CurrentCulture),
        };
    }

    public static string GlyphFor(HaEntity entity) => entity.Domain switch
    {
        "light" => "\uE82F",
        "lock" => entity.State == "locked" ? "\uE72E" : "\uE785",
        "media_player" => "\uE768",
        "scene" or "script" or "button" or "input_button" => "\uE768",
        "sensor" or "binary_sensor" or "weather" => "\uE9D9",
        "person" or "device_tracker" => "\uE77B",
        "cover" => "\uE80F",
        _ => "\uE7E8",
    };

    private void Render()
    {
        if (!Connected && !IsPreview)
        {
            _glyph.Text = "\uE80F";
            _glyph.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            _name.Text = "Home Assistant";
            _state.Text = L.T("Connect in the widget settings");
        }
        else if (Favorite is { } favorite)
        {
            _glyph.Text = GlyphFor(favorite);
            _glyph.SetResourceReference(TextBlock.ForegroundProperty, HomeAssistantData.IsActive(favorite) ? "AccentYellowBrush" : "TextSecondaryBrush");
            _name.Text = favorite.Name;
            _state.Text = _error ?? StateText(favorite);
        }
        else
        {
            _glyph.Text = "\uE80F";
            _glyph.SetResourceReference(TextBlock.ForegroundProperty, "AccentBlueBrush");
            _name.Text = "Home Assistant";
            _state.Text = _error ?? (_settings.Favorite.Length > 0 ? L.T("Entity not found") : L.T("{0} entities", _entities.Count));
        }
        ToolTip = Favorite is { } f && HomeAssistantData.CanTap(f.Id) ? L.T("Click the icon to toggle {0}", f.Name) : null;
        if (_popup.IsOpen) BuildPanel();
        RefreshCompact();
    }

    private void ShowPanel()
    {
        BuildPanel();
        OpenPopup(_popup);
    }

    private TextBlock Header(string text)
    {
        var header = WidgetUi.Text("CaptionText", text);
        header.Margin = new Thickness(4, 10, 0, 4);
        header.FontWeight = FontWeights.SemiBold;
        return header;
    }

    private UIElement ControlRow(HaEntity entity)
    {
        var grid = new Grid { Margin = new Thickness(2, 2, 2, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = WidgetUi.Glyph(GlyphFor(entity), 15, HomeAssistantData.IsActive(entity) ? "AccentYellowBrush" : "TextSecondaryBrush");
        icon.Margin = new Thickness(4, 0, 10, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        var name = WidgetUi.Text("TitleText", entity.Name, 12.5);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(name, 1);
        grid.Children.Add(icon);
        grid.Children.Add(name);
        if (entity.Domain is "light" or "switch" or "fan" or "input_boolean" or "automation" or "siren" or "humidifier" && !HomeAssistantData.IsUnavailable(entity))
        {
            var toggle = new CheckBox { IsChecked = entity.State == "on", VerticalAlignment = VerticalAlignment.Center, IsEnabled = !IsPreview };
            toggle.SetResourceReference(StyleProperty, "ToggleSwitch");
            toggle.Click += (_, _) => _ = TapAsync(entity);
            Grid.SetColumn(toggle, 2);
            grid.Children.Add(toggle);
        }
        else
        {
            var button = new Button { Content = StateText(entity), Padding = new Thickness(10, 2, 10, 2), VerticalAlignment = VerticalAlignment.Center, IsEnabled = !IsPreview && !HomeAssistantData.IsUnavailable(entity) };
            button.SetResourceReference(StyleProperty, "PillButton");
            button.Click += (_, _) => _ = TapAsync(entity);
            Grid.SetColumn(button, 2);
            grid.Children.Add(button);
        }
        return grid;
    }

    private void BuildPanel()
    {
        _panel.Children.Clear();
        if (!Connected && !IsPreview)
        {
            _panel.Children.Add(WidgetUi.EmptyState("\uE80F", L.T("Connect Home Assistant"),
                L.T("Add your Home Assistant address and a long-lived access token in the widget settings."),
                L.T("Open widget settings"), OpenSettings));
            return;
        }
        if (_error is not null) _panel.Children.Add(WidgetUi.Note(_error));
        var shown = _settings.EntityList.Select(id => _entities.GetValueOrDefault(id)).OfType<HaEntity>().ToList();
        if (_settings.EntityList.Count == 0)
        {
            _panel.Children.Add(WidgetUi.EmptyState("\uE71D", L.T("Choose what to show"),
                L.T("Pick lights, switches, scenes and sensors in the widget settings."), L.T("Open widget settings"), OpenSettings));
            return;
        }

        var controls = shown.Where(e => HomeAssistantData.Group(e.Id) == HaGroup.Control).ToList();
        if (controls.Count > 0)
        {
            _panel.Children.Add(Header(L.T("Controls")));
            foreach (var e in controls) _panel.Children.Add(ControlRow(e));
        }
        var scenes = shown.Where(e => HomeAssistantData.Group(e.Id) == HaGroup.Scene).ToList();
        if (scenes.Count > 0)
        {
            _panel.Children.Add(Header(L.T("Scenes")));
            var wrap = new WrapPanel { Margin = new Thickness(2, 0, 2, 0) };
            foreach (var e in scenes)
            {
                var button = new Button { Content = e.Name, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 6, 6), IsEnabled = !IsPreview };
                button.SetResourceReference(StyleProperty, "PillButton");
                button.Click += (_, _) => _ = TapAsync(e);
                wrap.Children.Add(button);
            }
            _panel.Children.Add(wrap);
        }
        var sensors = shown.Where(e => HomeAssistantData.Group(e.Id) is HaGroup.Sensor or HaGroup.Other).ToList();
        if (sensors.Count > 0)
        {
            _panel.Children.Add(Header(L.T("Sensors")));
            foreach (var e in sensors) _panel.Children.Add(WidgetUi.InfoRow(e.Name, StateText(e)));
        }
        int missing = _settings.EntityList.Count - shown.Count;
        if (missing > 0 && _error is null && !_loading) _panel.Children.Add(WidgetUi.Note(L.T("{0} entities weren't found in Home Assistant.", missing)));
        if (!IsPreview)
            _panel.Children.Add(WidgetUi.Buttons((L.T("Open Home Assistant"), () => WidgetUi.Open(_settings.BaseUrl)), (L.T("Choose entities"), OpenSettings)));
    }

    private void OpenSettings()
    {
        ClosePopup(_popup);
        App.Instance.ShowSettings("items", Item.Id);
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        var favorite = Favorite;
        tile.ShowGlyph(Descriptor.Icon, favorite is not null && HomeAssistantData.IsActive(favorite) ? "AccentYellowBrush" : "TextPrimaryBrush");
        tile.Text = null;
    }

    public static FrameworkElement SettingsView(HomeAssistantSettings settings) => new HomeAssistantSettingsView(settings);
}

/// <summary>Address, token, then the entities: loaded from Home Assistant, filtered by a search box, ticked for the panel.</summary>
internal sealed class HomeAssistantSettingsView : StackPanel
{
    private readonly HomeAssistantSettings _settings;
    private readonly TextBlock _status;
    private readonly TextBox _filter = new() { Width = 240 };
    private readonly StackPanel _list = new();
    private readonly ComboBox _favorite = new() { Width = 240, DisplayMemberPath = "Name", SelectedValuePath = "Id" };
    private List<HaEntity> _all = new();

    public HomeAssistantSettingsView(HomeAssistantSettings settings)
    {
        _settings = settings;
        var url = new TextBox { Width = 240 };
        url.SetBinding(TextBox.TextProperty, new System.Windows.Data.Binding(nameof(HomeAssistantSettings.Url)) { Source = settings, UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.LostFocus });
        Children.Add(new SettingRow { Header = L.T("Address"), Description = L.T("Like http://homeassistant.local:8123"), Content = url });

        var token = new PasswordBox { Width = 240 };
        bool saved = !string.IsNullOrEmpty(HomeAssistantClient.Token);
        _status = WidgetUi.Text("CaptionText", saved ? L.T("A token is saved.") : "");
        _status.TextWrapping = TextWrapping.Wrap;
        _status.MaxWidth = 320;
        var save = new Button { Content = L.T("Save"), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 3, 10, 3) };
        save.Click += (_, _) =>
        {
            HomeAssistantClient.SetToken(token.Password);
            _status.Text = string.IsNullOrWhiteSpace(token.Password) ? L.T("Token removed.") : L.T("A token is saved.");
            token.Password = "";
            _ = LoadAsync();
        };
        Children.Add(new SettingRow
        {
            Header = L.T("Long-lived access token"),
            Description = L.T("Make one in Home Assistant under your profile › Security. Kept in Credential Manager, never in DockHub's settings file."),
            Content = new StackPanel { Children = { new StackPanel { Orientation = Orientation.Horizontal, Children = { token, save } }, _status } },
        });

        var load = new Button { Content = L.T("Load entities"), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 0, 6), HorizontalAlignment = HorizontalAlignment.Left };
        load.Click += (_, _) => _ = LoadAsync();
        _filter.TextChanged += (_, _) => Fill();
        _list.Margin = new Thickness(0, 6, 0, 0);
        var scroll = new ScrollViewer { MaxHeight = 260, Width = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list };
        Children.Add(new SettingRow
        {
            Header = L.T("In the panel"),
            Description = L.T("Tick the lights, switches, scenes and sensors to show."),
            Content = new StackPanel { Children = { load, _filter, scroll } },
        });
        _favorite.SelectionChanged += (_, _) =>
        {
            if (_favorite.SelectedValue is string id) _settings.Favorite = id;
        };
        Children.Add(new SettingRow { Header = L.T("On the dock"), Description = L.T("A click on its icon toggles it."), Content = _favorite });
        Loaded += (_, _) =>
        {
            if (_all.Count == 0) _ = LoadAsync();
        };
        FillFavorites();
    }

    private async Task LoadAsync()
    {
        if (_settings.BaseUrl.Length == 0 || string.IsNullOrEmpty(HomeAssistantClient.Token)) return;
        _status.Text = L.T("Loading...");
        try
        {
            _all = await HomeAssistantClient.AllAsync(_settings.BaseUrl);
            _status.Text = L.T("Connected. {0} entities.", _all.Count);
        }
        catch (Exception ex) when (HomeAssistantClient.IsExpected(ex))
        {
            _status.Text = HomeAssistantClient.Problem(ex);
        }
        Fill();
        FillFavorites();
    }

    private void Fill()
    {
        _list.Children.Clear();
        var chosen = _settings.EntityList.ToHashSet();
        // Chosen ones first, so they stay easy to untick.
        foreach (var e in HomeAssistantData.Choosable(_all, _filter.Text).OrderByDescending(e => chosen.Contains(e.Id)).Take(150))
        {
            var box = new CheckBox { IsChecked = chosen.Contains(e.Id), Margin = new Thickness(0, 2, 0, 2) };
            var label = new StackPanel { Children = { WidgetUi.Text("TitleText", e.Name, 12.5), WidgetUi.Text("CaptionText", e.Id) } };
            ((TextBlock)label.Children[0]).FontWeight = FontWeights.Normal;
            box.Content = label;
            box.Click += (_, _) =>
            {
                var ids = _settings.EntityList.ToList();
                if (box.IsChecked == true && !ids.Contains(e.Id)) ids.Add(e.Id);
                if (box.IsChecked != true) ids.Remove(e.Id);
                _settings.Entities = string.Join(",", ids);
                FillFavorites();
            };
            _list.Children.Add(box);
        }
    }

    private void FillFavorites()
    {
        var names = _all.ToDictionary(e => e.Id, e => e.Name);
        var items = new List<HaEntity> { new("", L.T("None"), "", "", "") };
        var ids = _settings.EntityList.Where(HomeAssistantData.CanTap).ToList();
        if (_settings.Favorite.Length > 0 && !ids.Contains(_settings.Favorite)) ids.Insert(0, _settings.Favorite);
        items.AddRange(ids.Select(id => new HaEntity(id, names.GetValueOrDefault(id, id), "", "", "")));
        _favorite.ItemsSource = items;
        _favorite.SelectedValue = _settings.Favorite;
    }
}
