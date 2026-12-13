using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Dock;

namespace CustomDock.Widgets;

public sealed class Habit
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    /// <summary>Days done, as yyyy-MM-dd.</summary>
    public List<string> Done { get; set; } = new();

    internal HashSet<DateOnly> Days() => Done
        .Select(d => DateOnly.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : (DateOnly?)null)
        .Where(d => d is not null).Select(d => d!.Value).ToHashSet();
}

/// <summary>Kept only on this PC, in the widget's own data file.</summary>
public sealed class HabitData
{
    public List<Habit> Habits { get; set; } = new();
}

/// <summary>
/// Daily habits as concentric rings (each fills with the last seven days), a check per habit for today, streaks and a
/// year grid. The data stays on this PC.
/// </summary>
public sealed class HabitsWidget : WidgetBase
{
    public const string Icon = "M12,3 A9,9 0 1 1 3,12 M12,7 A5,5 0 1 1 7,12 M12,11 A1,1 0 1 1 11,12";
    public const int MaxHabits = 5;

    private static readonly string[] Colors = { "AccentGreenBrush", "AccentBlueBrush", "AccentMagentaBrush", "AccentOrangeBrush", "AccentCyanBrush" };

    private readonly DispatcherTimer _midnight = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly Grid _ringsLayout;
    private readonly Grid _rings;
    private readonly TextBlock _ringsText;
    private readonly StackPanel _listLayout;
    private readonly Grid _listRings;
    private readonly StackPanel _listNames;
    private readonly Popup _popup;
    private readonly StackPanel _panel;
    private HabitData _data = new();
    private DateOnly _today = DateOnly.FromDateTime(DateTime.Now);

    public HabitsWidget()
    {
        Background = Brushes.Transparent;
        _rings = new Grid { Width = 34, Height = 34 };
        _ringsText = new TextBlock { FontSize = 9, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _ringsText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        _ringsLayout = new Grid { Name = "Layout_rings", VerticalAlignment = VerticalAlignment.Center, Children = { _rings } };

        _listRings = new Grid { Width = 34, Height = 34, Margin = new Thickness(0, 0, 10, 0) };
        _listNames = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _listLayout = new StackPanel { Name = "Layout_list", Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { _listRings, _listNames } };

        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Wide, L.T("Habits"), null);
        Content = new Grid { Background = Brushes.Transparent, Children = { _ringsLayout, _listLayout, _popup } };
        Cursor = Cursors.Hand;
        MouseLeftButtonUp += (_, e) =>
        {
            if (DockDragHelper.JustDragged) return;
            e.Handled = true;
            BuildPanel();
            OpenPopup(_popup);
        };
        _midnight.Tick += (_, _) =>
        {
            var today = DateOnly.FromDateTime(DateTime.Now);
            if (today == _today) return;
            _today = today;
            Render();
        };
    }

    protected override void OnAttached()
    {
        _data = IsPreview ? Sample(_today) : JsonStore.LoadData<HabitData>(StateKey);
        if (!IsPreview) _midnight.Start();
        Render();
    }

    protected override void OnDetached() => _midnight.Stop();

    protected override void OnVariantChanged()
    {
        ShowLayout(_ringsLayout, _listLayout);
        Render();
    }

