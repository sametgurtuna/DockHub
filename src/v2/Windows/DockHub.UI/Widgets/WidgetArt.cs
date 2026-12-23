using System.Globalization;
using DockHub.Core.Design;
using DockHub.UI.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace DockHub.UI.Widgets;

/// <summary>1.x's drawn pieces of a widget: the analog clock and the colored weather pictures, as vector shapes.</summary>
internal static class WidgetArt
{
    // ---------------------------------------------------------------- Clock

    private sealed record Hands(Line Hour, Line Minute, Line Second, double Size, Ellipse Face, IReadOnlyList<Line> Ticks)
    {
        public bool? Day { get; set; }
    }

    /// <summary>1.x's dial: white by day, dark by night, with an orange center.</summary>
    public static Canvas Clock(string time, double size, Palette palette)
    {
        double r = size / 2;
        var accent = Brushes.Of(palette.Tone("orange"));
        var canvas = new Canvas { Width = size, Height = size };
        var face = new Ellipse { Width = size, Height = size, Stroke = Brushes.Of(0x4D808088), StrokeThickness = 1 };
        canvas.Children.Add(face);
        var ticks = new List<Line>();
        for (int i = 0; i < 12; i++)
        {
            var from = Polar(r, i % 3 == 0 ? r * 0.72 : r * 0.8, i * 30);
            var to = Polar(r, r * 0.9, i * 30);
            ticks.Add(Stroke(from, to, accent, Math.Max(1, size / 36), round: false));
            canvas.Children.Add(ticks[i]);
        }
        var center = new Point(r, r);
        var hands = new Hands(Stroke(center, center, accent, size / 14), Stroke(center, center, accent, size / 20), Stroke(center, center, accent, Math.Max(1, size / 40)), size, face, ticks);
        canvas.Children.Add(hands.Hour);
        canvas.Children.Add(hands.Minute);
        canvas.Children.Add(hands.Second);
        double dot = size / 11;
        Add(canvas, new Ellipse { Width = dot, Height = dot, Fill = accent }, r - dot / 2, r - dot / 2);
        canvas.Tag = hands;
        SetClock(canvas, time);
        return canvas;
    }

