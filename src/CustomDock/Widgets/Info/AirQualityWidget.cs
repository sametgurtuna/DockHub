using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Dock;

namespace CustomDock.Widgets;

public sealed class AirQualitySettings : PlaceSettings
{
    private bool _usScale;

    /// <summary>The US EPA index instead of the European one.</summary>
    public bool UsScale { get => _usScale; set => Set(ref _usScale, value); }
}

public sealed record AirData(DateTime FetchedAt, double? European, double? Us, double? Pm25, double? Pm10, double? Ozone, double? NitrogenDioxide,
    IReadOnlyDictionary<string, double> Pollen, IReadOnlyList<double> NextHours)
{
    public double? Index(bool us) => us ? Us : European;

    public int? Band(bool us) => Index(us) is { } value ? (us ? AirMath.UsBand(value) : AirMath.EuropeanBand(value)) : null;

    public string? BandName(bool us) => Band(us) is { } band ? L.T(us ? AirMath.UsName(band) : AirMath.EuropeanName(band)) : null;

    /// <summary>The pollen with the most grains, when there is any.</summary>
    public (string Name, double Grains)? TopPollen => Pollen.Where(p => p.Value >= 1).OrderByDescending(p => p.Value)
        .Select(p => ((string, double)?)(p.Key, p.Value)).FirstOrDefault();
}

/// <summary>Air quality and pollen from Open-Meteo (Copernicus CAMS), no key. Pollen is only forecast for Europe.</summary>
public static class AirQualityService
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly Dictionary<string, AirData> Cache = new();

    public static readonly (string Key, string Name)[] PollenKinds =
    {
        ("alder_pollen", "Alder"), ("birch_pollen", "Birch"), ("grass_pollen", "Grass"),
        ("mugwort_pollen", "Mugwort"), ("olive_pollen", "Olive"), ("ragweed_pollen", "Ragweed"),
    };

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DockHub (+https://github.com/sametgurtuna/DockHub)");
        return client;
    }

    public static async Task<AirData> GetAsync(double latitude, double longitude)
    {
        string key = $"{latitude:F2},{longitude:F2}";
        if (Cache.TryGetValue(key, out var cached) && DateTime.Now - cached.FetchedAt < TimeSpan.FromMinutes(30)) return cached;
        string pollen = string.Join(",", PollenKinds.Select(p => p.Key));
        string url = string.Create(CultureInfo.InvariantCulture,
            $"https://air-quality-api.open-meteo.com/v1/air-quality?latitude={latitude:F4}&longitude={longitude:F4}&current=european_aqi,us_aqi,pm2_5,pm10,ozone,nitrogen_dioxide,{pollen}&hourly=european_aqi,us_aqi&forecast_days=2&timezone=auto");
        var data = Parse(await Http.GetStringAsync(url), DateTime.Now);
        Cache[key] = data;
        return data;
    }

    internal static AirData Parse(string json, DateTime now)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var current = root.TryGetProperty("current", out var c) ? c : default;
        double? Value(string name) => current.ValueKind == JsonValueKind.Object && current.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
        var pollen = new Dictionary<string, double>();
        foreach (var (key, name) in PollenKinds)
            if (Value(key) is { } grains) pollen[name] = grains;

        var next = new List<double>();
        if (root.TryGetProperty("hourly", out var hourly) && hourly.TryGetProperty("time", out var times) && hourly.TryGetProperty("european_aqi", out var values))
        {
            for (int i = 0; i < times.GetArrayLength() && i < values.GetArrayLength(); i++)
            {
                if (!DateTime.TryParse(times[i].GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) || at < now.AddHours(-1)) continue;
                if (values[i].ValueKind == JsonValueKind.Number) next.Add(values[i].GetDouble());
                if (next.Count >= 24) break;
            }
        }
        return new AirData(now, Value("european_aqi"), Value("us_aqi"), Value("pm2_5"), Value("pm10"), Value("ozone"), Value("nitrogen_dioxide"), pollen, next);
    }
}

