using System.Text.Json.Nodes;
using DockHub.Core.Drawing;
using DockHub.Core.Protocol;

namespace DockHub.Core.Tests;

public class SketchTests
{
    private static SketchStroke Line(double x1, double y1, double x2, double y2, string color = "#E5484D") => new(color, 4, false, new[] { x1, y1, x2, y2 });

    [Fact]
    public void Lines_are_added_erased_and_undone()
    {
        var sketch = new Sketch();
        sketch.Add(Line(0, 0, 100, 0));
        sketch.Add(Line(0, 50, 100, 50));
        Assert.False(sketch.Erase(50, 25, 6, newStep: true));
        Assert.True(sketch.Erase(50, 5, 6, newStep: true));
        Assert.Single(sketch.Strokes);
        sketch.Undo();
        Assert.Equal(2, sketch.Strokes.Count);
        sketch.Clear();
        Assert.Empty(sketch.Strokes);
        sketch.Undo();
        sketch.Undo();
        sketch.Undo();
        Assert.Empty(sketch.Strokes);
        Assert.False(sketch.CanUndo);
    }

    [Fact]
    public void One_drag_of_the_eraser_is_one_step()
    {
        var sketch = new Sketch();
        sketch.Add(Line(0, 0, 100, 0));
        sketch.Add(Line(0, 50, 100, 50));
        sketch.Erase(50, 0, 6, newStep: true);
        sketch.Erase(50, 50, 6, newStep: false);
        Assert.Empty(sketch.Strokes);
        sketch.Undo();
        Assert.Equal(2, sketch.Strokes.Count);
    }

    [Fact]
    public void A_drawing_comes_back_from_its_file()
    {
        var sketch = new Sketch();
        sketch.Add(new SketchStroke("#3B82F6", 15, true, new[] { 1.24, 2, 3, 4 }));
        var back = Sketch.FromJson(JsonNode.Parse(sketch.ToJson().ToJsonString()));
        var stroke = Assert.Single(back);
        Assert.Equal(("#3B82F6", 15.0, true), (stroke.Color, stroke.Size, stroke.Marker));
        Assert.Equal(new[] { 1.2, 2, 3, 4 }, stroke.Points);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[1, \"x\", {\"points\": []}, {\"points\": [1, \"a\"]}]")]
    public void Broken_files_give_no_lines(string json) => Assert.Empty(Sketch.FromJson(JsonNode.Parse(json)));

    [Fact]
    public void The_picture_on_the_dock_is_a_view_the_dock_takes()
    {
        var sketch = new Sketch();
        for (int i = 0; i < 10; i++) sketch.Add(Line(0, i * 25, 396, i * 25, $"#0000{i:X2}"));
        var (rows, palette) = sketch.Thumbnail(396, 250, 24, 15);
        Assert.Equal(15, rows.Count);
        Assert.All(rows, r => Assert.Equal(24, r.Length));
        Assert.Equal(8, palette.Count);
        Assert.NotNull(ViewTree.Validate(View.Pixels(rows, palette, 1.8), out string? error));
        Assert.Null(error);
    }

    [Fact]
    public void A_point_from_elsewhere_is_not_on_the_way()
    {
        Assert.True(SketchStroke.OnTheWay(93, 154, 88, 145, 98, 163));
        Assert.True(SketchStroke.OnTheWay(150, 40, 100, 0, 200, 0));
        // Seen on Windows: between two points 20 apart, one 200 away.
        Assert.False(SketchStroke.OnTheWay(197, -22, 88, 145, 98, 163));
        Assert.False(SketchStroke.OnTheWay(197, -22, 266, 128, 276, 148));
    }
}
