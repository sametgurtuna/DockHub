using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Design;
using DockHub.Core.Protocol;
using DockHub.UI.Design;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace DockHub.UI.Widgets;

/// <summary>
/// Draws a widget's view tree (DockHub.Core.Protocol.ViewTree) in DockHub's own look. The widget process says what to
/// show; only the dock decides how it looks. When a new tree has the same shape as the drawn one (the usual case: a
/// number or a text changed) the elements are kept and only their data is changed, so an update costs almost nothing.
/// </summary>
public sealed class WidgetView
{
    private readonly Grid _root = new();
    private readonly List<(FrameworkElement Element, string Action)> _buttons = [];
    private string? _shape;
    private JsonObject? _tree;
    private Palette _palette = Palette.Dark;
    private readonly bool _interactive;
    private readonly bool _card;

    /// <summary>The paper the whole view lies on (a sticky note), for the card around it to take its color; null without one.</summary>
    public string? Paper => _tree is not null && Str(_tree, "k") == "paper" ? Str(_tree, "color") : null;

    /// <summary>A button was pressed or Enter typed in a text box (with its text), in an interactive view.</summary>
    public event Action<string, string?>? Pressed;

    /// <summary>
    /// <paramref name="interactive"/>: drawn in a window that takes clicks and keys (a widget's panel), so buttons
    /// light up and press by themselves, and text boxes take typing. The dock's own widgets are not: the dock hit-tests.
    /// </summary>
    /// <param name="card">Drawn on a card (the dock, the desktop): 1.x's text sizes and line heights.</param>
    public WidgetView(bool interactive = false, bool card = false)
    {
        _card = card;
        _interactive = interactive;
        _root.HorizontalAlignment = HorizontalAlignment.Stretch;
        _root.VerticalAlignment = VerticalAlignment.Stretch;
    }

    public FrameworkElement Element => _root;

    /// <summary>Updates done in place, and ones that needed new elements (the measurement reports both).</summary>
    public int Patches { get; private set; }
    public int Rebuilds { get; private set; }

    public void Show(JsonObject tree, Palette palette)
    {
        string shape = ViewTree.Shape(tree);
        bool restyle = !ReferenceEquals(palette, _palette);
        _palette = palette;
        _tree = tree;
        if (shape == _shape && !restyle && _root.Children.Count == 1)
        {
            Patch((FrameworkElement)_root.Children[0], tree);
            Patches++;
            return;
        }
        _shape = shape;
        _buttons.Clear();
        _root.Children.Clear();
        _root.Children.Add(Build(tree, horizontalParent: true));
        Rebuilds++;
    }

    /// <summary>Draws the last tree again with other colors (the theme changed).</summary>
    public void Restyle(Palette palette)
    {
        if (_tree is not null && !ReferenceEquals(palette, _palette)) Show(_tree, palette);
    }

    /// <summary>How wide the drawn view wants to be, whatever room it has now.</summary>
    public double NaturalWidth
    {
        get
        {
            if (_root.Children.Count == 0) return 0;
            var content = (FrameworkElement)_root.Children[0];
            content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double width = content.DesiredSize.Width;
            content.InvalidateMeasure();
            return width;
        }
    }

