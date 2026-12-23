using System.Text.Json.Nodes;
using DockHub.Core.Protocol;

namespace DockHub.Core.Tests;

public class ViewTreeTests
{
    [Fact]
    public void A_built_tree_passes_and_comes_back_clean()
    {
        var tree = View.Column(2,
            View.Text("21:30", "title"),
            View.Row(4, View.Glyph(0xE7F4), View.Bar(0.42)),
            View.Ring(0.7, 28, child: View.Text("70", "caption")),
            View.Spark([0.1, 0.5, 2.0]),
            View.Button("toggle-seconds", View.Text("s")));

        var clean = ViewTree.Validate(tree, out string? error);
        Assert.Null(error);
        Assert.NotNull(clean);
        Assert.Equal("E7F4", clean!["children"]![1]!["children"]![0]!["code"]!.GetValue<string>());
        Assert.Equal(1.0, clean["children"]![3]!["values"]![2]!.GetValue<double>()); // clamped
    }

    [Theory]
    [InlineData("""{"k":"video"}""", "unknown node kind")]
    [InlineData("""{"k":"glyph","code":"zz"}""", "not a character")]
    [InlineData("""{"k":"glyph","code":"D800"}""", "not a character")]
    [InlineData("""{"k":"button","action":"rm -rf","child":{"k":"spacer"}}""", "not a valid name")]
    [InlineData("""[1,2]""", "not an object")]
    public void Bad_trees_are_refused_with_a_reason(string json, string reason)
    {
        Assert.Null(ViewTree.Validate(JsonNode.Parse(json), out string? error));
        Assert.Contains(reason, error);
    }

    [Fact]
    public void Limits_hold()
    {
        JsonObject deep = View.Text("x");
        for (int i = 0; i < ViewTree.MaxDepth; i++) deep = View.Column(0, deep);
        Assert.Null(ViewTree.Validate(deep, out var depthError));
        Assert.Contains("deeper", depthError);

        var wide = View.Row(0, Enumerable.Range(0, ViewTree.MaxChildren + 1).Select(_ => View.Spacer(1)).ToArray());
        Assert.Null(ViewTree.Validate(wide, out var wideError));
        Assert.Contains("children", wideError);

        var chatty = View.Column(0, Enumerable.Range(0, 11).Select(_ => View.Text(new string('a', 200))).ToArray());
        Assert.Null(ViewTree.Validate(chatty, out var textError));
        Assert.Contains("characters", textError);

        var longText = ViewTree.Validate(View.Text(new string('b', 500)), out _);
        Assert.Equal(ViewTree.MaxText, longText!["text"]!.GetValue<string>().Length);
    }

    [Fact]
    public void Wrong_values_are_clamped_and_unknown_fields_dropped()
    {
        var tree = JsonNode.Parse("""{"k":"stack","o":"diagonal","gap":999,"onclick":"x","children":[{"k":"text","text":"a","tone":"rainbow","style":"gigantic"},{"k":"bar","value":-3}]}""");
        var clean = ViewTree.Validate(tree, out _)!;
        Assert.Equal("v", clean["o"]!.GetValue<string>());
        Assert.Equal(32, clean["gap"]!.GetValue<double>());
        Assert.False(clean.ContainsKey("onclick"));
        Assert.Equal("default", clean["children"]![0]!["tone"]!.GetValue<string>());
        Assert.Equal("body", clean["children"]![0]!["style"]!.GetValue<string>());
        Assert.Equal(0, clean["children"]![1]!["value"]!.GetValue<double>());
    }

    [Fact]
    public void Same_shape_means_only_data_changed()
    {
        JsonObject Cpu(double value, string text) => ViewTree.Validate(View.Column(2, View.Text(text, "caption"), View.Bar(value)), out _)!;
        Assert.Equal(ViewTree.Shape(Cpu(0.1, "10%")), ViewTree.Shape(Cpu(0.9, "90%")));

        var withGlyph = ViewTree.Validate(View.Column(2, View.Glyph(0xE7F4), View.Bar(0.5)), out _)!;
        Assert.NotEqual(ViewTree.Shape(Cpu(0.5, "50%")), ViewTree.Shape(withGlyph));

        var titled = ViewTree.Validate(View.Column(2, View.Text("50%", "title"), View.Bar(0.5)), out _)!;
        Assert.NotEqual(ViewTree.Shape(Cpu(0.5, "50%")), ViewTree.Shape(titled));
    }
}
