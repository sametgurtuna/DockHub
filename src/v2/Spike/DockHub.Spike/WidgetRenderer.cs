using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DockHub.Spike;

/// <summary>
/// Draws a widget's view tree (Shared/Protocol.cs) with the dock's own look. The widget process says what to show;
/// only the dock decides how it looks. This is the seed of 2.0's widget model (Faz 5: the designer and the store).
/// </summary>
internal static class WidgetRenderer
{
    public static UIElement Render(JsonNode? node)
    {
        if (node is not JsonObject o) return new Grid();
        switch (Str(o, "k"))
        {
            case "stack":
            {
                var panel = new StackPanel
                {
                    Orientation = Str(o, "o") == "h" ? Orientation.Horizontal : Orientation.Vertical,
                    Spacing = Num(o, "gap"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                if (o["children"] is JsonArray children)
                {
                    foreach (var child in children)
                    {
                        var element = Render(child);
                        if (element is FrameworkElement fe && panel.Orientation == Orientation.Horizontal) fe.VerticalAlignment = VerticalAlignment.Center;
                        panel.Children.Add(element);
                    }
                }
                return panel;
            }
            case "text":
            {
                string style = Str(o, "style");
                return new TextBlock
                {
                    Text = Str(o, "text"),
                    FontSize = style switch { "title" => 17, "caption" => 11, _ => 13 },
                    FontWeight = style == "title" ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = new SolidColorBrush(Str(o, "tone") switch
                    {
                        "dim" => Theme.TextDim,
                        "accent" => Theme.Accent,
                        _ => Theme.Text,
                    }),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextLineBounds = TextLineBounds.Tight,
                };
            }
            case "bar":
            {
                double value = Math.Clamp(Num(o, "value"), 0, 1);
                var grid = new Grid { Height = 4, Width = 52, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Theme.Track) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(value, 0.001), GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - value, 0.001), GridUnitType.Star) });
                grid.Children.Add(new Border { Background = new SolidColorBrush(Theme.Accent), CornerRadius = new CornerRadius(2) });
                return grid;
            }
            case "glyph":
            {
                int code = int.TryParse(Str(o, "code"), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int c) ? c : 0xE10F;
                return new FontIcon
                {
                    Glyph = char.ConvertFromUtf32(code),
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 13,
                    Foreground = new SolidColorBrush(Theme.Text),
                };
            }
            default:
                return new Grid();
        }
    }

    private static string Str(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue(out string? s) ? s ?? "" : "";

    private static double Num(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue(out double d) ? d : 0;
}