    public static void SetClock(Canvas canvas, string time)
    {
        if (canvas.Tag is not Hands hands
            || !TimeOnly.TryParseExact(time, ["HH:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) return;
        bool day = t.Hour is >= 6 and < 18;
        if (hands.Day != day)
        {
            hands.Day = day;
            hands.Face.Fill = Brushes.Of(day ? 0xFFF5F5F7 : 0xFF2C2C30);
            hands.Hour.Stroke = hands.Minute.Stroke = Brushes.Of(day ? 0xFF1C1C1E : 0xFFF2F2F7);
            foreach (var tick in hands.Ticks) tick.Stroke = Brushes.Of(day ? 0x801C1C1E : 0x80F2F2F7);
        }
        double r = hands.Size / 2, minutes = t.Minute + t.Second / 60.0, hours = t.Hour % 12 + minutes / 60;
        Point(hands.Hour, Polar(r, 0, 0), Polar(r, r * 0.48, hours * 30));
        Point(hands.Minute, Polar(r, 0, 0), Polar(r, r * 0.72, minutes * 6));
        hands.Second.Visibility = time.Length > 5 ? Visibility.Visible : Visibility.Collapsed;
        Point(hands.Second, Polar(r, -r * 0.15, t.Second * 6), Polar(r, r * 0.8, t.Second * 6));

        static void Point(Line line, Point from, Point to) => (line.X1, line.Y1, line.X2, line.Y2) = (from.X, from.Y, to.X, to.Y);
    }

    private static Point Polar(double center, double radius, double degrees)
    {
        double a = (degrees - 90) * Math.PI / 180;
        return new Point(center + radius * Math.Cos(a), center + radius * Math.Sin(a));
    }

    // ---------------------------------------------------------------- Weather

    public static Canvas Weather(int code, bool day, double size, Palette palette)
    {
        var canvas = new Canvas { Width = size, Height = size };
        SetWeather(canvas, code, day, palette);
        return canvas;
    }

    public static void SetWeather(Canvas canvas, int code, bool day, Palette palette)
    {
        if (canvas.Tag is (int c, bool d) && c == code && d == day) return;
        canvas.Tag = (code, day);
        canvas.Children.Clear();
        double s = canvas.Width;
        var cloud = Brushes.Of((palette.Text & 0xFF) > 0x80 ? 0xFFD9DCE3 : 0xFFA9B2BF);
        switch (code)
        {
            case 0 or 1:
                if (day) Sun(canvas, s, 0.5, 0.5, 0.22);
                else Moon(canvas, s, 0.5, 0.5, 0.32);
                break;
            case 2:
                if (day) Sun(canvas, s, 0.36, 0.36, 0.14);
                else Moon(canvas, s, 0.38, 0.36, 0.2);
                Cloud(canvas, s, 0.08, 0.1, cloud);
                break;
            case 45 or 48:
                Cloud(canvas, s, 0, -0.1, cloud);
                for (int i = 0; i < 2; i++)
                    canvas.Children.Add(Stroke(At(s, 0.18 + i * 0.06, 0.78 + i * 0.1), At(s, 0.82 - i * 0.06, 0.78 + i * 0.1), cloud, s * 0.06));
                break;
            case >= 51 and <= 57:
                Rain(canvas, s, cloud, 0.08);
                break;
            case >= 61 and <= 67 or >= 80 and <= 82:
                Rain(canvas, s, cloud, 0.16);
                break;
            case >= 71 and <= 77 or 85 or 86:
                Cloud(canvas, s, 0, -0.12, cloud);
                foreach (var (x, y) in new[] { (0.34, 0.78), (0.52, 0.86), (0.7, 0.78) })
                    Add(canvas, new Ellipse { Width = s * 0.09, Height = s * 0.09, Fill = Brushes.Of(0xFFB8E2FF) }, s * (x - 0.045), s * (y - 0.045));
                break;
            case >= 95:
                Cloud(canvas, s, 0, -0.12, cloud);
                var bolt = new Polygon { Fill = Brushes.Of(0xFFFFD60A) };
                foreach (var (x, y) in new[] { (0.54, 0.6), (0.4, 0.8), (0.5, 0.8), (0.44, 0.96), (0.62, 0.72), (0.52, 0.72), (0.58, 0.6) })
                    bolt.Points.Add(At(s, x, y));
                canvas.Children.Add(bolt);
                break;
            default:
                Cloud(canvas, s, 0, 0, cloud);
                break;
        }
    }

    private static void Rain(Canvas canvas, double s, Brush cloud, double length)
    {
        Cloud(canvas, s, 0, -0.12, cloud);
        foreach (double x in new[] { 0.34, 0.52, 0.7 })
            canvas.Children.Add(Stroke(At(s, x, 0.74), At(s, x - length * 0.35, 0.74 + length), Brushes.Of(0xFF4FA8FF), s * 0.06));
    }

    private static void Sun(Canvas canvas, double s, double cx, double cy, double r)
    {
        var gold = Brushes.Of(0xFFFFC52E);
        for (int i = 0; i < 8; i++)
        {
            double a = i * Math.PI / 4, x = Math.Cos(a) * r, y = Math.Sin(a) * r;
            canvas.Children.Add(Stroke(At(s, cx + x * 1.5, cy + y * 1.5), At(s, cx + x * 2.05, cy + y * 2.05), gold, s * r * 0.32));
        }
        Add(canvas, new Ellipse { Width = 2 * s * r, Height = 2 * s * r, Fill = gold }, s * (cx - r), s * (cy - r));
    }

    /// <summary>A crescent: a circle with a smaller one (0.85 of it, up and to the right) taken out.</summary>
    private static void Moon(Canvas canvas, double s, double cx, double cy, double r)
    {
        var figure = new PathFigure { StartPoint = At(s, cx - 0.0535 * r, cy - 0.9986 * r), IsClosed = true, IsFilled = true };
        figure.Segments.Add(new ArcSegment { Point = At(s, cx + 0.9335 * r, cy + 0.3586 * r), Size = new Size(s * r, s * r), IsLargeArc = true, SweepDirection = SweepDirection.Counterclockwise });
        figure.Segments.Add(new ArcSegment { Point = figure.StartPoint, Size = new Size(s * r * 0.85, s * r * 0.85), SweepDirection = SweepDirection.Clockwise });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = geometry, Fill = Brushes.Of(0xFFF5E6A8) });
    }

    private static void Cloud(Canvas canvas, double s, double dx, double dy, Brush fill)
    {
        Add(canvas, new Rectangle { Width = s * 0.72, Height = s * 0.26, RadiusX = s * 0.13, RadiusY = s * 0.13, Fill = fill }, s * (0.14 + dx), s * (0.52 + dy));
        Add(canvas, new Ellipse { Width = s * 0.32, Height = s * 0.32, Fill = fill }, s * (0.2 + dx), s * (0.36 + dy));
        Add(canvas, new Ellipse { Width = s * 0.42, Height = s * 0.42, Fill = fill }, s * (0.37 + dx), s * (0.25 + dy));
    }

    // ---------------------------------------------------------------- Pieces

    private static Point At(double s, double x, double y) => new(s * x, s * y);

    private static void Add(Canvas canvas, UIElement element, double x, double y)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        canvas.Children.Add(element);
    }

    private static Line Stroke(Point from, Point to, Brush brush, double thickness, bool round = true)
    {
        var cap = round ? PenLineCap.Round : PenLineCap.Flat;
        return new Line { X1 = from.X, Y1 = from.Y, X2 = to.X, Y2 = to.Y, Stroke = brush, StrokeThickness = thickness, StrokeStartLineCap = cap, StrokeEndLineCap = cap };
    }
}
