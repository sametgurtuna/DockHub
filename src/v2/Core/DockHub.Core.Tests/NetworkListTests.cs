using DockHub.Core.Shell;

namespace DockHub.Core.Tests;

public class NetworkListTests
{
    [Fact]
    public void Networks_list_the_one_in_use_first_then_by_signal_each_name_once()
    {
        var found = new[]
        {
            new WifiNetwork("Cafe", 2, true, false),
            new WifiNetwork("Home", 1, true, true),
            new WifiNetwork("Cafe", 4, true, false),
            new WifiNetwork("", 4, false, false),
            new WifiNetwork("Airport", 4, false, false),
        };
        var list = NetworkLists.Networks(found, n => n);
        Assert.Equal(["Home", "Airport", "Cafe"], list.Select(n => n.Ssid));
        Assert.Equal(4, list[2].Bars);
    }

    [Fact]
    public void Devices_list_connected_first_each_name_once()
    {
        var list = NetworkLists.Devices([
            new PairedDevice("Keyboard", false), new PairedDevice("WH-1000XM5", false),
            new PairedDevice("wh-1000xm5", true), new PairedDevice(" ", true), new PairedDevice("Alpha", false)]);
        Assert.Equal(["wh-1000xm5", "Alpha", "Keyboard"], list.Select(d => d.Name));
    }

    [Theory]
    [InlineData(0, "\uE872")]
    [InlineData(2, "\uE873")]
    [InlineData(3, "\uE874")]
    [InlineData(5, "\uE701")]
    public void Signal_glyphs(int bars, string glyph) => Assert.Equal(glyph, NetworkLists.SignalGlyph(bars));

    [Theory]
    [InlineData("Galaxy Buds2", "\uE7F6")]
    [InlineData("MX Keys Keyboard", "\uE765")]
    [InlineData("Xbox Wireless Controller", "\uE7FC")]
    [InlineData("JBL Flip 6", "\uE7F5")]
    [InlineData("Something", "\uE702")]
    public void Device_glyphs(string name, string glyph) => Assert.Equal(glyph, NetworkLists.DeviceGlyph(name));
}
