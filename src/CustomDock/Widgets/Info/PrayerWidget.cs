using System.Globalization;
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

public sealed class PrayerSettings : PlaceSettings
{
    private PrayerMethod _method = PrayerMethod.Auto;
    private AsrSchool _school = AsrSchool.Auto;
    private bool _alert = true;

    /// <summary>How the times are worked out; Auto follows the country (Diyanet in Turkey).</summary>
    public PrayerMethod Method { get => _method; set => Set(ref _method, value); }

    public AsrSchool School { get => _school; set => Set(ref _school, value); }

    /// <summary>A short alert in the notch when a time comes.</summary>
    public bool Alert { get => _alert; set => Set(ref _alert, value); }

    public static string Country
    {
        get
        {
            try { return RegionInfo.CurrentRegion.TwoLetterISORegionName; }
            catch (ArgumentException) { return ""; }
        }
    }

    public static string MethodName(PrayerMethod method) => L.T(method switch
    {
        PrayerMethod.Turkey => "Diyanet (Turkey)",
        PrayerMethod.Egyptian => "Egyptian General Authority",
        PrayerMethod.Karachi => "University of Islamic Sciences, Karachi",
        PrayerMethod.UmmAlQura => "Umm al-Qura, Makkah",
        PrayerMethod.Dubai => "Dubai",
        PrayerMethod.Qatar => "Qatar",
        PrayerMethod.Kuwait => "Kuwait",
        PrayerMethod.NorthAmerica => "Islamic Society of North America",
        PrayerMethod.Singapore => "Singapore, Malaysia and Indonesia",
        PrayerMethod.Tehran => "Institute of Geophysics, Tehran",
        _ => "Muslim World League",
    });

    public static IReadOnlyList<Choice<PrayerMethod>> Methods =>
        new[] { new Choice<PrayerMethod>(PrayerMethod.Auto, L.T("By country: {0}", MethodName(PrayerTimes.ForCountry(Country)))) }
            .Concat(Enum.GetValues<PrayerMethod>().Where(m => m != PrayerMethod.Auto).Select(m => new Choice<PrayerMethod>(m, MethodName(m))))
            .ToList();

    public static IReadOnlyList<Choice<AsrSchool>> Schools => new[]
    {
        new Choice<AsrSchool>(AsrSchool.Auto, L.T("By country")),
        new Choice<AsrSchool>(AsrSchool.Standard, L.T("Standard (Shafi'i, Maliki, Hanbali)")),
        new Choice<AsrSchool>(AsrSchool.Hanafi, L.T("Hanafi")),
    };
}