    /// <summary>The action of the button under a point (in <see cref="Element"/>'s coordinates), innermost first.</summary>
    public string? ActionAt(Point point)
    {
        for (int i = _buttons.Count - 1; i >= 0; i--)
        {
            var (element, action) = _buttons[i];
            if (element.ActualWidth <= 0) continue;
            var bounds = element.TransformToVisual(_root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            if (bounds.Contains(point)) return action;
        }
        return null;
    }

    /// <summary>The only button's action, or null: what a tap anywhere on the widget presses.</summary>
    public string? SoleAction => _buttons.Count == 1 ? _buttons[0].Action : null;

    // ---------------------------------------------------------------- Building

    private FrameworkElement Build(JsonObject node, bool horizontalParent)
    {
        switch (Str(node, "k"))
        {
            case "stack":
            {
                bool horizontal = Str(node, "o") == "h";
                var panel = new StackPanel
                {
                    Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical,
                    Spacing = Num(node, "gap"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                string align = Str(node, "align");
                if (node["children"] is JsonArray children)
                {
                    foreach (var child in children.OfType<JsonObject>())
                    {
                        var element = Build(child, horizontal);
                        if (horizontal) element.VerticalAlignment = align switch { "start" => VerticalAlignment.Top, "end" => VerticalAlignment.Bottom, _ => VerticalAlignment.Center };
                        else if (Str(child, "k") != "bar") element.HorizontalAlignment = align switch { "start" => HorizontalAlignment.Left, "end" => HorizontalAlignment.Right, _ => HorizontalAlignment.Center };
                        panel.Children.Add(element);
                    }
                }
                return panel;
            }
            case "text":
            {
                string style = Str(node, "style");
                double wide = node["width"] is null ? double.NaN : Num(node, "width");
                if (_card)
                {
                    var (size, line) = CardType.Of(style);
                    return new TextBlock
                    {
                        Text = Str(node, "text"),
                        Width = wide,
                        FontSize = size,
                        LineHeight = line,
                        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                        FontWeight = CardType.Strong(style) ? FontWeights.SemiBold : FontWeights.Normal,
                        Foreground = Brushes.Of(_palette.Tone(Str(node, "tone"))),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        TextWrapping = TextWrapping.NoWrap,
                        MaxLines = 1,
                        HorizontalAlignment = HorizontalAlignment.Center,
                    };
                }
                return new TextBlock
                {
                    Text = Str(node, "text"),
                    Width = wide,
                    FontSize = TypeRamp.Size(style),
                    FontWeight = TypeRamp.Strong(style) ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = Brushes.Of(_palette.Tone(Str(node, "tone"))),
                    TextLineBounds = TextLineBounds.Tight,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = TextWrapping.NoWrap,
                    MaxLines = 1,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
            }
            case "bar":
            {
                var grid = new Grid
                {
                    Height = 4,
                    MinWidth = 40,
                    CornerRadius = new CornerRadius(2),
                    Background = Brushes.Of(TrackOf(Str(node, "tone"))),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                if (horizontalParent) grid.Width = 48;
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                grid.Children.Add(new Border { Background = Brushes.Of(_palette.Tone(Str(node, "tone"))), CornerRadius = new CornerRadius(2) });
                SetBar(grid, Num(node, "value"));
                return grid;
            }
            case "ring":
            {
                double size = Num(node, "size");
                var grid = new Grid { Width = size, Height = size };
                double thickness = Math.Max(2, Math.Round(size / 9));
                grid.Children.Add(new Ellipse { Stroke = Brushes.Of(TrackOf(Str(node, "tone"))), StrokeThickness = thickness });
                var arc = new Ellipse
                {
                    Stroke = Brushes.Of(_palette.Tone(Str(node, "tone"))),
                    StrokeThickness = thickness,
                    StrokeDashCap = PenLineCap.Round,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = new RotateTransform { Angle = -90 },
                };
                grid.Children.Add(arc);
                SetRing(arc, size, thickness, Num(node, "value"));
                if (node["child"] is JsonObject child)
                {
                    var inner = Build(child, horizontalParent: false);
                    inner.HorizontalAlignment = HorizontalAlignment.Center;
                    inner.VerticalAlignment = VerticalAlignment.Center;
                    // The number inside a small ring on a card: 1.x's smaller, bolder figures.
                    if (_card && inner is TextBlock number && size <= 40)
                    {
                        number.FontSize = 8.5;
                        number.LineHeight = 11;
                        number.FontWeight = FontWeights.SemiBold;
                    }
                    grid.Children.Add(inner);
                }
                return grid;
            }
            case "spark":
            {
                var line = new Polyline
                {
                    Stroke = Brushes.Of(_palette.Tone(Str(node, "tone"))),
                    StrokeThickness = 1.5,
                    StrokeLineJoin = PenLineJoin.Round,
                    Width = SparkWidth,
                    Height = SparkHeight,
                };
                SetSpark(line, node["values"] as JsonArray);
                return line;
            }
            case "glyph":
                return new FontIcon
                {
                    Glyph = Glyph(node),
                    FontFamily = GlyphFont,
                    FontSize = Num(node, "size"),
                    Foreground = Brushes.Of(_palette.Tone(Str(node, "tone"))),
                };
            case "clock":
                return WidgetArt.Clock(Str(node, "time"), Num(node, "size"), _palette);
            case "weather":
                return WidgetArt.Weather((int)Num(node, "code"), IsDay(node), Num(node, "size"), _palette);
            case "tile":
            {
                double size = Num(node, "size");
                return new Border
                {
                    Width = size,
                    Height = size,
                    CornerRadius = new CornerRadius(Radius.Small),
                    Background = Brushes.Of(_palette.Fill),
                    Child = new FontIcon { Glyph = Glyph(node), FontFamily = GlyphFont, FontSize = Math.Round(size * 0.42), Foreground = Brushes.Of(_palette.Tone(Str(node, "tone"))) },
                };
            }
            case "paper":
            {
                var before = _palette;
                uint paper = _palette.Paper(Str(node, "color"));
                _palette = _palette.OnPaper;
                var inner = node["child"] is JsonObject sheet ? Build(sheet, horizontalParent) : new Grid();
                _palette = before;
                // At the root of a card the card itself is the paper.
                bool whole = _card && ReferenceEquals(node, _tree);
                return new Border
                {
                    Child = inner,
                    Background = whole ? null : Brushes.Of(paper),
                    CornerRadius = new CornerRadius(whole ? 0 : Cards.Corner),
                    Padding = whole ? new Thickness(0) : new Thickness(12, 10, 12, 10),
                };
            }
            case "spacer":
            {
                double size = Num(node, "size");
                return new Border { Width = size, Height = size };
            }
            case "pixels":
            {
                var canvas = new Canvas();
                DrawPixels(canvas, node);
                return canvas;
            }
            case "button":
            {
                var content = node["child"] is JsonObject child ? Build(child, horizontalParent) : new Grid();
                var host = new Border { Background = Brushes.Of(0x00000000), Child = content };
                string action = Str(node, "action");
                _buttons.Add((host, action));
                if (_interactive)
                {
                    host.Padding = new Thickness(6, 4, 6, 4);
                    host.CornerRadius = new CornerRadius(Radius.Small);
                    var kit = new Kit(_palette);
                    kit.Hover(host, () => Pressed?.Invoke(action, null));
                }
                return host;
            }
            case "input":
            {
                string action = Str(node, "action");
                var box = new TextBox
                {
                    Text = Str(node, "text"),
                    PlaceholderText = Str(node, "hint"),
                    MinWidth = 180,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    IsEnabled = _interactive,
                };
                box.KeyDown += (_, e) =>
                {
                    if (e.Key != Windows.System.VirtualKey.Enter) return;
                    e.Handled = true;
                    string text = box.Text;
                    box.Text = "";
                    Pressed?.Invoke(action, text);
                };
                return box;
            }
            case "wrap":
                return new TextBlock
                {
                    Text = Str(node, "text"),
                    FontSize = TypeRamp.Size("body"),
                    Foreground = Brushes.Of(_palette.Tone(Str(node, "tone"))),
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 300,
                    HorizontalAlignment = HorizontalAlignment.Left,
                };
            default:
                return new Grid();
        }
    }

    // ---------------------------------------------------------------- Patching (same shape, new data)

    private void Patch(FrameworkElement element, JsonObject node)
    {
        switch (Str(node, "k"))
        {
            case "stack":
            {
                var panel = (StackPanel)element;
                panel.Spacing = Num(node, "gap");
                if (node["children"] is JsonArray children)
                {
                    var list = children.OfType<JsonObject>().ToList();
                    for (int i = 0; i < list.Count && i < panel.Children.Count; i++) Patch((FrameworkElement)panel.Children[i], list[i]);
                }
                break;
            }
            case "text":
            {
                var text = (TextBlock)element;
                string value = Str(node, "text");
                if (text.Text != value) text.Text = value;
                break;
            }
            case "bar":
                SetBar((Grid)element, Num(node, "value"));
                break;
            case "ring":
            {
                var grid = (Grid)element;
                var arc = (Ellipse)grid.Children[1];
                SetRing(arc, grid.Width, arc.StrokeThickness, Num(node, "value"));
                if (node["child"] is JsonObject child && grid.Children.Count > 2) Patch((FrameworkElement)grid.Children[2], child);
                break;
            }
            case "spark":
                SetSpark((Polyline)element, node["values"] as JsonArray);
                break;
            case "glyph":
            {
                var icon = (FontIcon)element;
                string glyph = Glyph(node);
                if (icon.Glyph != glyph) icon.Glyph = glyph;
                break;
            }
            case "tile":
                if (element is Border { Child: FontIcon tile }) tile.Glyph = Glyph(node);
                break;
            case "clock":
                WidgetArt.SetClock((Canvas)element, Str(node, "time"));
                break;
            case "weather":
                WidgetArt.SetWeather((Canvas)element, (int)Num(node, "code"), IsDay(node), _palette);
                break;
            case "button" or "paper":
                if (node["child"] is JsonObject content && element is Border { Child: FrameworkElement inner }) Patch(inner, content);
                break;
            case "wrap":
            {
                var text = (TextBlock)element;
                string value = Str(node, "text");
                if (text.Text != value) text.Text = value;
                break;
            }
            case "pixels":
                DrawPixels((Canvas)element, node);
                break;
            case "input":
                // What the user is typing stays; the widget's text only fills an empty box.
                if (element is TextBox box && box.FocusState == FocusState.Unfocused && box.Text.Length == 0) box.Text = Str(node, "text");
                break;
        }
    }

    // ---------------------------------------------------------------- Pieces

    /// <summary>The unfilled part of a ring or bar: a faint shade of its own color, as in 1.x.</summary>
    private uint TrackOf(string tone) => tone is "default" or "dim" or "" ? _palette.Track : (_palette.Tone(tone) & 0x00FFFFFF) | 0x40000000;

    private static bool IsDay(JsonObject node) => node["day"] is not JsonValue v || !v.TryGetValue(out bool day) || day;

    /// <summary>A pixel picture: one rectangle for each run of the same color in a row.</summary>
    private static void DrawPixels(Canvas canvas, JsonObject node)
    {
        double scale = Num(node, "scale");
        var rows = (node["rows"] as JsonArray)?.Select(r => r?.GetValue<string>() ?? "").ToArray() ?? [];
        var colors = new Dictionary<char, SolidColorBrush>();
        if (node["palette"] is JsonObject palette)
            foreach (var (key, value) in palette)
                if (value?.GetValue<string>() is { Length: 7 } hex && uint.TryParse(hex[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
                    colors[key[0]] = Brushes.Of(0xFF000000 | rgb);
        canvas.Children.Clear();
        canvas.Width = (rows.Length > 0 ? rows[0].Length : 0) * scale;
        canvas.Height = rows.Length * scale;
        for (int y = 0; y < rows.Length; y++)
        {
            string row = rows[y];
            for (int x = 0; x < row.Length;)
            {
                char c = row[x];
                int end = x + 1;
                while (end < row.Length && row[end] == c) end++;
                if (c != '.' && colors.TryGetValue(c, out var brush))
                {
                    var dot = new Rectangle { Width = (end - x) * scale, Height = scale, Fill = brush };
                    Canvas.SetLeft(dot, x * scale);
                    Canvas.SetTop(dot, y * scale);
                    canvas.Children.Add(dot);
                }
                x = end;
            }
        }
    }

    private const double SparkWidth = 56, SparkHeight = 18;
    private static readonly FontFamily GlyphFont = DockHub.UI.Design.Kit.IconFont;

    private static void SetBar(Grid grid, double value)
    {
        value = Math.Clamp(value, 0, 1);
        grid.ColumnDefinitions[0].Width = new GridLength(Math.Max(value, 0.0001), GridUnitType.Star);
        grid.ColumnDefinitions[1].Width = new GridLength(Math.Max(1 - value, 0.0001), GridUnitType.Star);
    }

    /// <summary>A ring's progress: a dash as long as the value's share of the circumference (in stroke widths).</summary>
    private static void SetRing(Ellipse arc, double size, double thickness, double value)
    {
        double circumference = Math.PI * (size - thickness) / thickness;
        value = Math.Clamp(value, 0, 1);
        // Round ends reach half the thickness beyond the dash on both sides.
        double dash = value >= 0.999 ? circumference : value * circumference - 1;
        arc.Opacity = value < 0.005 ? 0 : 1;
        arc.StrokeDashArray = new DoubleCollection { Math.Max(dash, 0.001), circumference + 1 };
    }

    private static void SetSpark(Polyline line, JsonArray? values)
    {
        var points = new PointCollection();
        var list = values?.Select(v => v is JsonValue j && j.TryGetValue(out double d) ? d : 0).ToList() ?? [];
        if (list.Count == 1) list.Add(list[0]);
        for (int i = 0; i < list.Count; i++)
        {
            double x = list.Count == 1 ? 0 : i * SparkWidth / (list.Count - 1);
            double y = 1 + (1 - Math.Clamp(list[i], 0, 1)) * (SparkHeight - 2);
            points.Add(new Point(x, y));
        }
        line.Points = points;
    }

    private static string Glyph(JsonObject node)
        => char.ConvertFromUtf32(int.TryParse(Str(node, "code"), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int c) ? c : 0xE10F);

    private static string Str(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue(out string? s) ? s ?? "" : "";

    private static double Num(JsonObject o, string key)
    {
        if (o[key] is not JsonValue v) return 0;
        if (v.TryGetValue(out double d)) return d;
        if (v.TryGetValue(out int i)) return i;
        if (v.TryGetValue(out long l)) return l;
        return 0;
    }
}
