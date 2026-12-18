using System.Diagnostics;
using System.Runtime.InteropServices;
using DockHub.Core.Diagnostics;
using DockHub.Core.Media;

namespace DockHub.Platform;

/// <summary>
/// The default output's volume and mute (Core Audio's endpoint volume), read when asked: the control center reads it
/// while it is open. Null when there is no output device.
/// </summary>
public static class Volume
{
    /// <summary>Marks the changes DockHub makes itself, so the side indicator can tell them from the keys and other apps.</summary>
    public static readonly Guid Context = new("6F1E3C2A-8B4D-4E5F-9A7B-D0C4E2F81A93");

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
            var context = Context;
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
            var context = Context;
            endpoint.SetMute(muted, ref context);
        }
        finally
        {
            Marshal.ReleaseComObject(endpoint);
        }
    }
    private static CoreAudio.IAudioEndpointVolume? Endpoint() => CoreAudio.Activate<CoreAudio.IAudioEndpointVolume>();
}

/// <summary>
/// The volume of the app behind a player (its audio sessions in Windows' volume mixer), as 1.x's notch sets it: the
/// player's own level when it has a session, else the system's. Read and set when asked, never watched.
/// </summary>
public static class AppVolume
{
    /// <summary>The player's level and mute (App true), or the system's (App false); Level null without an output.</summary>
    public static (float? Level, bool Muted, bool App) Read(string appId)
    {
        var sessions = Sessions(appId);
        try
        {
            if (sessions.Count > 0 && sessions[0].GetMasterVolume(out float level) == 0)
                return (level, sessions[0].GetMute(out bool muted) == 0 && muted, true);
        }
        finally
        {
            Release(sessions);
        }
        var (system, systemMuted) = Volume.Read();
        return (system, systemMuted, false);
    }

    /// <summary>Changes the player's level (all its sessions), or the system's; returns the level set.</summary>
    public static (float? Level, bool App) Set(string appId, Func<float, float> change)
    {
        var sessions = Sessions(appId);
        try
        {
            if (sessions.Count > 0 && sessions[0].GetMasterVolume(out float now) == 0)
            {
                float level = Math.Clamp(change(now), 0f, 1f);
                var context = Guid.Empty;
                foreach (var session in sessions)
                {
                    session.SetMasterVolume(level, ref context);
                    if (level > 0) session.SetMute(false, ref context);
                }
                return (level, true);
            }
        }
        finally
        {
            Release(sessions);
        }
        if (Volume.Level is not { } system) return (null, false);
        float next = Math.Clamp(change(system), 0f, 1f);
        Volume.Set(next);
        return (next, false);
    }

    /// <summary>Mutes the player, or unmutes it (the system when it has no session); returns the new state.</summary>
    public static bool ToggleMute(string appId)
    {
        var sessions = Sessions(appId);
        try
        {
            if (sessions.Count > 0)
            {
                bool muted = !(sessions[0].GetMute(out bool m) == 0 && m);
                var context = Guid.Empty;
                foreach (var session in sessions) session.SetMute(muted, ref context);
                return muted;
            }
        }
        finally
        {
            Release(sessions);
        }
        bool mute = !Volume.Muted;
        Volume.SetMuted(mute);
        return mute;
    }

    /// <summary>The volumes of the player's sessions on the default output (none for the system sounds).</summary>
    private static List<CoreAudio.ISimpleAudioVolume> Sessions(string appId)
    {
        var found = new List<CoreAudio.ISimpleAudioVolume>();
        if (appId.Length == 0) return found;
        var manager = CoreAudio.Activate<CoreAudio.IAudioSessionManager2>();
        if (manager is null) return found;
        CoreAudio.IAudioSessionEnumerator? sessions = null;
        try
        {
            if (manager.GetSessionEnumerator(out sessions) != 0 || sessions is null) return found;
            sessions.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                if (sessions.GetSession(i, out var session) != 0 || session is null) continue;
                bool keep = false;
                try
                {
                    if (session.GetState(out int state) == 0 && state == 2 /* expired */) continue;
                    if (session.IsSystemSoundsSession() == 0) continue;
                    if (session.GetProcessId(out uint pid) != 0 || pid == 0) continue;
                    string name;
                    try
                    {
                        using var process = Process.GetProcessById((int)pid);
                        name = process.ProcessName;
                    }
                    catch (Exception e) when (e is ArgumentException or InvalidOperationException)
                    {
                        continue;
                    }
                    if (!MediaPlayers.AudioBelongsTo(name, appId) || session is not CoreAudio.ISimpleAudioVolume volume) continue;
                    found.Add(volume);
                    keep = true;
                }
                finally
                {
                    if (!keep) Marshal.ReleaseComObject(session);
                }
            }
        }
        catch (Exception e)
        {
            Log.Warn("app volume: " + e.Message);
        }
        finally
        {
            if (sessions is not null) Marshal.ReleaseComObject(sessions);
            Marshal.ReleaseComObject(manager);
        }
        return found;
    }

    private static void Release(List<CoreAudio.ISimpleAudioVolume> sessions)
    {
        foreach (var session in sessions) Marshal.ReleaseComObject(session);
    }
}

/// <summary>Core Audio's COM types, kept to what DockHub uses.</summary>
internal static class CoreAudio
{
    /// <summary>An interface of the default output (render, multimedia), or null without one.</summary>
    public static T? Activate<T>() where T : class => Activate<T>(0 /* render */, 1 /* multimedia */);

    /// <summary>An interface of the default device of a flow (0 render, 1 capture) for a role, or null without one.</summary>
    public static T? Activate<T>(int flow, int role) where T : class
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (enumerator.GetDefaultAudioEndpoint(flow, role, out device) != 0 || device is null) return null;
            var iid = typeof(T).GUID;
            return device.Activate(ref iid, 23 /* CLSCTX_ALL */, 0, out object instance) == 0 ? instance as T : null;
        }
        catch (Exception e)
        {
            Log.Warn($"core audio ({typeof(T).Name}): {e.Message}");
            return null;
        }
        finally
        {
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out nint devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, nint activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolume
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

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(nint sessionGuid, int streamFlags, nint sessionControl);
        [PreserveSig] int GetSimpleAudioVolume(nint sessionGuid, int streamFlags, nint audioVolume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid context);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid context);
        [PreserveSig] int GetGroupingParam(out Guid grouping);
        [PreserveSig] int SetGroupingParam(ref Guid grouping, ref Guid context);
        [PreserveSig] int RegisterAudioSessionNotification(nint notifications);
        [PreserveSig] int UnregisterAudioSessionNotification(nint notifications);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

    [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolumeCallback
    {
        [PreserveSig] int OnNotify(nint data);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }

    /// <summary>Windows' own (undocumented, stable since Windows 7) way to choose the default output, as the Sound settings do.</summary>
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    internal class PolicyConfigClient;

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat();
        [PreserveSig] int GetDeviceFormat();
        [PreserveSig] int ResetDeviceFormat();
        [PreserveSig] int SetDeviceFormat();
        [PreserveSig] int GetProcessingPeriod();
        [PreserveSig] int SetProcessingPeriod();
        [PreserveSig] int GetShareMode();
        [PreserveSig] int SetShareMode();
        [PreserveSig] int GetPropertyValue();
        [PreserveSig] int SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
