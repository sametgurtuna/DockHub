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
using CustomDock.Services;

namespace CustomDock.Widgets;

public sealed class HolidaySettings : ObservableObject
{
    private string _country = DefaultCountry();

    /// <summary>Two-letter country code for the public holidays.</summary>
    public string Country { get => _country; set => Set(ref _country, (value ?? "").Trim().ToUpperInvariant()); }

    private static string DefaultCountry()
    {
        try
        {
            string region = RegionInfo.CurrentRegion.TwoLetterISORegionName;
            return Countries.Any(c => c.Value == region) ? region : "TR";
        }
        catch (ArgumentException)
        {
            return "TR";
        }
    }

    public static IReadOnlyList<Choice<string>> Countries { get; } = new[]
        {
            "TR", "US", "GB", "DE", "FR", "ES", "IT", "NL", "BE", "AT", "CH", "PL", "PT", "SE", "NO", "DK", "FI", "IE", "CZ", "GR",
            "RO", "HU", "BG", "UA", "CA", "MX", "BR", "AR", "AU", "NZ", "JP", "KR", "ZA",
        }
        .Select(code => new Choice<string>(code, Name(code)))
        .OrderBy(c => c.Label, StringComparer.CurrentCulture)
        .ToList();

    private static string Name(string code)
    {
        try
        {
            return new RegionInfo(code).DisplayName;
        }
        catch (ArgumentException)
        {
            return code;
        }
    }
}

public sealed class SpecialDay
{
    public string Name { get; set; } = "";
    public int Month { get; set; } = 1;
    public int Day { get; set; } = 1;
    /// <summary>The first year (birth, wedding), for "turns 30"; null when not known.</summary>
    public int? Year { get; set; }
    public string Emoji { get; set; } = "🎂";
}

public sealed class SpecialDayData
{
    public List<SpecialDay> Days { get; set; } = new();
    /// <summary>The last day the notch celebrated (yyyy-MM-dd), so it does it once.</summary>
    public string? Celebrated { get; set; }
}

public sealed record Holiday(DateOnly Date, string LocalName, string Name)
{
    /// <summary>
    /// The name to show: the country's own when the interface is in the country's language (Turkish holidays in
    /// Turkish), otherwise the English one; a holiday without an English name keeps its own.
    /// </summary>
    public string NameFor(string country, string uiLanguage) =>
        HolidayService.LanguagesOf(country).Contains(uiLanguage, StringComparer.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(Name) ? LocalName : Name;
}

/// <summary>Public holidays from Nager.Date (no key), kept for half a day.</summary>
public static class HolidayService
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly Dictionary<string, (DateTime At, List<Holiday> Days)> Cache = new();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DockHub (+https://github.com/sametgurtuna/DockHub)");
        return client;
    }

    /// <summary>This year's and next year's holidays from today on.</summary>
    public static async Task<List<Holiday>> UpcomingAsync(string country, DateOnly today)
    {
        var all = new List<Holiday>();
        foreach (int year in new[] { today.Year, today.Year + 1 })
        {
            string key = $"{country}-{year}";
            if (!Cache.TryGetValue(key, out var cached) || DateTime.Now - cached.At > TimeSpan.FromHours(12))
            {
                using var response = await Http.GetAsync($"https://date.nager.at/api/v3/PublicHolidays/{year}/{country}");
                if (response.StatusCode == System.Net.HttpStatusCode.NoContent || response.StatusCode == System.Net.HttpStatusCode.NotFound)
                    throw new InvalidOperationException(L.T("No holiday list for this country."));
                response.EnsureSuccessStatusCode();
                cached = (DateTime.Now, Parse(await response.Content.ReadAsStringAsync()));
                Cache[key] = cached;
            }
            all.AddRange(cached.Days);
        }
        return all.Where(h => h.Date >= today).GroupBy(h => h.Date).Select(g => g.First()).OrderBy(h => h.Date).ToList();
    }

