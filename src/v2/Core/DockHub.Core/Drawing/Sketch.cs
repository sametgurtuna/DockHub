using System.Globalization;
using System.Text.Json.Nodes;

namespace DockHub.Core.Drawing;

/// <summary>One line of the pen: its color (#RRGGBB), width, whether it is the see-through highlighter, and its points (x, y, x, y…).</summary>
public sealed record SketchStroke(string Color, double Size, bool Marker, IReadOnlyList<double> Points)
{
    /// <summary>Does the eraser at this point, this wide, touch the line?</summary>
    public bool Touches(double x, double y, double radius)
    {
        double reach = radius + Size / 2;
        for (int i = 0; i + 1 < Points.Count; i += 2)
        {
            int next = Math.Min(i + 2, Points.Count - 2);
            if (Distance(x, y, Points[i], Points[i + 1], Points[next], Points[next + 1]) <= reach) return true;
        }
        return false;
    }

    /// <summary>
    /// Can the pen have passed this point on its way? Windows' list of the points between two events at times holds one
    /// from elsewhere, which drew a spike across the sheet.
    /// </summary>
    public static bool OnTheWay(double x, double y, double fromX, double fromY, double toX, double toY)
    {
        double direct = Math.Sqrt(Math.Pow(toX - fromX, 2) + Math.Pow(toY - fromY, 2));
        double through = Math.Sqrt(Math.Pow(x - fromX, 2) + Math.Pow(y - fromY, 2)) + Math.Sqrt(Math.Pow(toX - x, 2) + Math.Pow(toY - y, 2));
        return through <= direct * 1.6 + 16;
    }

    internal static double Distance(double x, double y, double ax, double ay, double bx, double by)
    {
        double dx = bx - ax, dy = by - ay, length = dx * dx + dy * dy;
        double t = length == 0 ? 0 : Math.Clamp(((x - ax) * dx + (y - ay) * dy) / length, 0, 1);
        return Math.Sqrt(Math.Pow(x - ax - t * dx, 2) + Math.Pow(y - ay - t * dy, 2));
    }
}

/// <summary>A drawing of the drawing board: its lines, undo, the little picture on the dock and the file it is kept in.</summary>
public sealed class Sketch
{
    public const int MaxStrokes = 4000, MaxPoints = 20000;
    private const int UndoSteps = 100;

    /// <summary>1.x's pens.</summary>
    public static IReadOnlyList<string> Colors { get; } = new[] { "#1F1F24", "#F2F2F2", "#E5484D", "#F5A524", "#F7D33C", "#3DB86B", "#3B82F6", "#A85CF0" };

    public static IReadOnlyList<double> Sizes { get; } = new[] { 2.5, 5, 10 };

    private readonly List<IReadOnlyList<SketchStroke>> _undo = [];
    private List<SketchStroke> _strokes = [];

    public event Action? Changed;

    public IReadOnlyList<SketchStroke> Strokes => _strokes;

    public bool CanUndo => _undo.Count > 0;

    /// <summary>Steps taken so far, for an undo shared by several sheets: it grows only with a new step.</summary>
    public int Steps { get; private set; }

    public void Add(SketchStroke stroke)
    {
        if (stroke.Points.Count < 2 || _strokes.Count >= MaxStrokes) return;
        Step();
        _strokes.Add(stroke);
        Changed?.Invoke();
    }

    /// <summary>Takes away the lines under the eraser. One drag of the eraser is one undo step: pass true for its first touch only.</summary>
    public bool Erase(double x, double y, double radius, bool newStep)
    {
        var left = _strokes.Where(s => !s.Touches(x, y, radius)).ToList();
        if (left.Count == _strokes.Count) return false;
        if (newStep) Step();
        _strokes = left;
        Changed?.Invoke();
        return true;
    }

    public void Clear()
    {
        if (_strokes.Count == 0) return;
        Step();
        _strokes = [];
        Changed?.Invoke();
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        _strokes = [.. _undo[^1]];
        _undo.RemoveAt(_undo.Count - 1);
        Changed?.Invoke();
    }

    /// <summary>A drawing read from a file; nothing to undo yet.</summary>
    public void Load(IEnumerable<SketchStroke> strokes)
    {
        _strokes = strokes.Take(MaxStrokes).ToList();
        _undo.Clear();
        Changed?.Invoke();
    }

    private void Step()
    {
        Steps++;
        _undo.Add(_strokes.ToArray());
        if (_undo.Count > UndoSteps) _undo.RemoveAt(0);
    }

    // ---------------------------------------------------------------- The file

    public JsonArray ToJson()
    {
        var all = new JsonArray();
        foreach (var s in _strokes)
        {
            var points = new JsonArray();
            foreach (double p in s.Points) points.Add(Math.Round(p, 1));
            all.Add(new JsonObject { ["color"] = s.Color, ["size"] = s.Size, ["marker"] = s.Marker, ["points"] = points });
        }
        return all;
    }

    /// <summary>What can be read of a saved drawing; a broken line is left out.</summary>
    public static IReadOnlyList<SketchStroke> FromJson(JsonNode? node)
    {
        var strokes = new List<SketchStroke>();
        if (node is not JsonArray all) return strokes;
        foreach (var entry in all.OfType<JsonObject>())
        {
            if (entry["points"] is not JsonArray list || list.Count < 2 || list.Count > MaxPoints * 2) continue;
            var points = list.Select(p => p is JsonValue v && v.TryGetValue(out double d) && double.IsFinite(d) ? d : double.NaN).ToArray();
            if (points.Any(double.IsNaN)) continue;
            string color = entry["color"] is JsonValue c && c.TryGetValue(out string? text) && IsColor(text) ? text : Colors[0];
            double size = entry["size"] is JsonValue z && z.TryGetValue(out double width) && double.IsFinite(width) ? Math.Clamp(width, 0.5, 60) : Sizes[1];
            bool marker = entry["marker"] is JsonValue m && m.TryGetValue(out bool on) && on;
            strokes.Add(new SketchStroke(color, size, marker, points.Length % 2 == 0 ? points : points[..^1]));
        }
        return strokes;
    }

    private static bool IsColor(string text) =>
        text.Length == 7 && text[0] == '#' && uint.TryParse(text.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _);

    // ---------------------------------------------------------------- The dock's picture

    /// <summary>The drawing in a few pixels, for the dock: rows of "." and a digit per color, with those colors.</summary>
    public (IReadOnlyList<string> Rows, IReadOnlyDictionary<char, string> Palette) Thumbnail(double width, double height, int columns, int rows)
    {
        var cells = new char[rows, columns];
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < columns; c++) cells[r, c] = '.';
        var palette = new Dictionary<char, string>();
        double cell = Math.Max(width / columns, height / rows);
        foreach (var stroke in _strokes)
        {
            char key = palette.FirstOrDefault(p => p.Value == stroke.Color).Key;
            if (key == 0)
            {
                // The view takes eight colors: one more shares the last.
                if (palette.Count >= 8) key = '7';
                else palette[key = (char)('0' + palette.Count)] = stroke.Color;
            }
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < columns; c++)
                    if (stroke.Touches((c + 0.5) * width / columns, (r + 0.5) * height / rows, cell * 0.45)) cells[r, c] = key;
        }
        var lines = Enumerable.Range(0, rows).Select(r => new string(Enumerable.Range(0, columns).Select(c => cells[r, c]).ToArray())).ToArray();
        return (lines, palette);
    }
}
