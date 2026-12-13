using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Dock;
using CustomDock.Services;

namespace CustomDock.Widgets;

public sealed class MeetingSettings : ObservableObject
{
    private bool _useCalendarFeeds = true;
    private string _feeds = "";
    private bool _notch = true;

    /// <summary>Also read the links of the Calendar widgets on the dock.</summary>
    public bool UseCalendarFeeds { get => _useCalendarFeeds; set => Set(ref _useCalendarFeeds, value); }

    /// <summary>More iCal (.ics) links, one per line.</summary>
    public string Feeds { get => _feeds; set => Set(ref _feeds, value ?? ""); }

    /// <summary>A live activity in the notch five minutes before, with Join.</summary>
    public bool Notch { get => _notch; set => Set(ref _notch, value); }

    public IReadOnlyList<string> FeedList => Feeds.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>
/// The next meeting as a ring that fills in the hour before it (and with the time left once it runs), today's timeline,
/// and a notch countdown with Join five minutes before.
/// </summary>
public sealed class MeetingsWidget : WidgetBase
{
    public const string Icon = "M12,3 A9,9 0 1 1 3,12 A9,9 0 0 1 12,3 Z M12,7 V12 L15,14 M3,12 H5 M19,12 H21";
    private static readonly TimeSpan NotchBefore = TimeSpan.FromMinutes(5);
    private static readonly HashSet<string> Announced = new();

    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(20) };
    private readonly DispatcherTimer _reload = new() { Interval = TimeSpan.FromMinutes(15) };
    private readonly StackPanel _ringLayout;
    private readonly RingGauge _ring;
    private readonly TextBlock _ringValue;
    private readonly TextBlock _ringCaption;
    private readonly StackPanel _timelineLayout;
    private readonly TextBlock _timelineTitle;
    private readonly TextBlock _timelineTime;
    private readonly Canvas _timeline;
    private readonly Popup _popup;
    private readonly StackPanel _panel;
    private MeetingSettings _settings = new();
    private List<CalendarEntry> _events = new();
    private string? _error;
    private bool _loading;