    /// <summary>The interface language(s) a country's own holiday names are in ("tr" for TR); none when DockHub has no such language.</summary>
    public static IReadOnlyList<string> LanguagesOf(string country) => country.ToUpperInvariant() switch
    {
        "TR" => new[] { "tr" },
        "DE" or "AT" or "CH" => new[] { "de" },
        "ES" or "MX" or "AR" => new[] { "es" },
        "US" or "GB" or "IE" or "CA" or "AU" or "NZ" or "ZA" => new[] { "en" },
        _ => Array.Empty<string>(),
    };

    internal static List<Holiday> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var list = new List<Holiday>();
        if (document.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var day in document.RootElement.EnumerateArray())
        {
            if (!DateOnly.TryParseExact(day.TryGetProperty("date", out var d) ? d.GetString() : null, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;
            string name = day.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            string local = day.TryGetProperty("localName", out var l) ? l.GetString() ?? name : name;
            list.Add(new Holiday(date, local, name));
        }
        return list;
    }
}

/// <summary>The next public holiday where you live, and your own special days (birthdays, anniversaries) kept on this PC.</summary>
public sealed class HolidaysWidget : WidgetBase
{
    public const string Icon = "M5,6 H19 A1.5,1.5 0 0 1 20.5,7.5 V19 A1.5,1.5 0 0 1 19,20.5 H5 A1.5,1.5 0 0 1 3.5,19 V7.5 A1.5,1.5 0 0 1 5,6 Z M3.5,10 H20.5 M8,3.5 V7.5 M16,3.5 V7.5 M12,12.5 L13,14.5 L15.2,14.8 L13.6,16.3 L14,18.5 L12,17.4 L10,18.5 L10.4,16.3 L8.8,14.8 L11,14.5 Z";

    private static readonly string[] Emojis = { "🎂", "💍", "❤️", "🎉", "⭐", "🎓", "🏠", "🐶" };

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(10) };
    private readonly StackPanel _nextLayout;
    private readonly TextBlock _nextDays;
    private readonly TextBlock _nextName;
    private readonly StackPanel _compactLayout;
    private readonly TextBlock _compactDays;
    private readonly TextBlock _compactCaption;
    private readonly Popup _popup;
    private readonly StackPanel _panel;
    private HolidaySettings _settings = new();
    private SpecialDayData _data = new();
    private List<Holiday> _holidays = new();
    private string? _error;

