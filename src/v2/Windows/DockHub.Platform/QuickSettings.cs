using System.Runtime.InteropServices;
using DockHub.Core.Diagnostics;
using Microsoft.Win32;
using Windows.Devices.Radios;

namespace DockHub.Platform;

/// <summary>
/// Wi-Fi and Bluetooth on and off through Windows' radio API (the same switches as Quick Settings). Starts on first use
/// and follows changes made elsewhere; when Windows refuses access the control center opens Settings instead. Events
/// are handed to <c>post</c> (the UI thread). A port of 1.x's RadioService.
/// </summary>
public sealed class Radios(Action<Action> post)
{
    private readonly List<Radio> _radios = [];
    private Task? _start;

    /// <summary>Null when there is no such adapter (or access was denied).</summary>
    public bool? WiFi => StateOf(RadioKind.WiFi);

    public bool? Bluetooth => StateOf(RadioKind.Bluetooth);

    public bool AccessDenied { get; private set; }

    public event Action? Changed;

    public Task StartAsync() => _start ??= InitAsync();

    private async Task InitAsync()
    {
        try
        {
            if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed) AccessDenied = true;
            foreach (var radio in await Radio.GetRadiosAsync())
            {
                if (radio.Kind is not (RadioKind.WiFi or RadioKind.Bluetooth)) continue;
                _radios.Add(radio);
                radio.StateChanged += (_, _) => post(() => Changed?.Invoke());
            }
        }
        catch (Exception e)
        {
            AccessDenied = true;
            Log.Warn("radios: " + e.Message);
        }
        post(() => Changed?.Invoke());
    }

    /// <summary>The Wi-Fi network's name, when Windows tells it (newer builds may want location access for it).</summary>
    public static string? WifiName()
    {
        try
        {
            var profile = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
            return profile is { IsWlanConnectionProfile: true } && !string.IsNullOrWhiteSpace(profile.ProfileName) ? profile.ProfileName : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private bool? StateOf(RadioKind kind) => _radios.FirstOrDefault(r => r.Kind == kind) is { } radio ? radio.State == RadioState.On : null;

    /// <summary>Turns the radio on or off; false when Windows didn't allow it (the caller then opens Settings).</summary>
    public async Task<bool> ToggleAsync(bool wifi)
    {
        await StartAsync();
        var kind = wifi ? RadioKind.WiFi : RadioKind.Bluetooth;
        if (_radios.FirstOrDefault(r => r.Kind == kind) is not { } radio || AccessDenied) return false;
        try
        {
            var result = await radio.SetStateAsync(radio.State == RadioState.On ? RadioState.Off : RadioState.On);
            post(() => Changed?.Invoke());
            return result == RadioAccessStatus.Allowed;
        }
        catch (Exception e)
        {
            Log.Warn($"radio {kind}: {e.Message}");
            return false;
        }
    }
}

/// <summary>Windows' power mode (Settings, System, Power): the overlay on the Balanced plan.</summary>
public enum PowerMode { BestEfficiency, Balanced, BestPerformance }

/// <summary>Reads and sets the power mode with the calls Windows' Settings uses. A port of 1.x's PowerModeService.</summary>
public static class PowerModes
{
    private static readonly Guid BestEfficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    private static readonly Guid BestPerformance = new("ded574b5-45a0-4f42-8737-46345c09c238");

    /// <summary>The mode now; null when it can't be read, or is one Settings doesn't offer.</summary>
    public static PowerMode? Current()
    {
        try
        {
            if (PowerGetEffectiveOverlayScheme(out var overlay) != 0) return null;
            if (overlay == BestEfficiency) return PowerMode.BestEfficiency;
            if (overlay == Guid.Empty) return PowerMode.Balanced;
            if (overlay == BestPerformance) return PowerMode.BestPerformance;
            return null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>False when Windows refused (another plan than Balanced, or a PC that manages power itself).</summary>
    public static bool TrySet(PowerMode mode)
    {
        var overlay = mode switch
        {
            PowerMode.BestEfficiency => BestEfficiency,
            PowerMode.BestPerformance => BestPerformance,
            _ => Guid.Empty,
        };
        try
        {
            return PowerSetActiveOverlayScheme(overlay) == 0 && Current() == mode;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetEffectiveOverlayScheme(out Guid overlay);

    // The GUID goes by value, as Windows declares it.
    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveOverlayScheme(Guid overlay);
}

/// <summary>Dark or light for apps and Windows (taskbar, Start), as Settings switches it. A port of 1.x's WindowsTheme.</summary>
public static class WindowsTheme
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static bool IsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Writes the setting and tells every window; the broadcast runs off the UI thread.</summary>
    public static bool SetDark(bool dark)
    {
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(Key))
            {
                key.SetValue("AppsUseLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
                key.SetValue("SystemUsesLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
            }
            Task.Run(() => SendMessageTimeout(0xFFFF, 0x001A, 0, "ImmersiveColorSet", 0x0002, 300, out _));
            return true;
        }
        catch (Exception e)
        {
            Log.Warn($"windows theme: {e.Message}");
            return false;
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeout(nint hwnd, uint msg, nint wParam, string lParam, uint flags, uint timeout, out nint result);
}

/// <summary>
/// The default output's volume and mute (Core Audio's endpoint volume), read when asked: the control center reads it
/// while it is open. Null when there is no output device.
/// </summary>
public static class Volume
{
    /// <summary>The level (null without an output) and mute, with one look at the device.</summary>
    public static (float? Level, bool Muted) Read()
    {
        if (Endpoint() is not { } endpoint) return (null, false);
        try
        {
            float? level = endpoint.GetMasterVolumeLevelScalar(out float value) == 0 ? value : null;
            return (level, endpoint.GetMute(out bool muted) == 0 && muted);
        }
        finally
        {
            Marshal.ReleaseComObject(endpoint);
        }
    }

    /// <summary>0 to 1, or null without an output.</summary>
    public static float? Level
    {
        get
        {
            if (Endpoint() is not { } endpoint) return null;
            try
            {
                return endpoint.GetMasterVolumeLevelScalar(out float level) == 0 ? level : null;
            }
            finally
            {
                Marshal.ReleaseComObject(endpoint);
            }
        }
    }

    public static bool Muted
    {
        get
        {
            if (Endpoint() is not { } endpoint) return false;
            try
            {
                return endpoint.GetMute(out bool muted) == 0 && muted;
            }
            finally
            {
                Marshal.ReleaseComObject(endpoint);
            }
        }
    }

    public static void Set(float level)
    {
        if (Endpoint() is not { } endpoint) return;
        try
        {
            var context = Guid.Empty;
            endpoint.SetMasterVolumeLevelScalar(Math.Clamp(level, 0f, 1f), ref context);
            if (level > 0) endpoint.SetMute(false, ref context);
        }
        finally
        {
            Marshal.ReleaseComObject(endpoint);
        }
    }

    public static void SetMuted(bool muted)
    {
        if (Endpoint() is not { } endpoint) return;
        try
        {
            var context = Guid.Empty;
            endpoint.SetMute(muted, ref context);
        }
        finally
        {
            Marshal.ReleaseComObject(endpoint);
        }
    }

    private static IAudioEndpointVolume? Endpoint()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (enumerator.GetDefaultAudioEndpoint(0 /* render */, 1 /* multimedia */, out device) != 0 || device is null) return null;
            var iid = typeof(IAudioEndpointVolume).GUID;
            return device.Activate(ref iid, 23 /* CLSCTX_ALL */, 0, out object volume) == 0 ? volume as IAudioEndpointVolume : null;
        }
        catch (Exception e)
        {
            Log.Warn("volume: " + e.Message);
            return null;
        }
        finally
        {
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out nint devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, nint activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(nint notify);
        [PreserveSig] int UnregisterControlChangeNotify(nint notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
