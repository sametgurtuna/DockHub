using DockHub.Core.Desktop;
using DockHub.Core.Settings;

namespace DockHub.Core.Tests;

public class DesktopStacksTests
{
    private static List<DockItemNode> Three()
    {
        var items = new List<DockItemNode> { DockItemNode.NewWidget("clock"), DockItemNode.NewWidget("weather"), DockItemNode.NewWidget("news") };
        foreach (var i in items) DesktopStacks.ToDesktop(i, null);
        return items;
    }

    [Fact]
    public void Joining_makes_one_card_with_the_new_one_in_front()
    {
        var items = Three();
        items[0].DesktopX = 40;
        items[0].DesktopY = 60;
        DesktopStacks.Join(items, items[1], items[0]);
        Assert.Equal(2, DesktopStacks.Cards(items).Count);
        Assert.True(items[1].StackFront);
        Assert.Equal((40.0, 60.0, "medium"), (items[1].DesktopX!.Value, items[1].DesktopY!.Value, items[1].DesktopSize));
        DesktopStacks.Join(items, items[2], items[1]);
        Assert.Equal(3, Assert.Single(DesktopStacks.Cards(items)).Count);
        Assert.Single(items, i => i.StackFront);
    }

    [Fact]
    public void Leaving_ends_a_stack_of_two()
    {
        var items = Three();
        DesktopStacks.Join(items, items[1], items[0]);
        DesktopStacks.ToDock(items, items[1]);
        Assert.False(DesktopStacks.IsOnDesktop(items[1]));
        Assert.Null(items[0].StackId);
        // 1.x writes nothing for a widget that isn't in a stack: neither does 2.0.
        Assert.False(items[0].Node.ContainsKey("stackFront"));
        Assert.Equal(2, DesktopStacks.Cards(items).Count);
    }
}
