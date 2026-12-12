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

public sealed class CountdownEvent
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    /// <summary>yyyy-MM-dd.</summary>
    public string Date { get; set; } = "";
    /// <summary>When it was added (yyyy-MM-dd), where the ring starts.</summary>
    public string Added { get; set; } = "";
    public string Emoji { get; set; } = "🏖️";
    public int Color { get; set; }

    internal DateOnly? Day => DateOnly.TryParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    internal DateOnly? AddedDay => DateOnly.TryParseExact(Added, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}

public sealed class CountdownEventData
{
    public List<CountdownEvent> Events { get; set; } = new();
    /// <summary>Events already celebrated in the notch.</summary>
    public List<string> Celebrated { get; set; } = new();
}

/// <summary>"12 days to the holiday": several events with an emoji and a color, and confetti in the notch on the day.</summary>
public sealed class EventCountdownWidget : WidgetBase
{
    public const string Icon = "M12,3 L14.4,8.6 L20.5,9.2 L15.9,13.2 L17.3,19.2 L12,16 L6.7,19.2 L8.1,13.2 L3.5,9.2 L9.6,8.6 Z";

    private static readonly string[] Emojis = { "🏖️", "✈️", "🎉", "🎂", "🎄", "🎓", "💍", "⚽", "🎮", "🎬", "🏁", "❤️" };
    private static readonly string[] Colors = { "AccentBlueBrush", "AccentGreenBrush", "AccentOrangeBrush", "AccentMagentaBrush", "AccentPinkBrush", "AccentCyanBrush" };

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(5) };
    private readonly StackPanel _nextLayout;
    private readonly TextBlock _nextEmoji;
    private readonly TextBlock _nextDays;
    private readonly TextBlock _nextName;
    private readonly StackPanel _ringLayout;
    private readonly RingGauge _ring;
    private readonly TextBlock _ringValue;
    private readonly TextBlock _ringCaption;
    private readonly Popup _popup;
    private readonly StackPanel _panel;
    private CountdownEventData _data = new();

    public EventCountdownWidget()
    {
        Background = Brushes.Transparent;
        _nextEmoji = new TextBlock { FontSize = 22, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        _nextDays = WidgetUi.Text("TitleText", "-", 15);
        _nextName = WidgetUi.Text("CaptionText");
        _nextName.MaxWidth = 130;
        _nextName.TextTrimming = TextTrimming.CharacterEllipsis;
        _nextLayout = new StackPanel
        {
            Name = "Layout_next",
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _nextEmoji, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _nextDays, _nextName } } },
        };
        var ring = WidgetUi.Ring("", "AccentBlueBrush", "BlueTrackBrush");
        (_ring, _ringValue, _ringCaption) = (ring.Ring, ring.Value, (TextBlock)ring.Panel.Children[1]);
        _ringLayout = new StackPanel { Name = "Layout_ring", VerticalAlignment = VerticalAlignment.Center, Children = { ring.Panel } };

        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Standard, L.T("Countdowns"), null);
        Content = new Grid { Background = Brushes.Transparent, Children = { _nextLayout, _ringLayout, _popup } };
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

    private static string Key(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    protected override void OnAttached()
    {
        _data = IsPreview
            ? new CountdownEventData { Events = { new CountdownEvent { Name = L.T("Holiday"), Date = Key(Today.AddDays(12)), Added = Key(Today.AddDays(-20)) } } }
            : JsonStore.LoadData<CountdownEventData>(StateKey);
        if (!IsPreview) _timer.Start();
        Render();
    }

    protected override void OnDetached() => _timer.Stop();

    protected override void OnVariantChanged()
    {
        ShowLayout(_nextLayout, _ringLayout);
        Render();
    }

    private void Save()
    {
        if (!IsPreview) JsonStore.SaveData(StateKey, _data);
        Render();
        if (_popup.IsOpen) BuildPanel();
    }

    /// <summary>The events still to come (today included), soonest first.</summary>
    private List<CountdownEvent> Coming => _data.Events.Where(e => e.Day >= Today).OrderBy(e => e.Day).ToList();

    private string ColorOf(CountdownEvent e) => Colors[Math.Abs(e.Color) % Colors.Length];

    private static double Progress(CountdownEvent e)
    {
        if (e.Day is not { } day) return 0;
        var start = e.AddedDay ?? day.AddDays(-30);
        int total = Math.Max(1, day.DayNumber - start.DayNumber);
        return Math.Clamp((Today.DayNumber - start.DayNumber) / (double)total, 0, 1);
    }

    private void Render()
    {
        var next = Coming.FirstOrDefault();
        if (next?.Day is { } day)
        {
            int days = DayMath.DaysUntil(Today, day);
            _nextEmoji.Text = next.Emoji;
            _nextDays.Text = days == 0 ? L.T("Today!") : L.T("{0} days", days);
            _nextName.Text = next.Name;
            string fill = ColorOf(next);
            _ring.SetResourceReference(RingGauge.FillProperty, fill);
            _ring.SetResourceReference(RingGauge.TrackProperty, WidgetUi.TrackFor(fill));
            _ring.Maximum = 1;
            _ring.Value = Progress(next);
            _ringValue.Text = days.ToString(CultureInfo.CurrentCulture);
            _ringCaption.Text = next.Emoji;
            ToolTip = string.Join("\n", Coming.Take(5).Select(e => $"{e.Emoji} {e.Name} · {HolidaysWidget.Until(DayMath.DaysUntil(Today, e.Day!.Value))}"));
        }
        else
        {
            _nextEmoji.Text = "⏳";
            _nextDays.Text = L.T("Countdown");
            _nextName.Text = L.T("Click to add an event");
            _ring.Value = 0;
            _ringValue.Text = "+";
            _ringCaption.Text = "";
            ToolTip = L.T("Click to add an event");
        }
        Celebrate();
        if (_popup.IsOpen) BuildPanel();
        RefreshCompact();
    }

    private void Celebrate()
    {
        if (IsPreview) return;
        var due = _data.Events.Where(e => e.Day == Today && !_data.Celebrated.Contains(e.Id)).ToList();
        if (due.Count == 0) return;
        foreach (var e in due)
        {
            _data.Celebrated.Add(e.Id);
            LiveActivities.Raise(new LiveAlert("", $"{e.Emoji} {e.Name}", L.T("The day is here!"), TimeSpan.FromSeconds(12), Array.Empty<LiveAction>(), Celebrate: true));
            AppServices.Notifications.Show($"{e.Emoji} {e.Name}", L.T("The day is here!"), "event-" + Item.Id);
        }
        // Forget celebrations of events that are gone.
        _data.Celebrated.RemoveAll(id => _data.Events.All(e => e.Id != id));
        JsonStore.SaveData(StateKey, _data);
    }

    private void BuildPanel()
    {
        _panel.Children.Clear();
        var all = _data.Events.OrderBy(e => e.Day < Today).ThenBy(e => e.Day).ToList();
        if (all.Count == 0)
            _panel.Children.Add(WidgetUi.EmptyState("", L.T("No countdowns yet"), L.T("Add a trip, a birthday or a launch, and see the days go by.")));
        foreach (var e in all)
        {
            if (e.Day is not { } day) continue;
            int days = DayMath.DaysUntil(Today, day);
            bool past = days < 0;
            var grid = new Grid { Opacity = past ? 0.5 : 1 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(new TextBlock { Text = e.Emoji, FontSize = 18, VerticalAlignment = VerticalAlignment.Center });
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var name = WidgetUi.Text("TitleText", e.Name, 13);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            text.Children.Add(name);
            text.Children.Add(WidgetUi.Text("CaptionText", day.ToString("dddd, d MMMM yyyy", CultureInfo.CurrentCulture)));
            var bar = new Grid { Height = 4, Margin = new Thickness(0, 4, 0, 0) };
            var track = new Border { CornerRadius = new CornerRadius(2) };
            track.SetResourceReference(Border.BackgroundProperty, "SubtleFillBrush");
            var fill = new Border { CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left };
            fill.SetResourceReference(Border.BackgroundProperty, ColorOf(e));
            bar.Children.Add(track);
            bar.Children.Add(fill);
            double progress = past ? 1 : Progress(e);
            bar.SizeChanged += (_, args) => fill.Width = args.NewSize.Width * progress;
            text.Children.Add(bar);
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            var when = WidgetUi.Text("TitleText", past ? L.T("Over") : days == 0 ? L.T("Today!") : L.T("{0} days", days), 13);
            when.VerticalAlignment = VerticalAlignment.Center;
            when.Margin = new Thickness(10, 0, 4, 0);
            when.SetResourceReference(TextBlock.ForegroundProperty, past ? "TextSecondaryBrush" : ColorOf(e));
            Grid.SetColumn(when, 2);
            grid.Children.Add(when);
            if (!IsPreview)
            {
                var remove = WidgetUi.IconButton("", L.T("Remove"), 24, 10);
                remove.Click += (_, _) =>
                {
                    _data.Events.Remove(e);
                    Save();
                };
                Grid.SetColumn(remove, 3);
                grid.Children.Add(remove);
            }
            _panel.Children.Add(new Border { Padding = new Thickness(6, 6, 6, 6), Child = grid });
        }
        if (!IsPreview) _panel.Children.Add(AddRow());
    }

    private UIElement AddRow()
    {
        var box = new StackPanel { Margin = new Thickness(4, 10, 4, 0) };
        var header = WidgetUi.Text("CaptionText", L.T("Add a countdown"));
        header.FontWeight = FontWeights.SemiBold;
        box.Children.Add(header);
        var name = new TextBox { MaxLength = 40, Margin = new Thickness(0, 4, 0, 4) };
        var hint = WidgetUi.Text("CaptionText", L.T("Name, e.g. Summer holiday"));
        hint.IsHitTestVisible = false;
        hint.Margin = new Thickness(8, 0, 0, 0);
        hint.VerticalAlignment = VerticalAlignment.Center;
        name.TextChanged += (_, _) => hint.Visibility = name.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.Children.Add(new Grid { Children = { name, hint } });
        var row = new WrapPanel();
        var date = new DatePicker { SelectedDate = DateTime.Today.AddDays(7), DisplayDateStart = DateTime.Today, Width = 130, Margin = new Thickness(0, 0, 6, 6) };
        var emoji = new ComboBox { ItemsSource = Emojis, SelectedIndex = 0, Width = 56, Margin = new Thickness(0, 0, 6, 6) };
        var add = new Button { Content = L.T("Add"), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 0, 6) };
        add.Click += (_, _) =>
        {
            if (name.Text.Trim().Length == 0 || date.SelectedDate is not { } day) return;
            _data.Events.Add(new CountdownEvent
            {
                Name = name.Text.Trim(),
                Date = Key(DateOnly.FromDateTime(day)),
                Added = Key(Today),
                Emoji = emoji.SelectedItem as string ?? "🎉",
                Color = _data.Events.Count,
            });
            Save();
        };
        row.Children.Add(date);
        row.Children.Add(emoji);
        row.Children.Add(add);
        box.Children.Add(row);
        return box;
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        var next = Coming.FirstOrDefault();
        if (next?.Day is not { } day)
        {
            tile.ShowGlyph(Descriptor.Icon, "TextSecondaryBrush");
            tile.Text = null;
            return;
        }
        string fill = ColorOf(next);
        int days = DayMath.DaysUntil(Today, day);
        tile.ShowRing(Progress(next), 1, fill, WidgetUi.TrackFor(fill), days.ToString(CultureInfo.CurrentCulture));
        tile.Text = next.Emoji;
    }
}
