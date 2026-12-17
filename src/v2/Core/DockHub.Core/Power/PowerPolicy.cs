using DockHub.Core.Settings;

namespace DockHub.Core.Power;

/// <summary>What Windows says about power right now.</summary>
public readonly record struct PowerState(bool OnBattery, bool EnergySaver, int? BatteryPercent)
{
    public static readonly PowerState PluggedIn = new(false, false, null);
}

/// <summary>What DockHub does about it.</summary>
public readonly record struct PowerProfile(bool Saving)
{
    /// <summary>Widgets update this many times less often.</summary>
    public double WidgetIntervalFactor => Saving ? 3 : 1;

    /// <summary>Decorative motion (bounces, glows) is skipped; motion that explains a change still plays.</summary>
    public bool DecorativeMotion => !Saving;
}

/// <summary>Battery mode (plans/v2.0-yol-haritasi.md): on battery or with energy saver, effects and refreshes slow down by themselves.</summary>
public static class PowerPolicy
{
    public static PowerProfile Decide(BatterySaving setting, PowerState state) => new(setting switch
    {
        BatterySaving.Always => true,
        BatterySaving.Never => false,
        _ => state.OnBattery || state.EnergySaver,
    });
}