/// <summary>
/// Prayer times where you are, worked out on this PC (no network): the next time with a countdown on the dock, the
/// day's times in the panel and, if wanted, a short alert in the notch when a time comes.
/// </summary>
public sealed class PrayerWidget : WidgetBase
{
    public const string Icon = "M14.5,3 A9,9 0 1 0 21,16.5 A7,7 0 0 1 14.5,3 Z M18,4 L18.6,5.6 L20.3,5.7 L19,6.8 L19.4,8.5 L18,7.6 L16.6,8.5 L17,6.8 L15.7,5.7 L17.4,5.6 Z";

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(20) };
    private readonly StackPanel _nextLayout;
    private readonly TextBlock _nextTitle;
    private readonly TextBlock _nextCaption;
    private readonly StackPanel _compactLayout;
    private readonly TextBlock _compactTime;
    private readonly TextBlock _compactName;
    private readonly Popup _popup;
    private readonly StackPanel _panel;
    private PrayerSettings _settings = new();
    private ResolvedPlace? _place;
    private string? _error;
    private DateTime? _alerted;

    public PrayerWidget()
    {
        Background = Brushes.Transparent;
        _nextTitle = WidgetUi.Text("TitleText", "-", 14);
        _nextCaption = WidgetUi.Text("CaptionText");
        _nextCaption.MaxWidth = 150;
        _nextCaption.TextTrimming = TextTrimming.CharacterEllipsis;
        _nextLayout = new StackPanel { Name = "Layout_next", VerticalAlignment = VerticalAlignment.Center, Children = { _nextTitle, _nextCaption } };
        _compactTime = WidgetUi.Text("TitleText", "-", 14);
        _compactTime.HorizontalAlignment = HorizontalAlignment.Center;
        _compactName = WidgetUi.Text("CaptionText");
        _compactName.HorizontalAlignment = HorizontalAlignment.Center;
        _compactLayout = new StackPanel { Name = "Layout_countdown", VerticalAlignment = VerticalAlignment.Center, Children = { _compactTime, _compactName } };

        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Standard, L.T("Prayer times"), null);
        Content = new Grid { Background = Brushes.Transparent, Children = { _nextLayout, _compactLayout, _popup } };
        Cursor = System.Windows.Input.Cursors.Hand;
        MouseLeftButtonUp += (_, e) =>
        {
            if (DockDragHelper.JustDragged) return;
            e.Handled = true;
            BuildPanel();
            OpenPopup(_popup);
        };
        _timer.Tick += (_, _) => Render();
    }

    public static string PrayerName(Prayer prayer) => L.T(prayer switch
    {
        Prayer.Fajr => "Fajr",
        Prayer.Sunrise => "Sunrise",
        Prayer.Dhuhr => "Dhuhr",
        Prayer.Asr => "Asr",
        Prayer.Maghrib => "Maghrib",
        _ => "Isha",
    });

    protected override void OnAttached()
    {
        if (IsPreview)
        {
            _place = new ResolvedPlace(41.0082, 28.9784, "Istanbul");
            Render();
            return;
        }
        _settings = GetSettings<PrayerSettings>();
        _settings.PropertyChanged += OnSettingsChanged;
        _timer.Start();
        PauseWhileAway(_timer, Render);
        _ = LoadAsync();
    }

    protected override void OnDetached()
    {
        _settings.PropertyChanged -= OnSettingsChanged;
        _timer.Stop();
    }

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => _ = LoadAsync();

    protected override void OnVariantChanged()
    {
        ShowLayout(_nextLayout, _compactLayout);
        Render();
    }

    private async Task LoadAsync()
    {
        try
        {
            _place = await WidgetPlace.ResolveAsync(_settings);
            _error = _place is null ? L.T("Windows doesn't share your location. Choose a city in the widget settings.") : null;
        }
        catch (Exception ex)
        {
            _error = L.T("Windows doesn't share your location. Choose a city in the widget settings.");
            Log.Warn($"Prayer place failed: {ex.Message}");
        }
        Render();
    }

    private PrayerMethod Method => PrayerTimes.Resolve(IsPreview ? PrayerMethod.Turkey : _settings.Method, PrayerSettings.Country);

    private AsrSchool School => PrayerTimes.Resolve(_settings.School, PrayerSettings.Country);

    private static string Clock(DateTime time) => time.ToString("t", CultureInfo.CurrentCulture);

    private void Render()
    {
        if (_place is not { } place)
        {
            _nextTitle.Text = _compactTime.Text = "-";
            _nextCaption.Text = _compactName.Text = _error ?? L.T("Loading…");
            ToolTip = _error ?? L.T("Prayer times");
            RefreshCompact();
            return;
        }
        var now = DateTime.Now;
        var (prayer, time) = PrayerTimes.Next(now, place.Latitude, place.Longitude, Method, School);
        string left = PrayerTimes.Countdown(time - now);
        _nextTitle.Text = $"{PrayerName(prayer)} {Clock(time)}";
        _nextCaption.Text = L.T("in {0}", left);
        _compactTime.Text = left;
        _compactName.Text = PrayerName(prayer);
        var day = PrayerTimes.Day(DateOnly.FromDateTime(now), place.Latitude, place.Longitude, Method, School);
        ToolTip = string.Join("\n", day.All.Select(t => $"{PrayerName(t.Prayer)}  {Clock(t.Time)}"));
        AlertIfDue(day, now);
        if (_popup.IsOpen) BuildPanel();
        RefreshCompact();
    }

    /// <summary>Once per time, within two minutes of it: a short alert in the notch. Sunrise ends Fajr; no alert for it.</summary>
    private void AlertIfDue(PrayerDay day, DateTime now)
    {
        if (IsPreview || !_settings.Alert) return;
        foreach (var (prayer, time) in day.All)
        {
            if (prayer == Prayer.Sunrise || time > now || now - time > TimeSpan.FromMinutes(2) || _alerted == time) continue;
            _alerted = time;
            LiveActivities.Raise(new LiveAlert("\uE708", L.T("Time for {0}", PrayerName(prayer)), $"{Clock(time)} · {_place?.Name}", TimeSpan.FromSeconds(12),
                Array.Empty<LiveAction>()));
        }
    }

    private void BuildPanel()
    {
        _panel.Children.Clear();
        if (_place is not { } place)
        {
            _panel.Children.Add(WidgetUi.EmptyState("\uE708", _error ?? L.T("Loading…")));
            return;
        }
        var now = DateTime.Now;
        var day = PrayerTimes.Day(DateOnly.FromDateTime(now), place.Latitude, place.Longitude, Method, School);
        var current = PrayerTimes.Current(now, day);
        var (next, nextTime) = PrayerTimes.Next(now, place.Latitude, place.Longitude, Method, School);

        var header = WidgetUi.Text("TitleText", L.T("{0} in {1}", PrayerName(next), PrayerTimes.Countdown(nextTime - now)), 16);
        header.Margin = new Thickness(4, 0, 4, 2);
        _panel.Children.Add(header);
        var sub = WidgetUi.Text("CaptionText", $"{place.Name} · {now.ToString("dddd, d MMMM", CultureInfo.CurrentCulture)}");
        sub.Margin = new Thickness(4, 0, 4, 8);
        _panel.Children.Add(sub);
        foreach (var (prayer, time) in day.All)
        {
            var row = WidgetUi.InfoRow(PrayerName(prayer), Clock(time), prayer == current ? "AccentBrush" : prayer == Prayer.Sunrise ? "TextSecondaryBrush" : "TextPrimaryBrush");
            if (prayer == current) row.Children.OfType<TextBlock>().ToList().ForEach(t => t.FontWeight = FontWeights.SemiBold);
            _panel.Children.Add(row);
        }
        var tomorrow = PrayerTimes.Day(DateOnly.FromDateTime(now).AddDays(1), place.Latitude, place.Longitude, Method, School);
        _panel.Children.Add(WidgetUi.InfoRow(L.T("Tomorrow's {0}", PrayerName(Prayer.Fajr)), Clock(tomorrow.Fajr), "TextSecondaryBrush"));
        _panel.Children.Add(WidgetUi.Note(L.T("{0}. Worked out on this PC; it can differ by a minute or two from your mosque's timetable.", PrayerSettings.MethodName(Method))));
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        if (_place is not { } place)
        {
            tile.ShowGlyph(Descriptor.Icon, "TextSecondaryBrush");
            tile.Text = null;
            return;
        }
        var now = DateTime.Now;
        var (prayer, time) = PrayerTimes.Next(now, place.Latitude, place.Longitude, Method, School);
        tile.ShowGlyph(Descriptor.Icon, "AccentGreenBrush");
        tile.Text = PrayerTimes.Countdown(time - now);
        tile.ToolTip = $"{PrayerName(prayer)} {Clock(time)}";
    }

    public static FrameworkElement SettingsView(PrayerSettings settings)
    {
        var method = new ComboBox { Width = 240, ItemsSource = PrayerSettings.Methods, DisplayMemberPath = "Label", SelectedValuePath = "Value", SelectedValue = settings.Method };
        method.SelectionChanged += (_, _) =>
        {
            if (method.SelectedValue is PrayerMethod value) settings.Method = value;
        };
        var school = new ComboBox { Width = 240, ItemsSource = PrayerSettings.Schools, DisplayMemberPath = "Label", SelectedValuePath = "Value", SelectedValue = settings.School };
        school.SelectionChanged += (_, _) =>
        {
            if (school.SelectedValue is AsrSchool value) settings.School = value;
        };
        var alert = new CheckBox();
        alert.SetResourceReference(StyleProperty, "ToggleSwitch");
        alert.SetBinding(ToggleButton.IsCheckedProperty, new System.Windows.Data.Binding(nameof(PrayerSettings.Alert)) { Source = settings });
        return WidgetPlace.View(settings,
            new SettingRow { Header = L.T("Calculation method"), Description = L.T("The angles and minutes your country's authority uses."), Content = method },
            new SettingRow { Header = L.T("Asr"), Description = L.T("Hanafi puts the afternoon prayer later."), Content = school },
            new SettingRow { Header = L.T("Alert in the notch"), Description = L.T("A short alert when a time comes."), Content = alert });
    }
}
