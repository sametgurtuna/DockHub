using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using CustomDock.Controls;
using CustomDock.Core;

namespace CustomDock.Widgets;

/// <summary>
/// The place of a widget that needs one (air quality, moon and sun): the Weather widget's place when there is one on the
/// dock, otherwise its own city or the Windows location.
/// </summary>
public abstract class PlaceSettings : ObservableObject
{
    private bool _fromWeather = true;
    private WeatherSettings _place = new();

    /// <summary>Use the place of the first Weather widget on the dock.</summary>
    public bool FromWeather { get => _fromWeather; set => Set(ref _fromWeather, value); }

    /// <summary>The widget's own place, when there is no Weather widget or <see cref="FromWeather"/> is off.</summary>
    public WeatherSettings Place
    {
        get => _place;
        set
        {
            if (ReferenceEquals(_place, value)) return;
            _place.PropertyChanged -= OnPlaceChanged;
            _place = value ?? new WeatherSettings();
            _place.PropertyChanged += OnPlaceChanged;
            OnPropertyChanged();
        }
    }

    protected PlaceSettings() => _place.PropertyChanged += OnPlaceChanged;

    private void OnPlaceChanged(object? sender, PropertyChangedEventArgs e) => OnPropertyChanged(nameof(Place));
}

public sealed record ResolvedPlace(double Latitude, double Longitude, string Name);

public static class WidgetPlace
{
    private static (DateTime At, (double, double) Point)? s_device;

    /// <summary>The settings of the first Weather widget on the dock, folders included.</summary>
    public static WeatherSettings? WeatherWidget()
    {
        var item = ItemDataStore.Flatten(AppServices.Config.Items).FirstOrDefault(i => i.Kind == DockItemKind.Widget && i.Widget == "weather");
        return item is null ? null : AppServices.ConfigService.GetItemSettings<WeatherSettings>(item);
    }

    /// <summary>Where the widget is, or null when Windows won't share the location.</summary>
    public static Task<ResolvedPlace?> ResolveAsync(PlaceSettings settings) =>
        ResolveAsync(settings.FromWeather && WeatherWidget() is { } weather ? weather : settings.Place);

    public static async Task<ResolvedPlace?> ResolveAsync(WeatherSettings place)
    {
        if (place.LocationMode != WeatherLocationMode.Auto) return new ResolvedPlace(place.Latitude, place.Longitude, place.CityName);
        if (s_device is { } cached && DateTime.Now - cached.At < TimeSpan.FromMinutes(30))
            return new ResolvedPlace(cached.Point.Item1, cached.Point.Item2, L.T("My Location"));
        var device = await AppServices.Weather.GetDeviceLocationAsync();
        if (device is null) return null;
        s_device = (DateTime.Now, device.Value);
        return new ResolvedPlace(device.Value.Latitude, device.Value.Longitude, L.T("My Location"));
    }

    /// <summary>The settings page: the switch for the Weather widget's place, then the city search.</summary>
    public static FrameworkElement View(PlaceSettings settings, params FrameworkElement[] more)
    {
        var panel = new StackPanel();
        var toggle = new CheckBox();
        toggle.SetResourceReference(FrameworkElement.StyleProperty, "ToggleSwitch");
        toggle.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
            new System.Windows.Data.Binding(nameof(PlaceSettings.FromWeather)) { Source = settings });
        panel.Children.Add(new SettingRow
        {
            Header = L.T("Use the Weather widget's place"),
            Description = L.T("When a Weather widget is on the dock; otherwise the place below."),
            Content = toggle,
        });
        panel.Children.Add(new WeatherSettingsView(settings.Place, showUnit: false));
        foreach (var element in more) panel.Children.Add(element);
        return panel;
    }
}
