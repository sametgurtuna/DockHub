using System.Text.Json.Nodes;
using DockHub.Core.Design;
using DockHub.Core.Motion;
using DockHub.Core.Protocol;

namespace DockHub.Core.Tests;

public class LiquidDropTests
{
    private static int Settle(LiquidDrop drop, MotionLevel level, (double, double)? pointer = null)
    {
        int frames = 0;
        while (drop.Step(1 / 60.0, level, pointer) && frames < 1000) frames++;
        return frames;
    }

    [Theory]
    [InlineData(MotionLevel.Full)]
    [InlineData(MotionLevel.Reduced)]
    [InlineData(MotionLevel.Off)]
    public void It_forms_settles_on_the_item_and_dries_up(MotionLevel level)
    {
        var drop = new LiquidDrop();
        Assert.False(drop.Step(0.016, level, null));
        drop.Aim((100, 30, 56, 56), level);
        Assert.InRange(Settle(drop, level, (110, 20)), 0, 240);
        Assert.Equal(1, drop.Opacity);
        Assert.Equal((56, 56), (Math.Round(drop.Body(level).W), Math.Round(drop.Body(level).H)));
        Assert.True(drop.ShineX > 0.5);

        drop.Aim(null, level);
        Settle(drop, level);
        Assert.Equal(0, drop.Opacity);
        Assert.False(drop.Formed);
    }

    [Fact]
    public void Moving_it_stretches_and_leaves_a_trailing_drop_that_catches_up()
    {
        var drop = new LiquidDrop();
        drop.Aim((100, 30, 56, 56), MotionLevel.Full);
        Settle(drop, MotionLevel.Full);
        Assert.Null(drop.Trail());

        drop.Aim((220, 30, 56, 56), MotionLevel.Full);
        bool trailed = false, joined = false, overshot = false;
        for (int i = 0; i < 300 && drop.Step(1 / 60.0, MotionLevel.Full, null); i++)
        {
            if (drop.Trail() is { } trail)
            {
                trailed = true;
                joined |= trail.Neck is not null;
            }
            overshot |= drop.X > 220.5;
            Assert.InRange(Math.Abs(drop.TailX - drop.X), 0, 28 * 1.7 + 40);
        }
        Assert.True(trailed && joined && overshot);
        Assert.Null(drop.Trail());
        Assert.Equal(220, drop.X, 1);
    }

    [Fact]
    public void Pressing_flattens_it()
    {
        var drop = new LiquidDrop();
        drop.Press();
        Assert.False(drop.Pressed);
        drop.Aim((0, 0, 50, 50), MotionLevel.Full);
        Settle(drop, MotionLevel.Full);
        drop.Press();
        Settle(drop, MotionLevel.Full);
        Assert.Equal((54, 42), (Math.Round(drop.Body(MotionLevel.Full).W), Math.Round(drop.Body(MotionLevel.Full).H)));
        drop.Release(MotionLevel.Full);
        Settle(drop, MotionLevel.Full);
        Assert.Equal(50, drop.Body(MotionLevel.Full).H, 0);
    }
}

public class CardTests
{
    [Fact]
    public void Card_lengths_keep_an_even_rhythm()
    {
        Assert.Equal(104, Cards.Length(80, 52, even: true));
        Assert.Equal(104, Cards.Length(88, 52, even: true));
        Assert.Equal(130, Cards.Length(89, 52, even: true));
        Assert.Equal(96, Cards.Length(80, 52, even: false));
    }

    [Fact]
    public void Paper_carries_dark_ink_in_both_themes()
    {
        Assert.Equal(0xFF1C1C1Eu, Palette.Dark.OnPaper.Text);
        Assert.Equal(0xFF1C1C1Eu, Palette.Light.OnPaper.Text);
        Assert.Equal(Palette.Dark.Paper("yellow"), Palette.Dark.Paper("plaid"));
        Assert.NotEqual(Palette.Dark.Paper("blue"), Palette.Dark.Paper("yellow"));
        Assert.NotEqual(Palette.Dark.Tone("pink"), Palette.Dark.Tone("magenta"));
    }

    [Fact]
    public void Drawn_nodes_are_cleaned()
    {
        JsonObject Clean(string json) => ViewTree.Validate(JsonNode.Parse(json), out _)!;
        Assert.Equal("""{"k":"clock","time":"07:05","size":64}""", Clean("""{"k":"clock","time":"07:05","size":900,"x":1}""").ToJsonString());
        Assert.Equal("""{"k":"weather","code":99,"day":false,"size":28}""", Clean("""{"k":"weather","code":400,"day":false}""").ToJsonString());
        Assert.True(Clean("""{"k":"weather","code":2}""")["day"]!.GetValue<bool>());
        Assert.Equal("pink", Clean("""{"k":"tile","code":"E8D6","tone":"pink"}""")["tone"]!.GetValue<string>());
        var paper = Clean("""{"k":"paper","color":"plaid","child":{"k":"text","text":"a"}}""");
        Assert.Equal("yellow", paper["color"]!.GetValue<string>());
        Assert.Null(ViewTree.Validate(JsonNode.Parse("""{"k":"clock","time":"25:00"}"""), out string? error));
        Assert.Contains("clock time", error);
        Assert.Null(ViewTree.Validate(JsonNode.Parse("""{"k":"paper","color":"blue"}"""), out _));
    }

    [Fact]
    public void A_new_time_keeps_the_shape_and_new_paper_does_not()
    {
        Assert.Equal(ViewTree.Shape(View.Clock("07:05")), ViewTree.Shape(View.Clock("07:06")));
        Assert.Equal(ViewTree.Shape(View.Weather(1)), ViewTree.Shape(View.Weather(61, day: false)));
        var text = View.Text("a");
        Assert.NotEqual(ViewTree.Shape(View.Paper("blue", View.Text("a"))), ViewTree.Shape(View.Paper("pink", text)));
    }
}
