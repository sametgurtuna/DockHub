using DockHub.Core.Design;
using DockHub.Core.Drawing;
using DockHub.UI.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace DockHub.Drawing;

/// <summary>The pens above a drawing: colors, width, highlighter, eraser, undo and clear, then what the place adds.</summary>
internal sealed class DrawTools
{
    private const string SizeGlyph = "\uE91F", MarkerGlyph = "\uE7E6", EraserGlyph = "\uE75C", UndoGlyph = "\uE7A7";

    private readonly Kit _kit;
    private readonly Pen _pen;
    private readonly List<(string Color, Border Ring)> _swatches = [];
    private readonly Button _size, _marker, _eraser, _undo, _clear;

    public DrawTools(Kit kit, Pen pen, Action undo, Action clear, params Button[] more)
    {
        _kit = kit;
        _pen = pen;
        foreach (string color in Sketch.Colors) Element.Children.Add(Swatch(color));
        _size = kit.IconButton(SizeGlyph, Strings.L("Pen size"), () =>
        {
            pen.SizeIndex = (pen.SizeIndex + 1) % Sketch.Sizes.Count;
            Mark();
        }, 28);
        _marker = kit.IconButton(MarkerGlyph, Strings.L("Highlighter"), () =>
        {
            pen.Marker = pen.Erasing || !pen.Marker;
            pen.Erasing = false;
            Mark();
        }, 28);
        _eraser = kit.IconButton(EraserGlyph, Strings.L("Eraser"), () =>
        {
            pen.Erasing = !pen.Erasing;
            Mark();
        }, 28);
        _undo = kit.IconButton(UndoGlyph, Strings.L("Undo (Ctrl+Z)"), undo, 28);
        _clear = kit.IconButton(Glyphs.Remove, Strings.L("Clear"), clear, 28);
        foreach (var button in new[] { _size, _marker, _eraser, _undo, _clear }.Concat(more)) Element.Children.Add(button);
        _size.Margin = new Thickness(Spacing.XS, 0, 0, 0);
        Mark();
    }

    public StackPanel Element { get; } = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };

    public void Update(bool canUndo, bool hasLines)
    {
        _undo.IsEnabled = canUndo;
        _clear.IsEnabled = hasLines;
    }

    private Button Swatch(string color)
    {
        var dot = new Border
        {
            Width = 14,
            Height = 14,
            CornerRadius = new CornerRadius(7),
            Background = Brushes.Of(0xFF000000 | (Accents.Parse(color) ?? 0)),
            BorderBrush = Brushes.Of(0x60808080),
            BorderThickness = new Thickness(1),
        };
        var ring = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(2), Child = dot };
        var button = new Button
        {
            Content = ring,
            Padding = new Thickness(0),
            Width = 24,
            Height = 28,
            MinWidth = 0,
            Background = Brushes.Of(0),
            BorderThickness = new Thickness(0),
        };
        AutomationProperties.SetName(button, $"{Strings.L("Color")} {color}");
        button.Click += (_, _) =>
        {
            _pen.Color = color;
            _pen.Erasing = false;
            Mark();
        };
        _swatches.Add((color, ring));
        return button;
    }

    private void Mark()
    {
        uint accent = _kit.Palette.Accent, text = _kit.Palette.Text;
        foreach (var (color, ring) in _swatches) ring.BorderBrush = Brushes.Of(!_pen.Erasing && color == _pen.Color ? accent : 0);
        ((FontIcon)_marker.Content).Foreground = Brushes.Of(_pen.Marker && !_pen.Erasing ? accent : text);
        ((FontIcon)_eraser.Content).Foreground = Brushes.Of(_pen.Erasing ? accent : text);
        ((FontIcon)_size.Content).FontSize = 9 + 3 * _pen.SizeIndex;
    }
}
