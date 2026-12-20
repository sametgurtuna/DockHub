using DockHub.Core.Power;

namespace DockHub.Core.Tests;

// Copied from 1.x's tests, with the Bluetooth address cases of BatteryProtocolTests.

public class LowBatteryAlertsTests
{
    private static BatteryDevice Mouse(int percent, bool charging = false, string id = "mouse")
        => new(id, "Mouse", percent, charging, BatteryDeviceKind.Mouse);

    [Fact]
    public void Warns_once_when_the_threshold_is_reached()
    {
        var alerts = new LowBatteryAlerts();
        Assert.Empty(alerts.Check(new[] { Mouse(40) }, 15));
        Assert.Single(alerts.Check(new[] { Mouse(15) }, 15));
        Assert.Empty(alerts.Check(new[] { Mouse(12) }, 15));
        Assert.Empty(alerts.Check(new[] { Mouse(5) }, 15));
    }

    [Fact]
    public void Charging_rearms_the_warning()
    {
        var alerts = new LowBatteryAlerts();
        Assert.Single(alerts.Check(new[] { Mouse(10) }, 15));
        Assert.Empty(alerts.Check(new[] { Mouse(11, charging: true) }, 15));
        Assert.Single(alerts.Check(new[] { Mouse(11) }, 15));
    }

    [Fact]
    public void Small_climbs_above_the_threshold_do_not_rearm()
    {
        var alerts = new LowBatteryAlerts();
        Assert.Single(alerts.Check(new[] { Mouse(15) }, 15));
        Assert.Empty(alerts.Check(new[] { Mouse(18) }, 15));   // readings jitter by a few percent
        Assert.Empty(alerts.Check(new[] { Mouse(14) }, 15));
        Assert.Empty(alerts.Check(new[] { Mouse(21) }, 15));   // above 15 + 5: rearmed
        Assert.Single(alerts.Check(new[] { Mouse(15) }, 15));
    }

    [Fact]
    public void A_device_that_disappears_and_returns_low_is_not_announced_again()
    {
        var alerts = new LowBatteryAlerts();
        Assert.Single(alerts.Check(new[] { Mouse(8) }, 15));
        Assert.Empty(alerts.Check(Array.Empty<BatteryDevice>(), 15));
        Assert.Empty(alerts.Check(new[] { Mouse(8) }, 15));
    }

    [Fact]
    public void Devices_are_tracked_separately()
    {
        var alerts = new LowBatteryAlerts();
        var first = alerts.Check(new[] { Mouse(10, id: "a"), Mouse(50, id: "b") }, 15);
        Assert.Equal("a", Assert.Single(first).Id);
        var second = alerts.Check(new[] { Mouse(10, id: "a"), Mouse(9, id: "b") }, 15);
        Assert.Equal("b", Assert.Single(second).Id);
    }

    [Fact]
    public void Threshold_zero_turns_warnings_off()
    {
        var alerts = new LowBatteryAlerts();
        Assert.Empty(alerts.Check(new[] { Mouse(1) }, 0));
        Assert.Single(alerts.Check(new[] { Mouse(1) }, 5));
    }

    [Theory]
    [InlineData("Bluetooth#Bluetooth00:1a:7d:da:71:13-38:18:4c:12:ab:cd", "38184C12ABCD")]
    [InlineData("BluetoothLE#BluetoothLE00:1a:7d:da:71:13-d4:f1:b2:c3:a4:e5", "D4F1B2C3A4E5")]
    [InlineData(@"BTHLE\DEV_D4F1B2C3A4E5\8&2a1b3c4d&0&D4F1B2C3A4E5", "D4F1B2C3A4E5")]
    [InlineData(@"BTHENUM\{0000111e-0000-1000-8000-00805f9b34fb}_LOCALMFG&005d\7&2a8b8e3b&0&38184C12ABCD_C00000000", "38184C12ABCD")]
    [InlineData(@"BTHENUM\DEV_38184C12ABCD\7&1d2c3b4a&0&BLUETOOTHDEVICE_38184C12ABCD", "38184C12ABCD")]
    public void Bluetooth_addresses_are_read_from_ids(string id, string address) => Assert.Equal(address, BluetoothAddress.Parse(id));

    [Theory]
    [InlineData("38:18:4c:12:ab:cd", "38184C12ABCD")]
    [InlineData("38184c12abcd", "38184C12ABCD")]
    [InlineData(0x38184C12ABCDUL, "38184C12ABCD")]
    [InlineData("not an address", null)]
    [InlineData(null, null)]
    public void Bluetooth_addresses_are_normalized(object? value, string? expected) => Assert.Equal(expected, BluetoothAddress.Normalize(value));

    [Theory]
    [InlineData("WH-1000XM5 Headphones", BatteryDeviceKind.Headset)]
    [InlineData("MX Master 3 Mouse", BatteryDeviceKind.Mouse)]
    [InlineData("DualSense Wireless Controller", BatteryDeviceKind.Controller)]
    [InlineData("Car audio", BatteryDeviceKind.Unknown)]
    public void Kinds_are_guessed_from_names(string name, BatteryDeviceKind kind) => Assert.Equal(kind, BatteryDevice.GuessKind(name));
}