/// <summary>The air quality index where you are, PM2.5 and pollen, with the next day's trend.</summary>
public sealed class AirQualityWidget : WidgetBase
{
    public const string Icon = "M3,8 H14 A3,3 0 1 0 11,5 M3,12 H18 A3,3 0 1 1 15,15 M3,16 H10";

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(30) };
    private readonly StackPanel _ringLayout;
    private readonly RingGauge _ring;
    private readonly TextBlock _ringValue;
    private readonly TextBlock _ringCaption;
    private readonly StackPanel _detailsLayout;
    private readonly TextBlock _detailsValue;
    private readonly TextBlock _detailsBand;
    private readonly TextBlock _detailsPollen;
    private readonly Popup _popup;
    private readonly StackPanel _panel;
    private AirQualitySettings _settings = new();
    private AirData? _data;
    private ResolvedPlace? _place;
    private string? _error;

    public AirQualityWidget()
    {
        Background = Brushes.Transparent;
        var ring = WidgetUi.Ring("AQI", "AccentGreenBrush", "GreenTrackBrush");
        (_ring, _ringValue, _ringCaption) = (ring.Ring, ring.Value, (TextBlock)ring.Panel.Children[1]);
        _ringLayout = new StackPanel { Name = "Layout_ring", VerticalAlignment = VerticalAlignment.Center, Children = { ring.Panel } };

        _detailsValue = WidgetUi.Text("TitleText", "-", 15);
        _detailsBand = WidgetUi.Text("CaptionText");
        _detailsPollen = WidgetUi.Text("CaptionText");
        _detailsLayout = new StackPanel
        {
            Name = "Layout_details",
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new StackPanel { Orientation = Orientation.Horizontal, Children = { _detailsValue, _detailsBand } }, _detailsPollen },
        };
        _detailsBand.Margin = new Thickness(6, 3, 0, 0);

        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Standard, L.T("Air quality"), null);
        Content = new Grid { Background = Brushes.Transparent, Children = { _ringLayout, _detailsLayout, _popup } };
        Cursor = System.Windows.Input.Cursors.Hand;
        MouseLeftButtonUp += (_, e) =>
        {
            if (DockDragHelper.JustDragged) return;
            e.Handled = true;
            BuildPanel();
            OpenPopup(_popup);
        };
        _timer.Tick += (_, _) => _ = LoadAsync();
    }

    protected override void OnAttached()
    {
        if (IsPreview)
        {
            _data = new AirData(DateTime.Now, 32, 58, 9.4, 18, 61, 14, new Dictionary<string, double> { ["Grass"] = 24 },
                new double[] { 32, 30, 28, 27, 29, 35, 41, 44, 40, 36, 33, 30 });
            _place = new ResolvedPlace(0, 0, "Istanbul");
            Render();
            return;
        }
        _settings = GetSettings<AirQualitySettings>();
        _settings.PropertyChanged += OnSettingsChanged;
        _timer.Start();
        PauseWhileAway(_timer, () => _ = LoadAsync());
        _ = LoadAsync();
    }

    protected override void OnDetached()
    {
        _settings.PropertyChanged -= OnSettingsChanged;
        _timer.Stop();
    }

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AirQualitySettings.UsScale)) Render();
        else _ = LoadAsync();
    }

    protected override void OnVariantChanged()
    {
        ShowLayout(_ringLayout, _detailsLayout);
        Render();
    }

    private async Task LoadAsync()
    {
        try
        {
            _place = await WidgetPlace.ResolveAsync(_settings);
            if (_place is null)
            {
                _error = L.T("Windows doesn't share your location. Choose a city in the widget settings.");
                Render();
                return;
            }
            _data = await AirQualityService.GetAsync(_place.Latitude, _place.Longitude);
            _error = null;
        }
        catch (Exception ex)
        {
            _error = L.T("Air quality couldn't be loaded.");
            Log.Warn($"Air quality failed: {ex.Message}");
        }
        Render();
    }

    private bool Us => _settings.UsScale;

    private void Render()
    {
        var band = _data?.Band(Us);
        string fill = band is { } b ? AirMath.BrushFor(b) : "TextSecondaryBrush";
        _ring.SetResourceReference(RingGauge.FillProperty, fill);
        _ring.SetResourceReference(RingGauge.TrackProperty, WidgetUi.TrackFor(fill));
        double index = _data?.Index(Us) ?? 0;
        _ring.Maximum = Us ? 300 : 100;
        _ring.Value = Math.Min(index, _ring.Maximum);
        _ringValue.Text = _data?.Index(Us) is { } v ? Math.Round(v).ToString(CultureInfo.CurrentCulture) : "-";
        _ringCaption.Text = "AQI";
        _detailsValue.Text = _ringValue.Text;
        _detailsValue.SetResourceReference(TextBlock.ForegroundProperty, band is null ? "TextPrimaryBrush" : fill);
        _detailsBand.Text = _data?.BandName(Us) ?? _error ?? "";
        _detailsPollen.Text = _data?.TopPollen is { } pollen
            ? L.T("{0} pollen: {1}", L.T(pollen.Name), L.T(AirMath.PollenName(AirMath.PollenBand(pollen.Grains))))
            : _data?.Pm25 is { } pm ? $"PM2.5 {Math.Round(pm, 1).ToString(CultureInfo.CurrentCulture)} µg/m³" : "";
        ToolTip = _data is null ? _error ?? L.T("Air quality")
            : $"{L.T("Air quality")}: {_ringValue.Text} ({_data.BandName(Us)})" + (_place is { } p ? $"\n{p.Name}" : "");
        if (_popup.IsOpen) BuildPanel();
        RefreshCompact();
    }

    private void BuildPanel()
    {
        _panel.Children.Clear();
        if (_data is null)
        {
            _panel.Children.Add(WidgetUi.EmptyState("", _error ?? L.T("Loading…")));
            return;
        }
        string Number(double? value, string unit) => value is { } v ? $"{Math.Round(v, 1).ToString(CultureInfo.CurrentCulture)} {unit}" : "-";
        var band = _data.Band(Us);
        _panel.Children.Add(WidgetUi.InfoRow(Us ? L.T("US AQI") : L.T("European AQI"),
            $"{_ringValue.Text} · {_data.BandName(Us)}", band is { } b ? AirMath.BrushFor(b) : "TextPrimaryBrush"));
        _panel.Children.Add(WidgetUi.InfoRow("PM2.5", Number(_data.Pm25, "µg/m³")));
        _panel.Children.Add(WidgetUi.InfoRow("PM10", Number(_data.Pm10, "µg/m³")));
        _panel.Children.Add(WidgetUi.InfoRow(L.T("Ozone"), Number(_data.Ozone, "µg/m³")));
        _panel.Children.Add(WidgetUi.InfoRow(L.T("Nitrogen dioxide"), Number(_data.NitrogenDioxide, "µg/m³")));
        // Pollen is forecast for Europe only (elsewhere the list is empty and there's no section). In winter every
        // count is zero: one line says so instead of six rows of "None".
        var present = _data.Pollen.Where(p => AirMath.PollenBand(p.Value) > 0).OrderByDescending(p => p.Value).ToList();
        if (_data.Pollen.Count > 0 && present.Count == 0)
        {
            _panel.Children.Add(WidgetUi.InfoRow(L.T("Pollen"), L.T("None in the air now")));
        }
        else if (present.Count > 0)
        {
            var header = WidgetUi.Text("CaptionText", L.T("Pollen"));
            header.Margin = new Thickness(4, 10, 0, 2);
            _panel.Children.Add(header);
            foreach (var (name, grains) in present)
            {
                int pollenBand = AirMath.PollenBand(grains);
                _panel.Children.Add(WidgetUi.InfoRow(L.T(name), L.T(AirMath.PollenName(pollenBand)),
                    pollenBand >= 3 ? "AccentRedBrush" : pollenBand == 2 ? "AccentOrangeBrush" : "TextPrimaryBrush"));
            }
        }
        if (_data.NextHours.Count > 2)
        {
            var header = WidgetUi.Text("CaptionText", L.T("Next 24 hours (European AQI)"));
            header.Margin = new Thickness(4, 10, 0, 2);
            _panel.Children.Add(header);
            var chart = new Sparkline { Height = 36, Margin = new Thickness(4, 2, 4, 0), SecondaryStroke = Brushes.Transparent };
            chart.SetResourceReference(Sparkline.PrimaryStrokeProperty, band is { } bb ? AirMath.BrushFor(bb) : "AccentGreenBrush");
            chart.SetData(_data.NextHours, Array.Empty<double>());
            _panel.Children.Add(chart);
        }
        _panel.Children.Add(WidgetUi.Note(L.T("{0} · Open-Meteo, Copernicus CAMS. Pollen is forecast for Europe only.", _place?.Name ?? "")));
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        if (_data?.Index(Us) is not { } value)
        {
            tile.ShowGlyph(Descriptor.Icon, "TextSecondaryBrush");
            tile.Text = null;
            return;
        }
        string fill = AirMath.BrushFor(_data.Band(Us) ?? 0);
        tile.ShowRing(Math.Min(value, Us ? 300 : 100), Us ? 300 : 100, fill, WidgetUi.TrackFor(fill), Math.Round(value).ToString(CultureInfo.CurrentCulture));
        tile.Text = "AQI";
    }

    public static FrameworkElement SettingsView(AirQualitySettings settings)
    {
        var toggle = new CheckBox();
        toggle.SetResourceReference(StyleProperty, "ToggleSwitch");
        toggle.SetBinding(ToggleButton.IsCheckedProperty, new System.Windows.Data.Binding(nameof(AirQualitySettings.UsScale)) { Source = settings });
        return WidgetPlace.View(settings, new SettingRow
        {
            Header = L.T("US index"),
            Description = L.T("The US EPA scale (0 to 500) instead of the European one (0 to 100)."),
            Content = toggle,
        });
    }
}
