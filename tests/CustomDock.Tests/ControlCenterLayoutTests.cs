using CustomDock.Core;

namespace CustomDock.Tests;

public class ControlCenterLayoutTests
{
    [Fact]
    public void Nothing_saved_shows_every_tile_in_the_default_order()
    {
        var entries = ControlCenterLayout.Resolve(null);
        Assert.Equal(ControlCenterLayout.Default, entries.Select(e => e.Id));
        Assert.All(entries, e => Assert.True(e.Visible));
        Assert.True(ControlCenterLayout.IsDefault(entries));
    }

    [Fact]
    public void Saved_order_and_hidden_tiles_are_kept_and_new_tiles_added()
    {
        var entries = ControlCenterLayout.Resolve(new[] { "sound", "!media", "unknown", "sound", "connectivity" });
        Assert.Equal("sound", entries[0].Id);
        Assert.False(entries[1].Visible);
        Assert.Equal("connectivity", entries[2].Id);
        Assert.Equal(ControlCenterLayout.Default.Count, entries.Count);
        Assert.Equal(new[] { "sound", "!media", "connectivity" }, ControlCenterLayout.Save(entries).Take(3));
    }

    [Fact]
    public void Move_and_toggle()
    {
        var entries = ControlCenterLayout.Resolve(null);
        var moved = ControlCenterLayout.Move(entries, 0, 1);
        Assert.Equal(ControlCenterLayout.Default[1], moved[0].Id);
        Assert.Equal(ControlCenterLayout.Default[0], moved[1].Id);
        Assert.Equal(entries.Select(e => e.Id), ControlCenterLayout.Move(entries, 0, -1).Select(e => e.Id));
        var hidden = ControlCenterLayout.Toggle(entries, ControlCenterLayout.Media);
        Assert.False(hidden.Single(e => e.Id == ControlCenterLayout.Media).Visible);
        Assert.False(ControlCenterLayout.IsDefault(hidden));
    }
}

public class DeviceListOrderTests
{
    [Fact]
    public void Bluetooth_connected_first_and_each_name_once()
    {
        var list = CustomDock.Services.BluetoothDevicesService.Order(new[]
        {
            new CustomDock.Services.BluetoothDevicesService.Device("Mouse", false, "le"),
            new CustomDock.Services.BluetoothDevicesService.Device("Buds", false, "classic"),
            new CustomDock.Services.BluetoothDevicesService.Device("Buds", true, "le"),
            new CustomDock.Services.BluetoothDevicesService.Device("", true, "le"),
        });
        Assert.Equal(new[] { "Buds", "Mouse" }, list.Select(d => d.Name));
        Assert.True(list[0].Connected);
    }
}
