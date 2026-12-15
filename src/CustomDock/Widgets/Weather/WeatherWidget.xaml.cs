using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using CustomDock.Core;
using CustomDock.Dock;
using CustomDock.Services;
using CustomDock.Controls;

namespace CustomDock.Widgets;

public enum WeatherLocationMode { Auto, City }

public sealed class WeatherSettings : ObservableObject
{
    private WeatherLocationMode _locationMode = WeatherLocationMode.City;
    private string _cityName = "Istanbul";
    private double _latitude = 41.0138;
    private double _longitude = 28.9497;
    private bool _useFahrenheit;

    public WeatherLocationMode LocationMode { get => _locationMode; set => Set(ref _locationMode, value); }

    public string CityName { get => _cityName; set => Set(ref _cityName, value); }

    public double Latitude { get => _latitude; set => Set(ref _latitude, value); }

    public double Longitude { get => _longitude; set => Set(ref _longitude, value); }

    public bool UseFahrenheit { get => _useFahrenheit; set => Set(ref _useFahrenheit, value); }

    public WeatherLocation ToLocation()
        => new(LocationMode == WeatherLocationMode.Auto, Latitude, Longitude, CityName, UseFahrenheit);
}

public sealed record HourlyItem(string Hour, WeatherKind Kind, bool IsDay, string Temperature);

/// <summary>Current / hourly weather via Open-Meteo. Click for the panel: the next hours, the week and the air quality.</summary>
public partial class WeatherWidget : WidgetBase
{
    private WeatherSettings _settings = new();
    private WeatherHub.Entry? _entry;
    private bool _resubscribeQueued;
    private readonly Popup _popup;
    private readonly StackPanel _panel;