    private static HabitData Sample(DateOnly today)
    {
        var random = new Random(4);
        HabitData data = new();
        foreach (var name in new[] { L.T("Drink water"), L.T("Read 10 pages"), L.T("Walk") })
        {
            var habit = new Habit { Name = name };
            for (int i = 1; i < 120; i++)
                if (random.NextDouble() < 0.7) habit.Done.Add(today.AddDays(-i).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            if (data.Habits.Count != 1) habit.Done.Add(today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            data.Habits.Add(habit);
        }
        return data;
    }

    private void Save()
    {
        if (!IsPreview) JsonStore.SaveData(StateKey, _data);
        Render();
        if (_popup.IsOpen) BuildPanel();
        RefreshLarge();
    }

    private static string Key(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private string ColorOf(int index) => Colors[index % Colors.Length];

    /// <summary>How many of the last seven days (today included) the habit was done.</summary>
    private int Week(Habit habit)
    {
        var days = habit.Days();
        int count = 0;
        for (int i = 0; i < 7; i++) if (days.Contains(_today.AddDays(-i))) count++;
        return count;
    }

    private int DoneToday => _data.Habits.Count(h => h.Done.Contains(Key(_today)));

    private void DrawRings(Grid host, double size)
    {
        host.Children.Clear();
        int count = Math.Max(1, _data.Habits.Count);
        double thickness = count <= 2 ? 4 : count <= 3 ? 3.4 : 2.6;
        double gap = 1.2;
        for (int i = 0; i < count; i++)
        {
            double diameter = size - i * 2 * (thickness + gap);
            if (diameter < 8) break;
            string fill = ColorOf(i);
            var ring = new RingGauge
            {
                Width = diameter,
                Height = diameter,
                Thickness = thickness,
                Maximum = 7,
                Value = i < _data.Habits.Count ? Week(_data.Habits[i]) : 0,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ring.SetResourceReference(RingGauge.FillProperty, fill);
            ring.SetResourceReference(RingGauge.TrackProperty, WidgetUi.TrackFor(fill));
            host.Children.Add(ring);
        }
    }

    private void Render()
    {
        DrawRings(_rings, 34);
        DrawRings(_listRings, 34);
        _ringsText.Text = _data.Habits.Count == 0 ? "+" : $"{DoneToday}/{_data.Habits.Count}";
        if (_data.Habits.Count <= 1) _rings.Children.Add(_ringsText);

        _listNames.Children.Clear();
        if (_data.Habits.Count == 0)
        {
            _listNames.Children.Add(WidgetUi.Text("TitleText", L.T("Habits"), 13));
            _listNames.Children.Add(WidgetUi.Text("CaptionText", L.T("Click to add one")));
        }
        foreach (var (habit, index) in _data.Habits.Take(3).Select((h, i) => (h, i)))
        {
            bool done = habit.Done.Contains(Key(_today));
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(WidgetUi.Glyph(done ? "" : "", 9, done ? ColorOf(index) : "TextTertiaryBrush"));
            var name = WidgetUi.Text("CaptionText", habit.Name);
            name.Margin = new Thickness(4, 0, 0, 0);
            name.MaxWidth = 110;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            row.Children.Add(name);
            _listNames.Children.Add(row);
        }

        ToolTip = _data.Habits.Count == 0
            ? L.T("Click to add a habit.")
            : string.Join("\n", _data.Habits.Select(h => $"{(h.Done.Contains(Key(_today)) ? "✓" : "○")} {h.Name}  ·  {L.T("{0}-day streak", HabitMath.Streak(h.Days(), _today))}"));
        RefreshCompact();
    }

    private void Toggle(Habit habit)
    {
        string key = Key(_today);
        if (!habit.Done.Remove(key)) habit.Done.Add(key);
        Save();
    }

    private void BuildPanel()
    {
        _panel.Children.Clear();
        Fill(_panel);
    }

    public override bool HasLargeView => true;

    /// <summary>Large on the desktop: what the panel shows, right on the card.</summary>
    public override FrameworkElement CreateLargeView() => PanelLargeView(L.T("Habits"), Fill);

    private void Fill(StackPanel panel)
    {
        if (_data.Habits.Count == 0)
            panel.Children.Add(WidgetUi.EmptyState("", L.T("No habits yet"), L.T("Add up to five things you want to do every day. They stay on this PC.")));

        foreach (var (habit, index) in _data.Habits.Select((h, i) => (h, i)).ToList())
        {
            bool done = habit.Done.Contains(Key(_today));
            var days = habit.Days();
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var check = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1.5), Margin = new Thickness(0, 0, 10, 0) };
            check.SetResourceReference(Border.BorderBrushProperty, ColorOf(index));
            if (done)
            {
                check.SetResourceReference(Border.BackgroundProperty, ColorOf(index));
                check.Child = WidgetUi.Glyph("", 10, "OnAccentBrush");
                ((FrameworkElement)check.Child).HorizontalAlignment = HorizontalAlignment.Center;
                ((FrameworkElement)check.Child).VerticalAlignment = VerticalAlignment.Center;
            }
            grid.Children.Add(check);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(WidgetUi.Text("TitleText", habit.Name, 13));
            text.Children.Add(WidgetUi.Text("CaptionText", L.T("{0}-day streak · best {1} · {2}/7 this week", HabitMath.Streak(days, _today), HabitMath.Longest(days), Week(habit))));
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            var week = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
            for (int i = 6; i >= 0; i--)
            {
                var dot = new Ellipse { Width = 7, Height = 7, Margin = new Thickness(1.5, 0, 1.5, 0) };
                dot.SetResourceReference(Shape.FillProperty, days.Contains(_today.AddDays(-i)) ? ColorOf(index) : "SubtleFillBrush");
                week.Children.Add(dot);
            }
            Grid.SetColumn(week, 2);
            grid.Children.Add(week);

            var remove = WidgetUi.IconButton("", L.T("Remove"), 24, 10);
            remove.Click += (_, _) =>
            {
                if (habit.Done.Count > 0)
                {
                    ClosePopup(_popup);
                    if (ConfirmDialog.Show(L.T("Remove \"{0}\"?", habit.Name), L.T("Its history is deleted too."), "", null,
                            new DialogButton("cancel", L.T("Cancel"), IsCancel: true),
                            new DialogButton("remove", L.T("Remove"), DialogButtonKind.Danger)) != "remove") return;
                }
                _data.Habits.Remove(habit);
                Save();
            };
            Grid.SetColumn(remove, 3);
            grid.Children.Add(remove);

            var row = WidgetUi.HoverRow(grid, () => Toggle(habit));
            row.ToolTip = done ? L.T("Click to mark as not done today") : L.T("Click to mark as done today");
            panel.Children.Add(row);
        }

        if (_data.Habits.Count < MaxHabits) panel.Children.Add(AddBox());
        if (_data.Habits.Count > 0) panel.Children.Add(YearGrid());
        panel.Children.Add(WidgetUi.Note(L.T("Your habits are kept only on this PC.")));
    }

    private UIElement AddBox()
    {
        var box = new TextBox { Margin = new Thickness(4, 8, 6, 0), MaxLength = 40, VerticalContentAlignment = VerticalAlignment.Center };
        var hint = WidgetUi.Text("CaptionText", L.T("New habit, e.g. Drink water"));
        hint.IsHitTestVisible = false;
        hint.Margin = new Thickness(12, 8, 0, 0);
        hint.VerticalAlignment = VerticalAlignment.Center;
        box.TextChanged += (_, _) => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        void Add()
        {
            string name = box.Text.Trim();
            if (name.Length == 0 || _data.Habits.Count >= MaxHabits) return;
            _data.Habits.Add(new Habit { Name = name });
            Save();
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            e.Handled = true;
            Add();
        };
        var button = new Button { Content = L.T("Add"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 8, 4, 0) };
        button.Click += (_, _) => Add();
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(box);
        grid.Children.Add(hint);
        Grid.SetColumn(button, 1);
        grid.Children.Add(button);
        return grid;
    }

    /// <summary>The last year: a column per week, a square per day, darker when more habits were done.</summary>
    private UIElement YearGrid()
    {
        const int weeks = 53;
        const double cell = 5.5, gap = 1.3;
        var start = HabitMath.GridStart(_today, weeks);
        var sets = _data.Habits.Select(h => h.Days()).ToList();
        var canvas = new Canvas { Width = weeks * (cell + gap), Height = 7 * (cell + gap), Margin = new Thickness(4, 12, 4, 0), HorizontalAlignment = HorizontalAlignment.Left };
        for (int w = 0; w < weeks; w++)
            for (int d = 0; d < 7; d++)
            {
                var day = start.AddDays(w * 7 + d);
                if (day > _today) continue;
                int done = sets.Count(s => s.Contains(day));
                int level = HabitMath.Level(done, sets.Count);
                var square = new Rectangle { Width = cell, Height = cell, RadiusX = 1.5, RadiusY = 1.5 };
                if (level == 0) square.SetResourceReference(Shape.FillProperty, "SubtleFillBrush");
                else
                {
                    square.SetResourceReference(Shape.FillProperty, "AccentGreenBrush");
                    square.Opacity = 0.25 + level * 0.1875;
                }
                square.ToolTip = $"{day.ToString("D", CultureInfo.CurrentCulture)}: {done}/{sets.Count}";
                Canvas.SetLeft(square, w * (cell + gap));
                Canvas.SetTop(square, d * (cell + gap));
                canvas.Children.Add(square);
            }
        var header = WidgetUi.Text("CaptionText", L.T("The last year"));
        header.Margin = new Thickness(4, 12, 0, 0);
        return new StackPanel { Children = { header, canvas } };
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        if (_data.Habits.Count == 0)
        {
            tile.ShowGlyph(Descriptor.Icon, "TextPrimaryBrush");
            tile.Text = null;
            return;
        }
        tile.ShowRing(DoneToday, _data.Habits.Count, "AccentGreenBrush", "GreenTrackBrush", $"{DoneToday}");
        tile.Text = $"{DoneToday}/{_data.Habits.Count}";
    }
}
