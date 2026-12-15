using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Dock;

namespace CustomDock.Widgets;

public sealed class ChanceSettings : ObservableObject
{
    private int _dice = 1;
    private string _options = "";

    public int Dice { get => _dice; set => Set(ref _dice, Math.Clamp(value, 1, 3)); }

    /// <summary>The wheel's options, one per line or separated by commas.</summary>
    public string Options { get => _options; set => Set(ref _options, value ?? ""); }

    public static IReadOnlyList<Choice<int>> DiceChoices { get; } = new[] { new Choice<int>(1, "1"), new Choice<int>(2, "2"), new Choice<int>(3, "3") };
}

/// <summary>A die drawn with its pips.</summary>
public sealed class DieFace : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(int), typeof(DieFace),
        new FrameworkPropertyMetadata(6, FrameworkPropertyMetadataOptions.AffectsRender));

    public int Value { get => (int)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    private static readonly (double X, double Y)[][] Pips =
    {
        new[] { (0.5, 0.5) },
        new[] { (0.27, 0.27), (0.73, 0.73) },
        new[] { (0.27, 0.27), (0.5, 0.5), (0.73, 0.73) },
        new[] { (0.27, 0.27), (0.73, 0.27), (0.27, 0.73), (0.73, 0.73) },
        new[] { (0.27, 0.27), (0.73, 0.27), (0.5, 0.5), (0.27, 0.73), (0.73, 0.73) },
        new[] { (0.27, 0.25), (0.73, 0.25), (0.27, 0.5), (0.73, 0.5), (0.27, 0.75), (0.73, 0.75) },
    };

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        var face = (Brush?)TryFindResource("TextPrimaryBrush") ?? Brushes.White;
        var pip = (Brush?)TryFindResource("DockSolidBrush") ?? Brushes.Black;
        var rect = new Rect((ActualWidth - size) / 2, (ActualHeight - size) / 2, size, size);
        dc.DrawRoundedRectangle(face, null, rect, size * 0.2, size * 0.2);
        foreach (var (x, y) in Pips[Math.Clamp(Value, 1, 6) - 1])
            dc.DrawEllipse(pip, null, new Point(rect.X + x * size, rect.Y + y * size), size * 0.09, size * 0.09);
    }
}

/// <summary>Roll dice, flip a coin, or spin a wheel of your own options.</summary>
public sealed class ChanceWidget : WidgetBase
{
    public const string Icon = "M5,3 H19 A2,2 0 0 1 21,5 V19 A2,2 0 0 1 19,21 H5 A2,2 0 0 1 3,19 V5 A2,2 0 0 1 5,3 Z M8,8 H8.01 M16,8 H16.01 M12,12 H12.01 M8,16 H8.01 M16,16 H16.01";

    private static readonly string[] WheelColors = { "AccentBlueBrush", "AccentGreenBrush", "AccentOrangeBrush", "AccentMagentaBrush", "AccentCyanBrush", "AccentPinkBrush", "AccentYellowBrush", "AccentPurpleBrush" };

    private readonly Random _random = new();
    private readonly StackPanel _diceLayout;
    private readonly StackPanel _dockDice;
    private readonly StackPanel _textLayout;
    private readonly TextBlock _textValue;
    private readonly TextBlock _textCaption;
    private readonly Popup _popup;
    private readonly StackPanel _panel;
    private ChanceSettings _settings = new();
    private string _mode = "dice";
    private int[] _lastDice = { 6 };
    private string? _lastResult;
    private bool _busy;

