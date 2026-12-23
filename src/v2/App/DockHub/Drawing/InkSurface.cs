using DockHub.Core.Design;
using DockHub.Core.Drawing;
using DockHub.UI.Design;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace DockHub.Drawing;

/// <summary>What the pen is now; every surface of one drawing session shares it.</summary>
internal sealed class Pen
{
    public string Color { get; set; } = Sketch.Colors[6];
    public int SizeIndex { get; set; } = 1;
    public bool Marker { get; set; }
    public bool Erasing { get; set; }

    /// <summary>The highlighter is three times as wide, as in 1.x.</summary>
    public double Width => Sketch.Sizes[SizeIndex] * (Marker ? 3 : 1);
}

/// <summary>A surface to draw on with the pointer, a finger or a pen. It shows a <see cref="Sketch"/> and adds to it.</summary>
internal sealed class InkSurface : Canvas
{
    private const double EraserRadius = 7;

    private readonly Sketch _sketch;
    private readonly Pen _pen;
    private readonly List<double> _points = [];
    private Polyline? _line;
    private uint? _pointer;
    private bool _erased;
    private Windows.Foundation.Point _last;

    public InkSurface(Sketch sketch, Pen pen)
    {
        _sketch = sketch;
        _pen = pen;
        // Nearly clear, so the whole surface takes the pointer, over a see-through window too.
        Background = Brushes.Of(0x01000000);
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Cross);
        sketch.Changed += Show;
        PointerPressed += (_, e) =>
        {
            var at = e.GetCurrentPoint(this);
            if (_pointer is not null || (at.PointerDeviceType == PointerDeviceType.Mouse && !at.Properties.IsLeftButtonPressed)) return;
            if (!CapturePointer(e.Pointer)) return;
            _pointer = e.Pointer.PointerId;
            _erased = false;
            _last = at.Position;
            e.Handled = true;
            if (_pen.Erasing || at.Properties.IsEraser) Erase(at.Position);
            else Begin(at.Position);
        };
        PointerMoved += (_, e) =>
        {
            if (_pointer != e.Pointer.PointerId || !Pointing.MousePlace.Follows(e, this, _last)) return;
            // Every point since the last event, oldest first: a fast line stays round.
            var now = e.GetCurrentPoint(this).Position;
            var from = _last;
            foreach (var at in e.GetIntermediatePoints(this).OrderBy(p => p.Timestamp).Select(p => p.Position).Append(now))
            {
                if (at == _last || !SketchStroke.OnTheWay(at.X, at.Y, from.X, from.Y, now.X, now.Y)) continue;
                _last = at;
                if (_line is null) Erase(at);
                else Continue(at);
            }
            e.Handled = true;
        };
        PointerReleased += (_, e) =>
        {
            if (_pointer == e.Pointer.PointerId) End();
        };
        PointerCaptureLost += (_, e) =>
        {
            if (_pointer == e.Pointer.PointerId) End();
        };
        Show();
    }

    /// <summary>The surface goes: it no longer follows the drawing.</summary>
    public void Close() => _sketch.Changed -= Show;

    private void Begin(Windows.Foundation.Point at)
    {
        _points.Clear();
        _line = Line(_pen.Color, _pen.Width, _pen.Marker);
        Children.Add(_line);
        Continue(at);
    }

    private void Continue(Windows.Foundation.Point at)
    {
        if (_line is null || _points.Count >= Sketch.MaxPoints * 2) return;
        _points.Add(at.X);
        _points.Add(at.Y);
        _line.Points.Add(at);
        // A single tap is a dot: a line needs two points to show.
        if (_points.Count == 2) _line.Points.Add(new Windows.Foundation.Point(at.X + 0.1, at.Y));
    }

    private void Erase(Windows.Foundation.Point at)
    {
        if (_sketch.Erase(at.X, at.Y, EraserRadius, newStep: !_erased)) _erased = true;
    }

    private void End()
    {
        _pointer = null;
        ReleasePointerCaptures();
        if (_line is null) return;
        _line = null;
        _sketch.Add(new SketchStroke(_pen.Color, _pen.Width, _pen.Marker, _points.ToArray()));
    }

    private void Show()
    {
        Children.Clear();
        foreach (var stroke in _sketch.Strokes)
        {
            var line = Line(stroke.Color, stroke.Size, stroke.Marker);
            for (int i = 0; i + 1 < stroke.Points.Count; i += 2) line.Points.Add(new Windows.Foundation.Point(stroke.Points[i], stroke.Points[i + 1]));
            if (stroke.Points.Count == 2) line.Points.Add(new Windows.Foundation.Point(stroke.Points[0] + 0.1, stroke.Points[1]));
            Children.Add(line);
        }
    }

    private static Polyline Line(string color, double width, bool marker) => new()
    {
        Stroke = Brushes.Of((marker ? 0x80000000 : 0xFF000000) | ((Accents.Parse(color) ?? 0) & 0x00FFFFFF)),
        StrokeThickness = width,
        StrokeLineJoin = PenLineJoin.Round,
        StrokeStartLineCap = marker ? PenLineCap.Square : PenLineCap.Round,
        StrokeEndLineCap = marker ? PenLineCap.Square : PenLineCap.Round,
        IsHitTestVisible = false,
    };
}
