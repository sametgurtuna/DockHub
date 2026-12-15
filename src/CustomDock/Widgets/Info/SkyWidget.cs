using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Dock;

namespace CustomDock.Widgets;

public sealed class SkySettings : PlaceSettings
{
}

/// <summary>The moon as it looks now: the lit part drawn over a dark disc, mirrored south of the equator.</summary>
public sealed class MoonDisc : FrameworkElement
{
    public static readonly DependencyProperty AgeProperty = DependencyProperty.Register(nameof(Age), typeof(double), typeof(MoonDisc),
        new FrameworkPropertyMetadata(0.25, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SouthernProperty = DependencyProperty.Register(nameof(Southern), typeof(bool), typeof(MoonDisc),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>0 new, 0.5 full, back to 1.</summary>
    public double Age { get => (double)GetValue(AgeProperty); set => SetValue(AgeProperty, value); }

    public bool Southern { get => (bool)GetValue(SouthernProperty); set => SetValue(SouthernProperty, value); }

    private static readonly Brush Lit = Freeze(new RadialGradientBrush(Color.FromRgb(0xFA, 0xF6, 0xE6), Color.FromRgb(0xD9, 0xD2, 0xBC)) { GradientOrigin = new Point(0.4, 0.35) });
    private static readonly Brush Dark = Freeze(new SolidColorBrush(Color.FromArgb(0x55, 0x80, 0x88, 0x99)));

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        double r = size / 2;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        dc.DrawEllipse(Dark, null, center, r, r);

        double phase = Age * 2 * Math.PI;
        double terminator = Math.Cos(phase);
        if (Math.Abs(1 - terminator) < 0.005 && Age is < 0.1 or > 0.9) return; // new moon
        if (Southern) dc.PushTransform(new ScaleTransform(-1, 1, center.X, center.Y));
        bool waxing = Age < 0.5;
        var top = new Point(center.X, center.Y - r);
        var bottom = new Point(center.X, center.Y + r);
        var figure = new PathFigure { StartPoint = top, IsClosed = true };
        // The lit limb: the right half while waxing, the left half while waning.
        figure.Segments.Add(new ArcSegment(bottom, new Size(r, r), 0, false, waxing ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true));
        // The terminator, an ellipse half as wide as the cosine of the phase, bulging to the lit side for a crescent.
        bool crescent = terminator > 0;
        var sweep = waxing == crescent ? SweepDirection.Counterclockwise : SweepDirection.Clockwise;
        figure.Segments.Add(new ArcSegment(top, new Size(Math.Max(0.01, r * Math.Abs(terminator)), r), 0, false, sweep, true));
        var geometry = new PathGeometry(new[] { figure });
        geometry.Freeze();
        dc.DrawGeometry(Lit, null, geometry);
        if (Southern) dc.Pop();
    }
}

/// <summary>The sun's path over the day: a dashed arc from sunrise to sunset with the sun where it is now.</summary>
public sealed class SunArc : FrameworkElement
{
    public SunDayTimes? Day { get; set; }

    public DateTime Now { get; set; } = DateTime.Now;

    public void Refresh() => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        var line = (Brush?)TryFindResource("TextTertiaryBrush") ?? Brushes.Gray;
        var accent = (Brush?)TryFindResource("AccentYellowBrush") ?? Brushes.Gold;
        double horizon = h - 6;
        dc.DrawLine(new Pen(line, 1), new Point(0, horizon), new Point(w, horizon));
        if (Day?.Sunrise is not { } rise || Day.Sunset is not { } set) return;

        double Fraction(DateTime t) => Math.Clamp((t - rise).TotalSeconds / (set - rise).TotalSeconds, 0, 1);
        Point At(double f) => new(6 + f * (w - 12), horizon - Math.Sin(f * Math.PI) * (horizon - 6));
        var arc = new StreamGeometry();
        using (var context = arc.Open())
        {
            context.BeginFigure(At(0), false, false);
            for (int i = 1; i <= 40; i++) context.LineTo(At(i / 40.0), true, true);
        }
        arc.Freeze();
        dc.DrawGeometry(null, new Pen(line, 1.2) { DashStyle = new DashStyle(new double[] { 2, 3 }, 0) }, arc);
        if (Now > rise && Now < set) dc.DrawEllipse(accent, null, At(Fraction(Now)), 5, 5);
        else dc.DrawEllipse(null, new Pen(line, 1.2), new Point(Now < rise ? 6 : w - 6, horizon), 4, 4);
    }
}

/// <summary>
/// The moon's phase and the next full and new moons; sunrise, sunset, the golden hour and the length of the day; the
/// planets up tonight, meteor showers and eclipses. All worked out on this PC.
/// </summary>
public sealed class SkyWidget : WidgetBase
{
    public const string Icon = "M20,14.5 A8,8 0 1 1 9.5,4 A6.5,6.5 0 0 0 20,14.5 Z";

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(5) };
    private readonly StackPanel _moonLayout;
    private readonly MoonDisc _moon;
    private readonly TextBlock _moonText;
    private readonly StackPanel _sunLayout;
    private readonly SunArc _arc;
    private readonly TextBlock _sunText;
    private readonly StackPanel _bothLayout;
    private readonly MoonDisc _bothMoon;
    private readonly TextBlock _bothMoonText;
    private readonly TextBlock _bothSunText;
    private readonly Popup _popup;
    private readonly StackPanel _panel;
    private SkySettings _settings = new();
    private ResolvedPlace? _place;
    private string? _error;