    public WeatherWidget()
    {
        InitializeComponent();
        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Standard, L.T("Weather"), null);
        // The XAML content goes into a grid with the panel, so the panel picks up the dock's theme.
        var body = (UIElement)Content;
        Content = null;
        Content = new Grid { Background = System.Windows.Media.Brushes.Transparent, Children = { body, _popup } };
    }

    protected override void OnAttached()
    {
        _settings = GetSettings<WeatherSettings>();
        _settings.PropertyChanged += OnSettingsChanged;
        Subscribe();
    }

    protected override void OnDetached()
    {
        _settings.PropertyChanged -= OnSettingsChanged;
        Unsubscribe();
    }

    protected override void OnVariantChanged()
    {
        HourlyList.Visibility = Variant == "hourly" ? Visibility.Visible : Visibility.Collapsed;
        Render();
    }

    private async void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        // City selection changes multiple properties sequentially; a single resubscription suffices.
        if (_resubscribeQueued) return;
        _resubscribeQueued = true;
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        _resubscribeQueued = false;
        if (!IsAttached) return;
        Unsubscribe();
        _air = null;
        Subscribe();
    }

    private void Subscribe()
    {
        _entry = WeatherHub.Instance.Subscribe(_settings.ToLocation());
        _entry.Updated += Render;
        Render();
    }

    private void Unsubscribe()
    {
        if (_entry is null) return;
        _entry.Updated -= Render;
        WeatherHub.Instance.Unsubscribe(_entry);
        _entry = null;
    }

    private void OnClick(object sender, MouseButtonEventArgs e)
    {
        if (DockDragHelper.JustDragged) return;
        e.Handled = true;
        BuildPanel();
        OpenPopup(_popup);
    }

    private async Task RefreshAsync()
    {
        if (_entry is null || IsPreview) return;
        SubText.Text = L.T("Refreshing…");
        await WeatherHub.Instance.RefreshAsync(_entry);
    }

    private static string Degrees(double value) => $"{Math.Round(value):0}°";

    private static string DayName(DateTime date) =>
        date.Date == DateTime.Today ? L.T("Today")
        : date.Date == DateTime.Today.AddDays(1) ? L.T("Tomorrow")
        : date.ToString("dddd", CultureInfo.CurrentCulture);

    /// <summary>The panel: now, the next hours, the week, the air quality and a refresh button.</summary>
    private void BuildPanel()
    {
        _panel.Children.Clear();
        Fill(_panel);
    }

    public override bool HasLargeView => true;

    /// <summary>Large on the desktop: what the panel shows, right on the card.</summary>
    public override FrameworkElement CreateLargeView() => PanelLargeView(L.T("Weather"), Fill);

    private void Fill(StackPanel panel)
    {
        var data = _entry?.Data;
        if (data is null)
        {
            panel.Children.Add(WidgetUi.EmptyState("", _entry?.Error ?? L.T("Loading…")));
            return;
        }

        // Now.
        var now = new Grid { Margin = new Thickness(4, 2, 4, 8) };
        now.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        now.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = new WeatherIcon { Width = 44, Height = 44, Kind = data.Kind, IsDay = data.IsDay, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(WeatherIcon.CloudBrushProperty, "CloudBrush");
        now.Children.Add(icon);
        var text = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(WidgetUi.Text("ValueText", Degrees(data.Temperature), 26));
        text.Children.Add(WidgetUi.Text("CaptionText", $"{L.T(data.Description)} · {data.LocationName}"));
        Grid.SetColumn(text, 1);
        now.Children.Add(text);
        panel.Children.Add(now);
        panel.Children.Add(WidgetUi.InfoRow(L.T("Feels like"), Degrees(data.ApparentTemperature)));
        panel.Children.Add(WidgetUi.InfoRow(L.T("High and low"), $"{Degrees(data.High)} / {Degrees(data.Low)}"));
        panel.Children.Add(WidgetUi.InfoRow(L.T("Humidity"), $"{Math.Round(data.Humidity):0}%"));
        panel.Children.Add(WidgetUi.InfoRow(L.T("Wind"), $"{Math.Round(data.WindSpeed):0} km/h"));
        if (_air?.Index(false) is { } aqi)
        {
            string value = $"{Math.Round(aqi):0} · {_air.BandName(false)}";
            if (_air.TopPollen is { } pollen) value += " · " + L.T("{0} pollen: {1}", L.T(pollen.Name), L.T(AirMath.PollenName(AirMath.PollenBand(pollen.Grains))));
            panel.Children.Add(WidgetUi.InfoRow(L.T("Air quality"), value, _air.Band(false) is { } band ? AirMath.BrushFor(band) : "TextPrimaryBrush"));
        }

        // The next hours.
        var hours = data.Hours.Where(h => h.Time > DateTime.Now.AddMinutes(-30) && !double.IsNaN(h.Temperature)).Skip(1).Take(6).ToList();
        if (hours.Count > 0)
        {
            panel.Children.Add(Header(L.T("Next hours")));
            var strip = new UniformGrid { Rows = 1, Margin = new Thickness(4, 0, 4, 0) };
            foreach (var hour in hours)
            {
                var cell = new StackPanel();
                var label = WidgetUi.Text("CaptionText", hour.Time.ToString("HH:mm", CultureInfo.CurrentCulture));
                label.HorizontalAlignment = HorizontalAlignment.Center;
                cell.Children.Add(label);
                var small = new WeatherIcon { Width = 20, Height = 20, Kind = hour.Kind, IsDay = hour.IsDay, Margin = new Thickness(0, 2, 0, 2) };
                small.SetResourceReference(WeatherIcon.CloudBrushProperty, "CloudBrush");
                cell.Children.Add(small);
                var temp = WidgetUi.Text("TitleText", Degrees(hour.Temperature), 12);
                temp.HorizontalAlignment = HorizontalAlignment.Center;
                cell.Children.Add(temp);
                strip.Children.Add(cell);
            }
            panel.Children.Add(strip);
        }

        // The week.
        if (data.Days.Count > 0)
        {
            panel.Children.Add(Header(L.T("Next days")));
            foreach (var day in data.Days.Where(d => d.Date >= DateTime.Today).Take(7))
            {
                var row = new Grid { Margin = new Thickness(4, 1, 4, 1) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
                row.Children.Add(WidgetUi.Text("TitleText", DayName(day.Date), 13));
                if (day.PrecipitationChance is int chance && chance >= 20)
                {
                    var rain = WidgetUi.Text("CaptionText", $"{chance}%");
                    rain.SetResourceReference(TextBlock.ForegroundProperty, "AccentBlueBrush");
                    rain.HorizontalAlignment = HorizontalAlignment.Right;
                    rain.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(rain, 1);
                    row.Children.Add(rain);
                }
                var dayIcon = new WeatherIcon { Width = 18, Height = 18, Kind = day.Kind, IsDay = true };
                dayIcon.SetResourceReference(WeatherIcon.CloudBrushProperty, "CloudBrush");
                Grid.SetColumn(dayIcon, 2);
                row.Children.Add(dayIcon);
                var range = WidgetUi.Text("TitleText", $"{Degrees(day.Low)} / {Degrees(day.High)}", 13);
                range.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(range, 3);
                row.Children.Add(range);
                panel.Children.Add(row);
            }
        }

        if (!IsPreview)
        {
            panel.Children.Add(WidgetUi.Buttons(
                (L.T("Refresh"), () => _ = RefreshAsync()),
                (L.T("Settings"), () =>
                {
                    ClosePopup(_popup);
                    WidgetItemView.RequestSettings(Item);
                })));
        }
        panel.Children.Add(WidgetUi.Note(L.T("Updated {0} · Open-Meteo", data.FetchedAt.ToString("t", CultureInfo.CurrentCulture))
                                          + (_entry?.Error is { } error ? $" ({error})" : "")));
    }

    private static TextBlock Header(string text)
    {
        var header = WidgetUi.Text("CaptionText", text);
        header.Margin = new Thickness(4, 10, 0, 4);
        header.FontWeight = FontWeights.SemiBold;
        return header;
    }

    private void Render()
    {
        RenderCore();
        RefreshCompact();
        if (_popup.IsOpen) BuildPanel();
        RefreshLarge();
        _ = LoadAirAsync();
    }

    private AirData? _air;
    private bool _airLoading;

    /// <summary>The air quality line of the tooltip, for the same place (cached for half an hour).</summary>
    private async Task LoadAirAsync()
    {
        if (IsPreview || _airLoading || _entry?.Data is null || _air is not null && DateTime.Now - _air.FetchedAt < TimeSpan.FromMinutes(30)) return;
        _airLoading = true;
        try
        {
            if (await WidgetPlace.ResolveAsync(_settings) is { } place)
            {
                _air = await AirQualityService.GetAsync(place.Latitude, place.Longitude);
                RenderCore();
                if (_popup.IsOpen) BuildPanel();
                RefreshLarge();
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"Air quality for the weather tooltip failed: {ex.Message}");
        }
        finally
        {
            _airLoading = false;
        }
    }

    private WeatherIcon? _compactIcon;

    protected override void UpdateCompact(CompactTile tile)
    {
        if (_entry?.Data is not { } data)
        {
            tile.ShowGlyph(Descriptor.Icon, Descriptor.AccentKey);
            tile.Text = "--°";
            return;
        }
        if (_compactIcon is null)
        {
            _compactIcon = new WeatherIcon();
            _compactIcon.SetResourceReference(WeatherIcon.CloudBrushProperty, "CloudBrush");
        }
        _compactIcon.Kind = data.Kind;
        _compactIcon.IsDay = data.IsDay;
        tile.SetVisual(_compactIcon);
        tile.Text = $"{Math.Round(data.Temperature):0}°";
    }

    private void RenderCore()
    {
        var data = _entry?.Data;
        if (data is null)
        {
            TempText.Text = "--°";
            SubText.Text = _entry?.Error ?? L.T("Loading…");
            HourlyList.ItemsSource = null;
            return;
        }

        Icon.Kind = data.Kind;
        Icon.IsDay = data.IsDay;
        TempText.Text = $"{Math.Round(data.Temperature):0}°";
        SubText.Text = Variant == "conditions" ? data.Description : data.LocationName;

        var culture = CultureInfo.CurrentCulture;
        HourlyList.ItemsSource = data.Hours
            .Where(h => h.Time > DateTime.Now.AddMinutes(-30) && !double.IsNaN(h.Temperature))
            .Skip(1)
            .Take(3)
            .Select(h => new HourlyItem(h.Time.ToString("HH", culture), h.Kind, h.IsDay, $"{Math.Round(h.Temperature):0}°"))
            .ToList();

        ToolTip =
            $"{data.LocationName} — {data.Description}\n" +
            $"Temperature {data.Temperature:0.#}{data.Unit} · Feels like {data.ApparentTemperature:0}{data.Unit}\n" +
            $"High {data.High:0}° · Low {data.Low:0}°\n" +
            $"Humidity {data.Humidity:0}% · Wind {data.WindSpeed:0} km/h\n" +
            (_air?.European is { } aqi ? L.T("Air quality: {0} ({1})", Math.Round(aqi), _air.BandName(false) ?? "") + "\n" : "") +
            $"Updated {data.FetchedAt:HH:mm}" + (_entry?.Error is { } error ? $" ({error})" : "") + " · " + L.T("click for the forecast");
    }

    public override void AddContextMenuItems(ItemCollection items)
    {
        items.Add(DockMenu.Item("Refresh", "\uE72C", () => { if (_entry is not null) _ = WeatherHub.Instance.RefreshAsync(_entry); }));
    }
}
