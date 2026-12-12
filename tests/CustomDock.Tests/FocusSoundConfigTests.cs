using System.Text.Json;
using CustomDock.Core;
using CustomDock.Services;

namespace CustomDock.Tests;

public class FocusSoundConfigTests
{
    [Fact]
    public void Defaults_are_not_written_and_values_are_kept_in_range()
    {
        var config = new AppConfig();
        Assert.Equal(AppConfig.DefaultFocusSoundVolume, config.FocusSoundLevel);
        Assert.Equal(AppConfig.DefaultFocusWeeklyGoal, config.FocusGoalMinutes);

        config.FocusSoundVolume = AppConfig.DefaultFocusSoundVolume;
        config.FocusWeeklyGoal = AppConfig.DefaultFocusWeeklyGoal;
        string json = JsonSerializer.Serialize(config, JsonStore.Options);
        Assert.DoesNotContain("focusSound", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("focusWeeklyGoal", json, StringComparison.OrdinalIgnoreCase);

        config.FocusSoundVolume = 2;
        Assert.Equal(5, config.FocusSoundLevel);
        config.FocusWeeklyGoal = 10;
        Assert.Equal(30, config.FocusGoalMinutes);
        config.FocusSound = FocusSound.Rain;
        var back = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(config, JsonStore.Options), JsonStore.Options)!;
        Assert.Equal(FocusSound.Rain, back.FocusSound);
        Assert.Equal(5, back.FocusSoundLevel);
    }

    [Fact]
    public void Volume_follows_an_even_curve()
    {
        Assert.Equal(0, FocusSounds.Gain(0));
        Assert.Equal(1, FocusSounds.Gain(100));
        Assert.True(FocusSounds.Gain(50) < 0.5f);
        Assert.True(FocusSounds.Gain(40) < FocusSounds.Gain(60));
    }
}