    public MeetingsWidget()
    {
        Background = Brushes.Transparent;
        var ring = WidgetUi.Ring(L.T("Next"), "AccentBlueBrush", "BlueTrackBrush");
        (_ring, _ringValue, _ringCaption) = (ring.Ring, ring.Value, (TextBlock)ring.Panel.Children[1]);
        _ringLayout = new StackPanel { Name = "Layout_ring", VerticalAlignment = VerticalAlignment.Center, Children = { ring.Panel } };

        _timelineTitle = WidgetUi.Text("TitleText", L.T("Meetings"), 13);
        _timelineTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        _timelineTime = WidgetUi.Text("CaptionText");
        _timeline = new Canvas { Height = 6, Margin = new Thickness(0, 4, 0, 0), ClipToBounds = true };
        _timelineLayout = new StackPanel { Name = "Layout_timeline", VerticalAlignment = VerticalAlignment.Center, Width = 170, Children = { _timelineTitle, _timelineTime, _timeline } };
        _timeline.SizeChanged += (_, _) => DrawTimeline();

        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Standard, L.T("Today's meetings"), null);
        Content = new Grid { Background = Brushes.Transparent, Children = { _ringLayout, _timelineLayout, _popup } };
        Cursor = System.Windows.Input.Cursors.Hand;
        MouseLeftButtonUp += (_, e) =>
        {
            if (DockDragHelper.JustDragged) return;
            e.Handled = true;
            BuildPanel();
            OpenPopup(_popup);
        };
        _tick.Tick += (_, _) => Render();
        _reload.Tick += (_, _) => _ = LoadAsync();
    }

    protected override void OnAttached()
    {
        if (!IsPreview)
        {
            _settings = GetSettings<MeetingSettings>();
            _settings.PropertyChanged += OnSettingsChanged;
            _tick.Start();
            _reload.Start();
        }
        _ = LoadAsync();
    }

    protected override void OnDetached()
    {
        _settings.PropertyChanged -= OnSettingsChanged;
        _tick.Stop();
        _reload.Stop();
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MeetingSettings.Feeds) or nameof(MeetingSettings.UseCalendarFeeds)) _ = LoadAsync();
    }

    protected override void OnVariantChanged()
    {
        ShowLayout(_ringLayout, _timelineLayout);
        Render();
    }

    /// <summary>This widget's links and, when allowed, those of the Calendar widgets.</summary>
    private List<string> Feeds()
    {
        var feeds = new List<string>(_settings.FeedList);
        if (_settings.UseCalendarFeeds)
        {
            foreach (var item in ItemDataStore.Flatten(AppServices.Config.Items).Where(i => i.Kind == DockItemKind.Widget && i.Widget == "calendar").ToList())
                feeds.AddRange(AppServices.ConfigService.GetItemSettings<CalendarSettings>(item).FeedList);
        }
        return feeds.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private async Task LoadAsync()
    {
        if (IsPreview)
        {
            var at = DateTime.Now.AddMinutes(25);
            at = at.AddSeconds(-at.Second);
            var earlier = DateTime.Today.AddHours(Math.Max(0, DateTime.Now.Hour - 2));
            _events = new()
            {
                new(L.T("Stand-up"), earlier, earlier.AddMinutes(15), false, null, null),
                new(L.T("Design review"), at, at.AddMinutes(45), false, null, "https://meet.google.com/abc-defg-hij"),
                new(L.T("1:1"), at.AddHours(2), at.AddHours(2.5), false, null, null),
            };
            Render();
            return;
        }
        if (_loading) return;
        var feeds = Feeds();
        if (feeds.Count == 0)
        {
            _events = new();
            _error = L.T("Add a calendar link in the widget settings, or add a Calendar widget.");
            Render();
            return;
        }
        _loading = true;
        try
        {
            _events = (await CalendarService.GetUpcomingAsync(feeds, 2)).Where(e => !e.AllDay).OrderBy(e => e.Start).ToList();
            _error = null;
        }
        catch (Exception ex)
        {
            _error = L.T("The calendar couldn't be loaded. Check the link.");
            Log.Warn($"Meetings feed failed: {ex.Message}");
        }
        finally
        {
            _loading = false;
        }
        Render();
    }

    private CalendarEntry? Current(DateTime now) => MeetingMath.Current(_events, now, e => e.Start, e => e.End, e => e.AllDay);

    private static string Left(TimeSpan span)
    {
        if (span.TotalMinutes < 1) return L.T("now");
        if (span.TotalMinutes < 60) return L.T("{0} min", (int)Math.Ceiling(span.TotalMinutes));
        if (span.TotalHours < 24) return L.T("{0} h {1} min", (int)span.TotalHours, span.Minutes);
        return L.T("{0} d", (int)Math.Round(span.TotalDays));
    }

    /// <summary>The short text inside the ring: minutes to go, or minutes left.</summary>
    private static string Short(CalendarEntry meeting, DateTime now)
    {
        var span = now >= meeting.Start ? meeting.End - now : meeting.Start - now;
        if (span.TotalMinutes < 60) return ((int)Math.Ceiling(span.TotalMinutes)).ToString(CultureInfo.CurrentCulture);
        if (span.TotalHours < 24) return ((int)span.TotalHours).ToString(CultureInfo.CurrentCulture) + "h";
        return ((int)Math.Round(span.TotalDays)).ToString(CultureInfo.CurrentCulture) + "d";
    }

    private string When(CalendarEntry meeting, DateTime now) => now >= meeting.Start
        ? L.T("Ends in {0}", Left(meeting.End - now))
        : meeting.Start.Date == now.Date ? L.T("In {0} · {1}", Left(meeting.Start - now), meeting.Start.ToString("t", CultureInfo.CurrentCulture))
        : L.T("Tomorrow {0}", meeting.Start.ToString("t", CultureInfo.CurrentCulture));

    /// <summary>A smart stack shows the meetings while one is on, and in the half hour before the next.</summary>
    public override int Relevance(DateTime now)
    {
        int score = base.Relevance(now);
        if (Current(now) is not null) score = Math.Max(score, 75);
        if (_events.Any(e => !e.AllDay && e.Start > now && e.Start - now <= TimeSpan.FromMinutes(30))) return 85;
        return score;
    }

    private void Render()
    {
        var now = DateTime.Now;
        var meeting = Current(now);
        bool running = meeting is not null && now >= meeting.Start;
        string fill = running ? "AccentGreenBrush" : meeting is not null && meeting.Start - now <= NotchBefore ? "AccentOrangeBrush" : "AccentBlueBrush";
        _ring.SetResourceReference(RingGauge.FillProperty, fill);
        _ring.SetResourceReference(RingGauge.TrackProperty, WidgetUi.TrackFor(fill));
        _ring.Value = meeting is null ? 0 : MeetingMath.Progress(meeting.Start, meeting.End, now) * 100;
        _ring.Maximum = 100;
        _ringValue.Text = meeting is null ? "-" : Short(meeting, now);
        _ringCaption.Text = running ? L.T("Left") : L.T("Next");

        _timelineTitle.Text = meeting?.Title ?? _error ?? L.T("No more meetings today");
        _timelineTime.Text = meeting is null ? "" : When(meeting, now);
        DrawTimeline();

        ToolTip = meeting is null ? _error ?? L.T("No more meetings today")
            : $"{meeting.Title}\n{meeting.Start:t} - {meeting.End:t} · {When(meeting, now)}" + (meeting.Location is { } l ? $"\n{l}" : "");
        if (!IsPreview) Announce(meeting, now);
        if (_popup.IsOpen) BuildPanel();
        RefreshLarge();
        RefreshCompact();
    }

    /// <summary>Today from 8 to 20 (or wider to fit the meetings): a block per meeting and a line for now.</summary>
    private void DrawTimeline()
    {
        _timeline.Children.Clear();
        double width = _timeline.ActualWidth;
        if (width <= 0) return;
        var now = DateTime.Now;
        var today = _events.Where(e => e.Start.Date == now.Date || e.End.Date == now.Date && e.End > now.Date).ToList();
        double from = Math.Min(8, today.Select(e => e.Start.Date < now.Date ? 0 : e.Start.TimeOfDay.TotalHours).DefaultIfEmpty(8).Min());
        double to = Math.Max(20, today.Select(e => e.End.Date > now.Date ? 24 : e.End.TimeOfDay.TotalHours).DefaultIfEmpty(20).Max());
        from = Math.Min(from, now.TimeOfDay.TotalHours);
        to = Math.Max(to, now.TimeOfDay.TotalHours);
        double X(DateTime t) => Math.Clamp(((t - now.Date).TotalHours - from) / (to - from), 0, 1) * width;

        var track = new Rectangle { Width = width, Height = 6, RadiusX = 3, RadiusY = 3 };
        track.SetResourceReference(Shape.FillProperty, "SubtleFillBrush");
        _timeline.Children.Add(track);
        foreach (var e in today)
        {
            double left = X(e.Start), right = X(e.End);
            var block = new Rectangle { Width = Math.Max(3, right - left), Height = 6, RadiusX = 3, RadiusY = 3 };
            block.SetResourceReference(Shape.FillProperty, e.End <= now ? "TextTertiaryBrush" : e.Start <= now ? "AccentGreenBrush" : "AccentBlueBrush");
            Canvas.SetLeft(block, left);
            _timeline.Children.Add(block);
        }
        var marker = new Rectangle { Width = 2, Height = 6 };
        marker.SetResourceReference(Shape.FillProperty, "TextPrimaryBrush");
        Canvas.SetLeft(marker, Math.Clamp(X(now) - 1, 0, Math.Max(0, width - 2)));
        _timeline.Children.Add(marker);
    }

    /// <summary>Five minutes before a meeting: a countdown in the notch, with Join when there is a link.</summary>
    private void Announce(CalendarEntry? meeting, DateTime now)
    {
        if (meeting is null || !_settings.Notch || now >= meeting.Start || meeting.Start - now > NotchBefore) return;
        string key = $"{meeting.Title}|{meeting.Start:O}";
        if (!Announced.Add(key)) return;
        var buttons = meeting.JoinUrl is { } url ? new[] { new ActivityRequest.Button(L.T("Join"), url) } : null;
        string title = meeting.Title.Length > ActivityRequest.MaxTitle ? meeting.Title[..(ActivityRequest.MaxTitle - 1)] + "…" : meeting.Title;
        string detail = $"{meeting.Start:t} - {meeting.End:t}" + (meeting.Location is { } l ? " · " + l : "");
        if (detail.Length > ActivityRequest.MaxDetail) detail = detail[..ActivityRequest.MaxDetail];
        var problem = ActivityHub.Apply(new ActivityRequest
        {
            Action = ActivityRequest.Kind.Start,
            Id = "meeting-" + ((uint)key.GetHashCode()).ToString(CultureInfo.InvariantCulture),
            Title = title,
            Detail = detail,
            Icon = "E8F1",
            Countdown = meeting.Start - now,
            Buttons = buttons,
            Lifetime = meeting.Start - now + TimeSpan.FromMinutes(5),
            Source = Descriptor.Name,
        });
        if (problem is not null) Log.Debug($"Meeting activity not shown: {problem}");
    }

    private void BuildPanel()
    {
        _panel.Children.Clear();
        Fill(_panel);
    }

    public override bool HasLargeView => true;

    /// <summary>Large on the desktop: what the panel shows, right on the card.</summary>
    public override FrameworkElement CreateLargeView() => PanelLargeView(L.T("Today's meetings"), Fill);

    private void Fill(StackPanel panel)
    {
        var now = DateTime.Now;
        var current = Current(now);
        var today = _events.Where(e => e.Start.Date == now.Date || e.Start < now && e.End > now).ToList();
        if (today.Count == 0)
        {
            panel.Children.Add(WidgetUi.EmptyState("", _error ?? L.T("No more meetings today")));
        }
        foreach (var e in today)
        {
            bool past = e.End <= now;
            var grid = new Grid { Opacity = past ? 0.5 : 1 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var time = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            time.Children.Add(WidgetUi.Text("TitleText", e.Start.ToString("t", CultureInfo.CurrentCulture), 12));
            time.Children.Add(WidgetUi.Text("CaptionText", e.End.ToString("t", CultureInfo.CurrentCulture)));
            grid.Children.Add(time);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = WidgetUi.Text("TitleText", e.Title, 13);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            text.Children.Add(title);
            string sub = past ? L.T("Over") : When(e, now);
            if (e.Location is { } location) sub += " · " + location;
            var caption = WidgetUi.Text("CaptionText", sub);
            caption.TextTrimming = TextTrimming.CharacterEllipsis;
            if (ReferenceEquals(e, current)) caption.SetResourceReference(TextBlock.ForegroundProperty, now >= e.Start ? "AccentGreenBrush" : "AccentBlueBrush");
            text.Children.Add(caption);
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            if (!past && e.JoinUrl is { } url)
            {
                var join = new Button { Content = L.T("Join"), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                join.Click += (_, _) =>
                {
                    ClosePopup(_popup);
                    WidgetUi.Open(url);
                };
                Grid.SetColumn(join, 2);
                grid.Children.Add(join);
            }
            var row = new Border { Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(7), Child = grid };
            if (ReferenceEquals(e, current)) row.SetResourceReference(Border.BackgroundProperty, "SubtleFillBrush");
            panel.Children.Add(row);
        }
        var tomorrow = _events.FirstOrDefault(e => e.Start.Date == now.Date.AddDays(1));
        if (tomorrow is not null)
            panel.Children.Add(WidgetUi.InfoRow(L.T("First tomorrow"), $"{tomorrow.Start:t} · {tomorrow.Title}", "TextSecondaryBrush"));
        if (!IsPreview && _settings.Notch)
            panel.Children.Add(WidgetUi.Note(L.T("Five minutes before a meeting, a countdown with Join appears in the notch.")));
        panel.Children.Add(WidgetUi.Buttons((L.T("Refresh"), () => _ = LoadAsync())));
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        var now = DateTime.Now;
        var meeting = Current(now);
        if (meeting is null)
        {
            tile.ShowGlyph(Descriptor.Icon, "TextSecondaryBrush");
            tile.Text = null;
            return;
        }
        bool running = now >= meeting.Start;
        string fill = running ? "AccentGreenBrush" : "AccentBlueBrush";
        tile.ShowRing(MeetingMath.Progress(meeting.Start, meeting.End, now) * 100, 100, fill, WidgetUi.TrackFor(fill), Short(meeting, now));
        tile.Text = running ? L.T("Left") : meeting.Start.ToString("t", CultureInfo.CurrentCulture);
    }
}
