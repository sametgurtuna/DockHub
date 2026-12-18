using System.Text.Json.Nodes;
using DockHub.Core.Media;
using DockHub.Core.Settings;
using Rules = DockHub.Core.Media.SideIndicatorRules;

namespace DockHub.Core.Tests;

public class SideIndicatorTests
{
    private sealed record App(string Name, float Peak, bool Active, bool System);

    [Fact]
    public void The_pill_grows_from_a_line_to_the_column_to_the_mixer()
    {
        Assert.Equal(0, Rules.SizeOf(IndicatorMode.Hidden, 300).Width);
        Assert.Equal(Rules.Line, Rules.SizeOf(IndicatorMode.Line, 300));
        Assert.Equal(Rules.Indicator, Rules.SizeOf(IndicatorMode.Indicator, 300));
        var mixer = Rules.SizeOf(IndicatorMode.Mixer, 300);
        Assert.Equal((Rules.MixerWidth, 300.0), (mixer.Width, mixer.Height));
        Assert.True(Rules.LargeWidth >= Rules.MixerWidth && Rules.LargeHeight >= Rules.MaxMixerHeight);
    }

    [Theory]
    [InlineData(0, Rules.MinMixerHeight)]
    [InlineData(2, Rules.MinMixerHeight)]
    [InlineData(4, 44 + 6 + 10 + 4 * 46 + 4)]
    [InlineData(40, Rules.MaxMixerHeight)]
    public void The_mixer_is_as_tall_as_its_apps(int apps, double height) => Assert.Equal(height, Rules.MixerHeight(apps));

    [Fact]
    public void The_bar_reads_from_the_bottom()
    {
        Assert.Equal(1, Rules.LevelAt(0, 100));
        Assert.Equal(0, Rules.LevelAt(100, 100));
        Assert.Equal(0.25, Rules.LevelAt(75, 100));
        Assert.Equal(1, Rules.LevelAt(-20, 100));
        Assert.Equal(0, Rules.LevelAt(140, 100));
    }

    [Fact]
    public void A_meter_rises_at_once_and_falls_slowly()
    {
        double up = Rules.Meter(0, 0.64f, muted: false);
        Assert.Equal(0.8 * 0.6, up, 3);
        double down = Rules.Meter(0.8, 0, muted: false);
        Assert.Equal(0.8 - 0.8 * 0.18, down, 3);
        Assert.True(Rules.Meter(0.5, 1f, muted: true) < 0.5);
        Assert.Equal(0, Rules.Meter(0.002, 0, muted: false));
    }

    [Fact]
    public void Apps_with_sound_come_first_and_system_sounds_last()
    {
        App[] apps =
        [
            new("Zoom", 0f, true, false),
            new("", 0f, true, true),
            new("Spotify", 0.4f, true, false),
            new("Chrome", 0f, false, false),
            new("Discord", 0f, true, false),
        ];
        var order = Rules.MixerOrder(apps, a => (a.Peak, a.Active, a.System, a.System ? "System sounds" : a.Name)).Select(a => a.Name);
        Assert.Equal(["Spotify", "Discord", "Zoom", "", "Chrome"], order);
    }

    [Fact]
    public void An_output_chosen_from_WinRTs_list_names_its_Core_Audio_endpoint()
    {
        const string winrt = @"\\?\SWD#MMDEVAPI#{0.0.0.00000000}.{6d3b0e4c-2a1f-4c8e-9d1a-0b7c4e2f1a33}#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
        Assert.Equal("{0.0.0.00000000}.{6d3b0e4c-2a1f-4c8e-9d1a-0b7c4e2f1a33}", Rules.EndpointId(winrt));
        Assert.Equal("{0.0.0.00000000}.{abc}", Rules.EndpointId("{0.0.0.00000000}.{abc}"));
    }

    [Fact]
    public void The_indicator_is_1x_setting_and_off_by_default()
    {
        var c = new SharedConfig(new JsonObject());
        Assert.False(c.VolumeIndicator);
        Assert.False(c.HideWindowsVolumeOsd);
        var from1x = new SharedConfig(new JsonObject { ["volumeIndicator"] = true, ["hideWindowsVolumeOsd"] = true });
        Assert.True(from1x.VolumeIndicator);
        Assert.True(from1x.HideWindowsVolumeOsd);
    }
}