    public ChanceWidget()
    {
        Background = Brushes.Transparent;
        _dockDice = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _diceLayout = new StackPanel { Name = "Layout_dice", VerticalAlignment = VerticalAlignment.Center, Children = { _dockDice } };
        _textValue = WidgetUi.Text("TitleText", "🎲", 14);
        _textValue.MaxWidth = 130;
        _textValue.TextTrimming = TextTrimming.CharacterEllipsis;
        _textCaption = WidgetUi.Text("CaptionText", L.T("Chance"));
        _textLayout = new StackPanel { Name = "Layout_text", VerticalAlignment = VerticalAlignment.Center, Children = { _textCaption, _textValue } };

        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Standard, L.T("Dice and wheel"), null);
        Content = new Grid { Background = Brushes.Transparent, Children = { _diceLayout, _textLayout, _popup } };
        Cursor = System.Windows.Input.Cursors.Hand;
        MouseLeftButtonUp += (_, e) =>
        {
            if (DockDragHelper.JustDragged) return;
            e.Handled = true;
            BuildPanel();
            OpenPopup(_popup);
        };
    }

    protected override void OnAttached()
    {
        if (!IsPreview) _settings = GetSettings<ChanceSettings>();
        _lastDice = IsPreview ? new[] { 5, 3 } : Enumerable.Repeat(6, _settings.Dice).ToArray();
        Render();
    }

    protected override void OnVariantChanged()
    {
        ShowLayout(_diceLayout, _textLayout);
        Render();
    }

    private void Render()
    {
        _dockDice.Children.Clear();
        foreach (int value in _lastDice)
            _dockDice.Children.Add(new DieFace { Width = 26, Height = 26, Value = value, Margin = new Thickness(2, 0, 2, 0) });
        _textValue.Text = _lastResult ?? "🎲";
        ToolTip = _lastResult is null ? L.T("Click to roll the dice, flip a coin or spin the wheel.") : L.T("Last: {0}", _lastResult);
        RefreshCompact();
    }

    private void BuildPanel()
    {
        _panel.Children.Clear();
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) };
        var host = new Border();
        host.SetResourceReference(StyleProperty, "SegmentedHost");
        host.Child = tabs;
        foreach (var (id, label) in new[] { ("dice", L.T("Dice")), ("coin", L.T("Coin")), ("wheel", L.T("Wheel")) })
        {
            var tab = new RadioButton { Content = label, GroupName = "ChanceMode" + Item.Id, IsChecked = _mode == id };
            tab.SetResourceReference(StyleProperty, "SegmentedItem");
            tab.Checked += (_, _) =>
            {
                if (_mode == id) return;
                _mode = id;
                BuildPanel();
            };
            tabs.Children.Add(tab);
        }
        _panel.Children.Add(host);
        switch (_mode)
        {
            case "coin": BuildCoin(); break;
            case "wheel": BuildWheel(); break;
            default: BuildDice(); break;
        }
    }

    private void Finish(string result)
    {
        _lastResult = result;
        _busy = false;
        Render();
    }

    // ------------------------------------------------------------------ Dice

    private void BuildDice()
    {
        var dice = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 6) };
        var faces = _lastDice.Select(v => new DieFace { Width = 58, Height = 58, Value = v, Margin = new Thickness(8), RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform() }).ToList();
        foreach (var face in faces) dice.Children.Add(face);
        _panel.Children.Add(dice);
        var total = WidgetUi.Text("TitleText", _lastDice.Length > 1 ? L.T("Total {0}", _lastDice.Sum()) : "", 14);
        total.HorizontalAlignment = HorizontalAlignment.Center;
        _panel.Children.Add(total);

        var count = new ComboBox { ItemsSource = ChanceSettings.DiceChoices, DisplayMemberPath = "Label", SelectedValuePath = "Value", SelectedValue = _settings.Dice, Width = 60, Margin = new Thickness(0, 0, 8, 0) };
        count.SelectionChanged += (_, _) =>
        {
            if (count.SelectedValue is not int n || IsPreview) return;
            _settings.Dice = n;
            _lastDice = Enumerable.Repeat(6, n).ToArray();
            Render();
            BuildPanel();
        };
        var roll = new Button { Content = L.T("Roll"), Padding = new Thickness(18, 5, 18, 5) };
        roll.SetResourceReference(StyleProperty, "AccentButton");
        roll.Click += (_, _) =>
        {
            if (_busy) return;
            var result = Chance.Dice(_random, _settings.Dice);
            void Show()
            {
                _lastDice = result;
                for (int i = 0; i < faces.Count && i < result.Length; i++) faces[i].Value = result[i];
                total.Text = result.Length > 1 ? L.T("Total {0}", result.Sum()) : "";
                Finish(result.Length > 1 ? $"{string.Join(" + ", result)} = {result.Sum()}" : result[0].ToString(CultureInfo.CurrentCulture));
            }
            if (Motion.IsReduced)
            {
                Show();
                return;
            }
            _busy = true;
            int ticks = 0;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(70) };
            timer.Tick += (_, _) =>
            {
                foreach (var face in faces)
                {
                    face.Value = _random.Next(1, 7);
                    ((RotateTransform)face.RenderTransform).Angle = _random.Next(-25, 26);
                }
                if (++ticks < 10) return;
                timer.Stop();
                foreach (var face in faces) ((RotateTransform)face.RenderTransform).BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(180)));
                Show();
            };
            timer.Start();
        };
        _panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0), Children = { count, roll } });
    }

    // ------------------------------------------------------------------ Coin

    private void BuildCoin()
    {
        var coin = new Border
        {
            Width = 86,
            Height = 86,
            CornerRadius = new CornerRadius(43),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 8),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(),
            BorderThickness = new Thickness(3),
        };
        coin.SetResourceReference(Border.BackgroundProperty, "AccentYellowBrush");
        coin.SetResourceReference(Border.BorderBrushProperty, "AccentOrangeBrush");
        var face = new TextBlock { FontSize = 15, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.Black, Text = "?" };
        coin.Child = face;
        _panel.Children.Add(coin);
        var flip = new Button { Content = L.T("Flip"), Padding = new Thickness(18, 5, 18, 5), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        flip.SetResourceReference(StyleProperty, "AccentButton");
        flip.Click += (_, _) =>
        {
            if (_busy) return;
            string result = _random.Next(2) == 0 ? L.T("Heads") : L.T("Tails");
            if (Motion.IsReduced)
            {
                face.Text = result;
                Finish(result);
                return;
            }
            _busy = true;
            var scale = (ScaleTransform)coin.RenderTransform;
            var animation = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(900) };
            for (int i = 0; i <= 6; i++)
                animation.KeyFrames.Add(new EasingDoubleKeyFrame(i % 2 == 0 ? 1 : 0.05, KeyTime.FromPercent(i / 6.0)));
            animation.Completed += (_, _) =>
            {
                face.Text = result;
                Finish(result);
            };
            face.Text = "";
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
        };
        _panel.Children.Add(flip);
    }

    // ------------------------------------------------------------------ Wheel

    private void BuildWheel()
    {
        var options = Chance.Options(_settings.Options);
        if (options.Count < 2) options = new() { L.T("Yes"), L.T("No") };
        const double size = 190;
        var canvas = new Canvas { Width = size, Height = size, RenderTransformOrigin = new Point(0.5, 0.5) };
        var rotate = new RotateTransform();
        canvas.RenderTransform = rotate;
        double slice = 360.0 / options.Count, r = size / 2;
        Point On(double degrees) => new(r + r * Math.Sin(degrees * Math.PI / 180), r - r * Math.Cos(degrees * Math.PI / 180));
        for (int i = 0; i < options.Count; i++)
        {
            var figure = new PathFigure { StartPoint = new Point(r, r), IsClosed = true };
            figure.Segments.Add(new LineSegment(On(i * slice), true));
            figure.Segments.Add(new ArcSegment(On((i + 1) * slice), new Size(r, r), 0, slice > 180, SweepDirection.Clockwise, true));
            var path = new Path { Data = new PathGeometry(new[] { figure }), StrokeThickness = 1 };
            path.SetResourceReference(Shape.FillProperty, WheelColors[i % WheelColors.Length]);
            path.SetResourceReference(Shape.StrokeProperty, "DockSolidBrush");
            canvas.Children.Add(path);
            var label = new TextBlock
            {
                Text = options[i].Length > 12 ? options[i][..11] + "…" : options[i],
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                Width = r - 18,
                TextAlignment = TextAlignment.Right,
            };
            double middle = i * slice + slice / 2;
            label.RenderTransform = new RotateTransform(middle - 90, 0, 7);
            Canvas.SetLeft(label, r);
            Canvas.SetTop(label, r - 7);
            canvas.Children.Add(label);
        }
        var pointer = new Path { Data = Geometry.Parse("M0,0 L14,0 L7,14 Z"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -4, 0, 0) };
        pointer.SetResourceReference(Shape.FillProperty, "TextPrimaryBrush");
        var hub = new Ellipse { Width = 18, Height = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        hub.SetResourceReference(Shape.FillProperty, "DockSolidBrush");
        _panel.Children.Add(new Grid { Width = size, Height = size + 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 4), Children = { new Grid { Margin = new Thickness(0, 8, 0, 0), Children = { canvas, hub } }, pointer } });

        var result = WidgetUi.Text("TitleText", _lastResult is not null && options.Contains(_lastResult) ? _lastResult : "", 15);
        result.HorizontalAlignment = HorizontalAlignment.Center;
        _panel.Children.Add(result);
        var spin = new Button { Content = L.T("Spin"), Padding = new Thickness(18, 5, 18, 5), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        spin.SetResourceReference(StyleProperty, "AccentButton");
        spin.Click += (_, _) =>
        {
            if (_busy) return;
            int index = _random.Next(options.Count);
            double angle = Chance.WheelAngle(index, options.Count, 5, _random.NextDouble() - 0.5);
            if (Motion.IsReduced)
            {
                rotate.Angle = angle % 360;
                result.Text = options[index];
                Finish(options[index]);
                return;
            }
            _busy = true;
            result.Text = "";
            var animation = new DoubleAnimation(rotate.Angle % 360, angle, TimeSpan.FromSeconds(3.2)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            animation.Completed += (_, _) =>
            {
                result.Text = options[index];
                Finish(options[index]);
            };
            rotate.BeginAnimation(RotateTransform.AngleProperty, animation);
        };
        _panel.Children.Add(spin);

        var box = new TextBox { Text = _settings.Options, AcceptsReturn = true, Height = 64, Margin = new Thickness(4, 12, 4, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsEnabled = !IsPreview };
        box.LostFocus += (_, _) =>
        {
            if (box.Text == _settings.Options) return;
            _settings.Options = box.Text;
            BuildPanel();
        };
        _panel.Children.Add(WidgetUi.Note(L.T("Options, one per line (up to 12):")));
        _panel.Children.Add(box);
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        if (_lastResult is null)
        {
            tile.ShowGlyph(Descriptor.Icon, "TextPrimaryBrush");
            tile.Text = null;
            return;
        }
        tile.SetVisual(new DieFace { Width = 22, Height = 22, Value = _lastDice.FirstOrDefault(6) });
        tile.Text = _lastResult.Length > 8 ? _lastResult[..7] + "…" : _lastResult;
    }
}