    public SkyWidget()
    {
        Background = Brushes.Transparent;
        _moon = new MoonDisc { Width = 26, Height = 26, HorizontalAlignment = HorizontalAlignment.Center };
        _moonText = WidgetUi.Text("CaptionText");
        _moonText.HorizontalAlignment = HorizontalAlignment.Center;
        _moonText.Margin = new Thickness(0, 3, 0, 0);
        _moonLayout = new StackPanel { Name = "Layout_moon", VerticalAlignment = VerticalAlignment.Center, Children = { _moon, _moonText } };

        _arc = new SunArc { Width = 120, Height = 30 };
        _sunText = WidgetUi.Text("CaptionText");
        _sunText.HorizontalAlignment = HorizontalAlignment.Center;
        _sunLayout = new StackPanel { Name = "Layout_sun", VerticalAlignment = VerticalAlignment.Center, Children = { _arc, _sunText } };

        _bothMoon = new MoonDisc { Width = 30, Height = 30, Margin = new Thickness(0, 0, 10, 0) };
        _bothMoonText = WidgetUi.Text("TitleText", "", 12.5);
        _bothSunText = WidgetUi.Text("CaptionText");
        _bothLayout = new StackPanel
        {
            Name = "Layout_both",
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _bothMoon, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _bothMoonText, _bothSunText } } },
        };

        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Wide, L.T("Moon and sun"), null);
        Content = new Grid { Background = Brushes.Transparent, Children = { _moonLayout, _sunLayout, _bothLayout, _popup } };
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

    protected override void OnAttached()
    {
        if (IsPreview)
        {
            _place = new ResolvedPlace(41.0138, 28.9497, "Istanbul");
            Render();
            return;
        }
        _settings = GetSettings<SkySettings>();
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
        ShowLayout(_moonLayout, _sunLayout, _bothLayout);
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
            Log.Warn($"Sky place failed: {ex.Message}");
        }
        Render();
    }

    public static string PhaseName(MoonPhaseName name) => L.T(name switch
    {
        MoonPhaseName.New => "New moon",
        MoonPhaseName.WaxingCrescent => "Waxing crescent",
        MoonPhaseName.FirstQuarter => "First quarter",
        MoonPhaseName.WaxingGibbous => "Waxing gibbous",
        MoonPhaseName.Full => "Full moon",
        MoonPhaseName.WaningGibbous => "Waning gibbous",
        MoonPhaseName.LastQuarter => "Last quarter",
        _ => "Waning crescent",
    });

    private static string DirectionName(string direction) => L.T(direction switch
    {
        "N" => "north", "NE" => "northeast", "E" => "east", "SE" => "southeast",
        "S" => "south", "SW" => "southwest", "W" => "west", _ => "northwest",
    });

    private static string Time(DateTime? time) => time?.ToString("t", CultureInfo.CurrentCulture) ?? "-";

    private static string Length(TimeSpan span) => L.T("{0} h {1} min", (int)span.TotalHours, span.Minutes);

    private SunDayTimes? Today() => _place is { } p ? Astronomy.SunDay(DateOnly.FromDateTime(DateTime.Now), p.Latitude, p.Longitude) : null;

    private void Render()
    {
        var now = DateTime.Now;
        var moon = Astronomy.Moon(DateTime.UtcNow);
        bool south = _place?.Latitude < 0;
        foreach (var disc in new[] { _moon, _bothMoon })
        {
            disc.Age = moon.Age;
            disc.Southern = south;
        }
        string lit = L.T("{0}% lit", Math.Round(moon.Illumination * 100));
        _moonText.Text = lit;
        _bothMoonText.Text = PhaseName(moon.Name);

        var day = Today();
        _arc.Day = day;
        _arc.Now = now;
        _arc.Refresh();
        string sun = day is null ? _error ?? "" : day.Sunrise is null ? (day.NoonAltitude > 0 ? L.T("The sun doesn't set today") : L.T("The sun doesn't rise today"))
            : now < day.Sunrise ? L.T("Sunrise {0}", Time(day.Sunrise))
            : now < day.Sunset ? L.T("Sunset {0}", Time(day.Sunset))
            : L.T("Sunrise {0}", Time(Astronomy.SunDay(DateOnly.FromDateTime(now).AddDays(1), _place!.Latitude, _place.Longitude).Sunrise));
        _sunText.Text = sun;
        _bothSunText.Text = $"{lit} · {sun}";
        ToolTip = $"{PhaseName(moon.Name)} · {lit}" + (day is null ? "" : $"\n↑ {Time(day.Sunrise)}  ↓ {Time(day.Sunset)}  ·  {Length(day.DayLength)}");
        if (_popup.IsOpen) BuildPanel();
        RefreshLarge();
        RefreshCompact();
    }

    private TextBlock Header(string text)
    {
        var header = WidgetUi.Text("CaptionText", text);
        header.Margin = new Thickness(4, 12, 0, 2);
        header.FontWeight = FontWeights.SemiBold;
        return header;
    }

    private void BuildPanel()
    {
        _panel.Children.Clear();
        Fill(_panel);
    }

    public override bool HasLargeView => true;

    /// <summary>Large on the desktop: what the panel shows, right on the card.</summary>
    public override FrameworkElement CreateLargeView() => PanelLargeView(L.T("Moon and sun"), Fill);

    private void Fill(StackPanel panel)
    {
        var now = DateTime.Now;
        var moon = Astronomy.Moon(DateTime.UtcNow);

        // The moon.
        var moonRow = new Grid { Margin = new Thickness(4, 0, 4, 0) };
        moonRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        moonRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        moonRow.Children.Add(new MoonDisc { Width = 56, Height = 56, Age = moon.Age, Southern = _place?.Latitude < 0, Margin = new Thickness(0, 0, 14, 0) });
        var moonText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        moonText.Children.Add(WidgetUi.Text("TitleText", PhaseName(moon.Name), 15));
        moonText.Children.Add(WidgetUi.Text("CaptionText", L.T("{0}% lit · day {1} of 29.5", Math.Round(moon.Illumination * 100), Math.Round(moon.Age * Astronomy.SynodicMonth, 1))));
        Grid.SetColumn(moonText, 1);
        moonRow.Children.Add(moonText);
        panel.Children.Add(moonRow);
        var full = Astronomy.NextMoonPhase(DateTime.UtcNow, 180).ToLocalTime();
        var fresh = Astronomy.NextMoonPhase(DateTime.UtcNow, 0).ToLocalTime();
        panel.Children.Add(WidgetUi.InfoRow(L.T("Next full moon"), $"{full:ddd d MMM, t} · {L.T("in {0} days", Math.Max(0, (full.Date - now.Date).Days))}"));
        panel.Children.Add(WidgetUi.InfoRow(L.T("Next new moon"), $"{fresh:ddd d MMM, t} · {L.T("in {0} days", Math.Max(0, (fresh.Date - now.Date).Days))}"));

        if (_place is not { } place)
        {
            panel.Children.Add(WidgetUi.Note(_error ?? L.T("Loading…")));
            return;
        }

        // The sun.
        var today = DateOnly.FromDateTime(now);
        var day = Astronomy.SunDay(today, place.Latitude, place.Longitude);
        var yesterday = Astronomy.SunDay(today.AddDays(-1), place.Latitude, place.Longitude);
        panel.Children.Add(Header(L.T("Sun in {0}", place.Name)));
        if (day.Sunrise is null && day.Sunset is null)
        {
            // Polar day or night (Tromsø in June and December): no arc and no rows of dashes, one line says why.
            bool midnightSun = day.NoonAltitude > 0;
            panel.Children.Add(WidgetUi.InfoRow(L.T("Sun"), midnightSun ? L.T("Up all day (midnight sun)") : L.T("Below the horizon all day (polar night)"),
                midnightSun ? "AccentOrangeBrush" : "TextPrimaryBrush"));
            if (!midnightSun && day.Dawn is not null)
                panel.Children.Add(WidgetUi.InfoRow(L.T("Twilight"), $"{Time(day.Dawn)} - {Time(day.Dusk)}", "TextSecondaryBrush"));
            panel.Children.Add(WidgetUi.InfoRow(L.T("Highest"), $"{Time(day.Noon)} · {Math.Round(day.NoonAltitude)}°"));
        }
        else
        {
            var arc = new SunArc { Height = 46, Margin = new Thickness(4, 2, 4, 4), Day = day, Now = now };
            panel.Children.Add(arc);
            if (day.Dawn is not null) panel.Children.Add(WidgetUi.InfoRow(L.T("Dawn"), Time(day.Dawn), "TextSecondaryBrush"));
            panel.Children.Add(WidgetUi.InfoRow(L.T("Sunrise"), Time(day.Sunrise)));
            if (day.Sunrise is not null && day.Sunset is not null)
                panel.Children.Add(WidgetUi.InfoRow(L.T("Golden hour"), $"{Time(day.Sunrise)} - {Time(day.GoldenMorningEnd)} · {Time(day.GoldenEveningStart)} - {Time(day.Sunset)}", "AccentOrangeBrush"));
            panel.Children.Add(WidgetUi.InfoRow(L.T("Highest"), $"{Time(day.Noon)} · {Math.Round(day.NoonAltitude)}°"));
            panel.Children.Add(WidgetUi.InfoRow(L.T("Sunset"), Time(day.Sunset)));
            if (day.Dusk is not null) panel.Children.Add(WidgetUi.InfoRow(L.T("Dusk"), Time(day.Dusk), "TextSecondaryBrush"));
        }
        var change = day.DayLength - yesterday.DayLength;
        string sign = change >= TimeSpan.Zero ? "+" : "-";
        var abs = change.Duration();
        panel.Children.Add(WidgetUi.InfoRow(L.T("Day length"),
            $"{Length(day.DayLength)} ({sign}{(int)abs.TotalMinutes}:{abs.Seconds:00} {L.T("since yesterday")})"));

        // The length of the day over the year.
        var year = new List<double>();
        for (int d = 0; d < 365; d += 7)
            year.Add(Astronomy.SunDay(new DateOnly(today.Year, 1, 1).AddDays(d), place.Latitude, place.Longitude).DayLength.TotalHours);
        panel.Children.Add(Header(L.T("Day length over the year")));
        var chart = new Sparkline { Height = 34, Margin = new Thickness(4, 2, 4, 0), SecondaryStroke = Brushes.Transparent };
        chart.SetResourceReference(Sparkline.PrimaryStrokeProperty, "AccentYellowBrush");
        chart.SetData(year, Array.Empty<double>());
        panel.Children.Add(chart);

        // Tonight.
        var planets = Astronomy.VisiblePlanets(now, place.Latitude, place.Longitude);
        panel.Children.Add(Header(L.T("Planets tonight")));
        if (planets.Count == 0) panel.Children.Add(WidgetUi.Note(L.T("No bright planet is up in the dark tonight.")));
        foreach (var p in planets.OrderBy(p => p.Best))
            panel.Children.Add(WidgetUi.InfoRow(L.T(p.Planet.ToString()),
                L.T("best {0}, {1}° up in the {2}", p.Best.ToString("t", CultureInfo.CurrentCulture), Math.Round(p.Position.Altitude), DirectionName(Astronomy.Direction(p.Position.Azimuth)))));

        panel.Children.Add(Header(L.T("Coming up in the sky")));
        foreach (var e in Astronomy.UpcomingEvents(today, 4))
        {
            string what = e.Kind.StartsWith("shower:", StringComparison.Ordinal)
                ? L.T("{0} meteor shower, up to {1} an hour", L.T(e.Name), e.Kind[7..])
                : L.T(e.Name);
            panel.Children.Add(WidgetUi.InfoRow(e.Date.ToString("d MMM yyyy", CultureInfo.CurrentCulture), what));
        }
        panel.Children.Add(WidgetUi.Note(L.T("Worked out on this PC. Eclipses can't be seen from everywhere, and meteors are best after midnight away from city lights.")));
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        var moon = Astronomy.Moon(DateTime.UtcNow);
        tile.SetVisual(new MoonDisc { Width = 22, Height = 22, Age = moon.Age, Southern = _place?.Latitude < 0 });
        tile.Text = $"{Math.Round(moon.Illumination * 100)}%";
    }

    public static FrameworkElement SettingsView(SkySettings settings) => WidgetPlace.View(settings);
}