    public HolidaysWidget()
    {
        Background = Brushes.Transparent;
        _nextDays = WidgetUi.Text("TitleText", "-", 15);
        _nextName = WidgetUi.Text("CaptionText");
        _nextName.MaxWidth = 150;
        _nextName.TextTrimming = TextTrimming.CharacterEllipsis;
        _nextLayout = new StackPanel { Name = "Layout_next", VerticalAlignment = VerticalAlignment.Center, Children = { _nextDays, _nextName } };
        _compactDays = WidgetUi.Text("TitleText", "-", 15);
        _compactDays.HorizontalAlignment = HorizontalAlignment.Center;
        _compactCaption = WidgetUi.Text("CaptionText", L.T("days"));
        _compactCaption.HorizontalAlignment = HorizontalAlignment.Center;
        _compactLayout = new StackPanel { Name = "Layout_compact", VerticalAlignment = VerticalAlignment.Center, Children = { _compactDays, _compactCaption } };

        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Standard, L.T("Holidays and special days"), null);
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

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    protected override void OnAttached()
    {
        if (IsPreview)
        {
            _holidays = new() { new(Today.AddDays(19), L.T("New Year's Day"), "New Year's Day") };
            _data = new SpecialDayData { Days = { new SpecialDay { Name = L.T("Mom's birthday"), Month = Today.AddDays(6).Month, Day = Today.AddDays(6).Day } } };
            Render();
            return;
        }
        _settings = GetSettings<HolidaySettings>();
        _settings.PropertyChanged += OnSettingsChanged;
        _data = JsonStore.LoadData<SpecialDayData>(StateKey);
        _timer.Start();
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
            _holidays = await HolidayService.UpcomingAsync(_settings.Country, Today);
            _error = null;
        }
        catch (Exception ex)
        {
            _error = ex is InvalidOperationException ? ex.Message : L.T("Holidays couldn't be loaded.");
            Log.Warn($"Holidays failed: {ex.Message}");
        }
        Render();
    }

    private void Save()
    {
        if (!IsPreview) JsonStore.SaveData(StateKey, _data);
        Render();
        if (_popup.IsOpen) BuildPanel();
    }

    /// <summary>Everything coming, the holidays and the special days together, soonest first.</summary>
    private List<(DateOnly Date, string Name, string Emoji, bool Special, SpecialDay? Day)> Upcoming()
    {
        var list = _holidays.Select(h => (h.Date, h.NameFor(_settings.Country, L.Code), "🏖️", false, (SpecialDay?)null)).ToList();
        foreach (var day in _data.Days)
        {
            var next = DayMath.NextYearly(Today, day.Month, day.Day);
            string name = DayMath.Turns(day.Year, next) is { } turns ? L.T("{0} ({1})", day.Name, turns) : day.Name;
            list.Add((next, name, day.Emoji, true, day));
        }
        return list.OrderBy(e => e.Item1).ToList();
    }

    internal static string Until(int days) => days switch
    {
        0 => L.T("Today"),
        1 => L.T("Tomorrow"),
        _ => L.T("in {0} days", days),
    };

    private void Render()
    {
        var upcoming = Upcoming();
        var next = upcoming.FirstOrDefault();
        if (next.Name is null)
        {
            _nextDays.Text = _compactDays.Text = "-";
            _nextName.Text = _error ?? L.T("Loading…");
            ToolTip = _error ?? L.T("Holidays and special days");
        }
        else
        {
            int days = DayMath.DaysUntil(Today, next.Date);
            _nextDays.Text = $"{next.Emoji} {Until(days)}";
            _nextName.Text = next.Name;
            _compactDays.Text = days.ToString(CultureInfo.CurrentCulture);
            _compactCaption.Text = days == 1 ? L.T("day") : L.T("days");
            ToolTip = string.Join("\n", upcoming.Take(4).Select(e => $"{e.Emoji} {e.Name} · {e.Date.ToString("d MMM", CultureInfo.CurrentCulture)} · {Until(DayMath.DaysUntil(Today, e.Date))}"));
        }
        Celebrate();
        if (_popup.IsOpen) BuildPanel();
        RefreshCompact();
    }

    /// <summary>On a special day, once, confetti in the notch.</summary>
    private void Celebrate()
    {
        if (IsPreview) return;
        string today = Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (_data.Celebrated == today) return;
        var days = _data.Days.Where(d => DayMath.NextYearly(Today, d.Month, d.Day) == Today).ToList();
        if (days.Count == 0) return;
        _data.Celebrated = today;
        JsonStore.SaveData(StateKey, _data);
        foreach (var day in days)
        {
            string title = DayMath.Turns(day.Year, Today) is { } turns ? L.T("{0} ({1})", day.Name, turns) : day.Name;
            LiveActivities.Raise(new LiveAlert("", $"{day.Emoji} {title}", L.T("Today is the day!"), TimeSpan.FromSeconds(12), Array.Empty<LiveAction>(), Celebrate: true));
            AppServices.Notifications.Show($"{day.Emoji} {title}", L.T("Today is the day!"), "special-" + Item.Id);
        }
    }

    private void BuildPanel()
    {
        _panel.Children.Clear();
        var upcoming = Upcoming();
        foreach (var e in upcoming.Take(10))
        {
            int days = DayMath.DaysUntil(Today, e.Date);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var emoji = new TextBlock { Text = e.Emoji, FontSize = 16, VerticalAlignment = VerticalAlignment.Center };
            grid.Children.Add(emoji);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var name = WidgetUi.Text("TitleText", e.Name, 13);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            text.Children.Add(name);
            text.Children.Add(WidgetUi.Text("CaptionText", e.Date.ToString("dddd, d MMMM yyyy", CultureInfo.CurrentCulture)));
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            var when = WidgetUi.Text("TitleText", Until(days), 12.5);
            when.VerticalAlignment = VerticalAlignment.Center;
            when.Margin = new Thickness(8, 0, 4, 0);
            if (days <= 7) when.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            Grid.SetColumn(when, 2);
            grid.Children.Add(when);
            if (e.Day is { } special && !IsPreview)
            {
                var remove = WidgetUi.IconButton("", L.T("Remove"), 24, 10);
                remove.Click += (_, _) =>
                {
                    _data.Days.Remove(special);
                    Save();
                };
                Grid.SetColumn(remove, 3);
                grid.Children.Add(remove);
            }
            _panel.Children.Add(new Border { Padding = new Thickness(6, 5, 6, 5), Child = grid });
        }
        if (upcoming.Count == 0) _panel.Children.Add(WidgetUi.EmptyState("", _error ?? L.T("Loading…")));
        else if (_error is { } error) _panel.Children.Add(WidgetUi.Note(error));
        if (!IsPreview) _panel.Children.Add(AddRow());
        _panel.Children.Add(WidgetUi.Note(L.T("Public holidays from Nager.Date. Your special days are kept only on this PC.")));
    }

    private UIElement AddRow()
    {
        var box = new StackPanel { Margin = new Thickness(4, 10, 4, 0) };
        var header = WidgetUi.Text("CaptionText", L.T("Add a special day"));
        header.FontWeight = FontWeights.SemiBold;
        box.Children.Add(header);
        var name = new TextBox { MaxLength = 40, Margin = new Thickness(0, 4, 0, 4) };
        var hint = WidgetUi.Text("CaptionText", L.T("Name, e.g. Mom's birthday"));
        hint.IsHitTestVisible = false;
        hint.Margin = new Thickness(8, 0, 0, 0);
        hint.VerticalAlignment = VerticalAlignment.Center;
        name.TextChanged += (_, _) => hint.Visibility = name.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.Children.Add(new Grid { Children = { name, hint } });

        var row = new WrapPanel();
        var date = new DatePicker { SelectedDate = DateTime.Today, Width = 130, Margin = new Thickness(0, 0, 6, 6) };
        var knowYear = new CheckBox { Content = L.T("Count the years"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 6) };
        var emoji = new ComboBox { ItemsSource = Emojis, SelectedIndex = 0, Width = 56, Margin = new Thickness(0, 0, 6, 6) };
        var add = new Button { Content = L.T("Add"), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 0, 6) };
        add.Click += (_, _) =>
        {
            if (name.Text.Trim().Length == 0 || date.SelectedDate is not { } day) return;
            _data.Days.Add(new SpecialDay
            {
                Name = name.Text.Trim(),
                Month = day.Month,
                Day = day.Day,
                Year = knowYear.IsChecked == true ? day.Year : null,
                Emoji = emoji.SelectedItem as string ?? "🎂",
            });
            Save();
        };
        row.Children.Add(date);
        row.Children.Add(emoji);
        row.Children.Add(knowYear);
        row.Children.Add(add);
        box.Children.Add(row);
        return box;
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        var next = Upcoming().FirstOrDefault();
        if (next.Name is null)
        {
            tile.ShowGlyph(Descriptor.Icon, "TextSecondaryBrush");
            tile.Text = null;
            return;
        }
        tile.ShowLabel(next.Emoji, 18);
        tile.Text = DayMath.DaysUntil(Today, next.Date).ToString(CultureInfo.CurrentCulture);
    }
}
