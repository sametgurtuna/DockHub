using DockHub.Core.Media;

namespace DockHub.Core.Tests;

public class NotchNoticeTests
{
    [Theory]
    [InlineData(21, 20, true, 20)]
    [InlineData(25, 18, true, 20)]
    [InlineData(11, 10, true, 10)]
    [InlineData(22, 9, true, 10)]
    [InlineData(20, 19, true, null)]
    [InlineData(21, 20, false, null)]
    [InlineData(19, 21, true, null)]
    [InlineData(null, 15, true, null)]
    [InlineData(50, 40, true, null)]
    public void Low_battery_notices_come_once_on_the_way_down(int? before, int now, bool onBattery, int? expected)
        => Assert.Equal(expected, BatteryNotices.LowCrossed(before, now, onBattery));

    [Theory]
    [InlineData(16, 15, true, 15)]
    [InlineData(6, 5, true, 5)]
    [InlineData(20, 4, true, 5)]
    [InlineData(15, 14, true, null)]
    [InlineData(16, 15, false, null)]
    public void Wireless_devices_get_a_notice_at_15_and_5(int before, int now, bool onBattery, int? expected)
        => Assert.Equal(expected, BatteryNotices.LowCrossed(before, now, onBattery, BatteryNotices.DeviceLowLevels));

    [Fact]
    public void The_same_device_is_told_once_in_a_few_seconds()
    {
        var clock = new FixedTime(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        var throttle = new NoticeThrottle(clock);
        Assert.True(throttle.Allow("device:mouse:True"));
        Assert.False(throttle.Allow("device:mouse:true"));
        Assert.True(throttle.Allow("device:mouse:False"));
        Assert.True(throttle.JustTold(TimeSpan.FromSeconds(3)));
        clock.Now += TimeSpan.FromSeconds(5);
        Assert.False(throttle.JustTold(TimeSpan.FromSeconds(3)));
        Assert.True(throttle.Allow("device:mouse:True"));
    }

    [Theory]
    [InlineData("Galaxy S24", DeviceGlyphs.Phone)]
    [InlineData("SanDisk Ultra Flash", DeviceGlyphs.Storage)]
    [InlineData("HyperX Cloud II", DeviceGlyphs.Headset)]
    [InlineData("Logitech G Pro Mouse", DeviceGlyphs.Mouse)]
    [InlineData("DualSense Wireless Controller", DeviceGlyphs.Controller)]
    [InlineData("JBL Speaker", DeviceGlyphs.Speaker)]
    [InlineData("Something", DeviceGlyphs.Other)]
    public void A_device_gets_an_icon_from_its_name(string name, string glyph) => Assert.Equal(glyph, DeviceGlyphs.For(name));

    [Fact]
    public void Icons_follow_the_level()
    {
        Assert.Equal(DeviceGlyphs.Headset, DeviceGlyphs.Output("Speakers (Realtek)", headphones: true));
        Assert.Equal(DeviceGlyphs.Headset, DeviceGlyphs.Output("AirPods Pro", headphones: false));
        Assert.Equal(DeviceGlyphs.Speaker, DeviceGlyphs.Output("Speakers (Realtek)", headphones: false));
        Assert.NotEqual(BatteryNotices.Glyph(50, charging: true), BatteryNotices.Glyph(50, charging: false));
        Assert.Equal(BatteryNotices.Glyph(96, charging: true), BatteryNotices.Glyph(100, charging: true));
        Assert.NotEqual(BatteryNotices.LowGlyph(10), BatteryNotices.LowGlyph(20));
        Assert.Equal("\uEBB6", BatteryNotices.SaverGlyph(3));
        Assert.Equal("\uEBC0", BatteryNotices.SaverGlyph(100));
    }
}
