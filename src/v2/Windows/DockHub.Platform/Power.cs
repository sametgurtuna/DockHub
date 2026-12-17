using DockHub.Core.Power;
using static DockHub.Platform.Win32;

namespace DockHub.Platform;

/// <summary>
/// Battery and energy saver, read when Windows says they changed (WM_POWERBROADCAST to the dock's window), never
/// polled.
/// </summary>
public sealed class Power : IDisposable
{
    private static Guid _acDc = new("5D3E9A59-E9D5-4B00-A6BD-FF34FF516548");
    private static Guid _energySaver = new("E00958C0-C213-4ACE-AC77-FECCED2EEEA5");

    private readonly List<nint> _registrations = [];

    public static PowerState Read()
    {
        if (!GetSystemPowerStatus(out var s)) return PowerState.PluggedIn;
        bool noBattery = (s.BatteryFlag & 128) != 0 || s.BatteryFlag == 255;
        return new PowerState(
            OnBattery: s.ACLineStatus == 0 && !noBattery,
            EnergySaver: (s.SystemStatusFlag & 1) != 0,
            BatteryPercent: noBattery || s.BatteryLifePercent > 100 ? null : s.BatteryLifePercent);
    }

    /// <summary>Asks Windows to send the window WM_POWERBROADCAST when the power source or energy saver changes.</summary>
    public void Register(nint hwnd)
    {
        if (_registrations.Count > 0) return;
        foreach (var setting in new[] { _acDc, _energySaver })
        {
            var guid = setting;
            nint handle = RegisterPowerSettingNotification(hwnd, ref guid, 0);
            if (handle != 0) _registrations.Add(handle);
        }
    }

    public void Dispose()
    {
        foreach (nint handle in _registrations) UnregisterPowerSettingNotification(handle);
        _registrations.Clear();
    }
}
