using System.Runtime.InteropServices;
using System.Windows;
using CustomDock.Core;
using CustomDock.Native;

namespace CustomDock.Services;

public sealed record AudioDeviceInfo(string Id, string Name, EndpointFormFactor FormFactor, bool IsDefault)
{
    public bool IsHeadphone => FormFactor is EndpointFormFactor.Headphones or EndpointFormFactor.Headset
        || Name.Contains("kulak", StringComparison.OrdinalIgnoreCase)
        || Name.Contains("headphone", StringComparison.OrdinalIgnoreCase)
        || Name.Contains("headset", StringComparison.OrdinalIgnoreCase)
        || Name.Contains("earphone", StringComparison.OrdinalIgnoreCase)
        || Name.Contains("buds", StringComparison.OrdinalIgnoreCase)
        || Name.Contains("cloud", StringComparison.OrdinalIgnoreCase);
}

public sealed class AudioService : IMMNotificationClient, IAudioEndpointVolumeCallback, IDisposable
{
    private readonly IMMDeviceEnumerator? _enumerator;
    private IMMDevice? _defaultDevice;
    private IAudioEndpointVolume? _endpointVolume;
    private bool _disposed;

    public AudioService()
    {
        try
        {
            _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            _enumerator.RegisterEndpointNotificationCallback(this);
            RefreshDevices();
            HookDefaultVolume();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "AudioService could not be initialized");
        }
    }

    public IReadOnlyList<AudioDeviceInfo> Devices { get; private set; } = Array.Empty<AudioDeviceInfo>();

    public AudioDeviceInfo? DefaultDevice { get; private set; }

    public float Volume
    {
        get
        {
            if (_endpointVolume is null) return 0;
            try
            {
                _endpointVolume.GetMasterVolumeLevelScalar(out float level);
                return level;
            }
            catch { return 0; }
        }
        set
        {
            if (_endpointVolume is null) return;
            try
            {
                float level = Math.Clamp(value, 0f, 1f);
                Guid context = DockHubContext;
                _endpointVolume.SetMasterVolumeLevelScalar(level, ref context);
                RaiseVolumeChanged(fromDockHub: true);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to set volume level");
            }
        }
    }

    public int VolumePercent
    {
        get => (int)Math.Round(Volume * 100f);
        set => Volume = value / 100f;
    }

    public bool IsMuted
    {
        get
        {
            if (_endpointVolume is null) return false;
            try
            {
                _endpointVolume.GetMute(out bool muted);
                return muted;
            }
            catch { return false; }
        }
        set
        {
            if (_endpointVolume is null) return;
            try
            {
                Guid context = DockHubContext;
                _endpointVolume.SetMute(value, ref context);
                RaiseVolumeChanged(fromDockHub: true);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to change mute state");
            }
        }
    }

    public event EventHandler? VolumeChanged;
    public event EventHandler? DevicesChanged;

    /// <summary>Marks the volume changes DockHub makes itself, so they can be told apart from keys and other apps.</summary>
    private static readonly Guid DockHubContext = new("6F1E3C2A-8B4D-4E5F-9A7B-D0C4E2F81A93");

    /// <summary>
    /// The last <see cref="VolumeChanged"/> came from DockHub itself (a slider, the wheel, a device switch) rather than
    /// the volume keys, Windows or another app. Read it inside the event.
    /// </summary>
    public bool LastChangeFromDockHub { get; private set; }

    private void RaiseVolumeChanged(bool fromDockHub)
    {
        LastChangeFromDockHub = fromDockHub;
        VolumeChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ToggleMute() => IsMuted = !IsMuted;

    public void StepVolume(float delta) => Volume += delta;

    public void SetDefaultDevice(string deviceId)
    {
        try
        {
            var policy = (IPolicyConfig)new PolicyConfigComObject();
            policy.SetDefaultEndpoint(deviceId, ERole.eConsole);
            policy.SetDefaultEndpoint(deviceId, ERole.eMultimedia);
            QueueDeviceRefresh(rebindVolume: true);
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Failed to set default audio device: {deviceId}");
        }
    }

    public void CycleNextDevice()
    {
        if (Devices.Count < 2) return;
        int index = -1;
        for (int i = 0; i < Devices.Count; i++)
        {
            if (Devices[i].IsDefault)
            {
                index = i;
                break;
            }
        }
        int nextIndex = (index + 1) % Devices.Count;
        SetDefaultDevice(Devices[nextIndex].Id);
    }

    // ------------------------------------------------------------------ Per-application audio sessions (EarTrumpet style)

    public sealed record AudioSessionInfo(
        uint ProcessId, string DisplayName, string ProcessName,
        float Volume, bool IsMuted, bool IsSystemSounds)
    {
        internal ISimpleAudioVolume? VolumeControl { get; init; }

        /// <summary>The session has an open stream (it may still be silent).</summary>
        public bool IsActive { get; init; }

        /// <summary>The session's current peak level (0-1); the session object also carries its meter.</summary>
        public float ReadPeak()
        {
            try
            {
                return VolumeControl is IAudioMeterInformation meter && meter.GetPeakValue(out float peak) == 0 ? Math.Clamp(peak, 0f, 1f) : 0f;
            }
            catch { return 0f; }
        }
    }

    public List<AudioSessionInfo> GetAudioSessions()
    {
        var result = new List<AudioSessionInfo>();
        if (_defaultDevice is null) return result;

        try
        {
            var iid = typeof(IAudioSessionManager2).GUID;
            if (_defaultDevice.Activate(ref iid, 1 /* CLSCTX_INPROC_SERVER */, IntPtr.Zero, out var obj) != 0 || obj is not IAudioSessionManager2 mgr)
                return result;

            if (mgr.GetSessionEnumerator(out var enumerator) != 0)
            {
                Marshal.ReleaseComObject(mgr);
                return result;
            }

            enumerator.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                if (enumerator.GetSession(i, out var session) != 0) continue;
                bool keepVolumeControl = false;
                ISimpleAudioVolume? vol = null;
                try
                {
                    session.GetState(out var state);
                    if (state == AudioSessionState.Expired) continue;

                    session.GetProcessId(out uint pid);
                    bool isSystem = session.IsSystemSoundsSession() == 0;

                    string displayName = "";
                    session.GetDisplayName(out displayName);

                    string processName = "";
                    if (!isSystem && pid > 0)
                    {
                        try
                        {
                            var proc = System.Diagnostics.Process.GetProcessById((int)pid);
                            processName = proc.ProcessName;
                            if (string.IsNullOrEmpty(displayName))
                                displayName = proc.MainWindowTitle;
                            if (string.IsNullOrEmpty(displayName))
                                displayName = processName;
                        }
                        catch { processName = $"PID {pid}"; }
                    }

                    if (isSystem) displayName = "System Sounds";
                    if (string.IsNullOrWhiteSpace(displayName)) displayName = processName;
                    if (string.IsNullOrWhiteSpace(displayName)) continue;

                    // Get ISimpleAudioVolume
                    if (session is ISimpleAudioVolume sav) vol = sav;

                    float volume = 1f;
                    bool muted = false;
                    if (vol is not null)
                    {
                        vol.GetMasterVolume(out volume);
                        vol.GetMute(out muted);
                    }

                    result.Add(new AudioSessionInfo(pid, displayName, processName, volume, muted, isSystem)
                    {
                        VolumeControl = vol,
                        IsActive = state == AudioSessionState.Active,
                    });
                    keepVolumeControl = true;
                }
                catch { }
                finally
                {
                    // The volume control is the same runtime wrapper as the session (a cast, not a new object):
                    // releasing the session also cut off the kept volume control, and every later SetMasterVolume
                    // failed. A kept session is left to the garbage collector instead.
                    if (!keepVolumeControl)
                    {
                        try { Marshal.ReleaseComObject(session); } catch { }
                    }
                }
            }
            Marshal.ReleaseComObject(enumerator);
            Marshal.ReleaseComObject(mgr);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to enumerate audio sessions");
        }

        return result;
    }

    /// <summary>
    /// Whether an audio session's process belongs to a media player, by its process name appearing in the player's
    /// AppUserModelID ("Spotify" in "Spotify.exe" or "SpotifyAB.SpotifyMusic_...!Spotify", "chrome" in "Chrome").
    /// </summary>
    public static bool BelongsTo(string processName, string appId)
        => processName.Length > 2 && appId.Length > 0 && appId.Contains(processName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A peak meter for the app behind a media player (its audio session), or for the whole output device when the app
    /// has no session of its own. Null when neither can be opened. Dispose it when done.
    /// </summary>
    public AudioPeakMeter? OpenPeakMeter(string appId)
    {
        if (_defaultDevice is null) return null;
        if (appId.Length > 0 && OpenSessionMeter(appId) is { } sessionMeter) return sessionMeter;
        try
        {
            var iid = typeof(IAudioMeterInformation).GUID;
            if (_defaultDevice.Activate(ref iid, 1 /* CLSCTX_INPROC_SERVER */, IntPtr.Zero, out var obj) == 0 && obj is IAudioMeterInformation meter)
                return new AudioPeakMeter(meter);
        }
        catch (Exception ex)
        {
            Log.Debug($"Output peak meter could not be opened: {ex.Message}");
        }
        return null;
    }

    private AudioPeakMeter? OpenSessionMeter(string appId)
    {
        IAudioSessionManager2? mgr = null;
        IAudioSessionEnumerator? enumerator = null;
        try
        {
            var iid = typeof(IAudioSessionManager2).GUID;
            if (_defaultDevice!.Activate(ref iid, 1, IntPtr.Zero, out var obj) != 0 || obj is not IAudioSessionManager2 manager) return null;
            mgr = manager;
            if (mgr.GetSessionEnumerator(out enumerator) != 0) return null;
            enumerator.GetCount(out int count);
            // A session that is playing now wins over one that is only open.
            IAudioMeterInformation? inactive = null;
            for (int i = 0; i < count; i++)
            {
                if (enumerator.GetSession(i, out var session) != 0) continue;
                bool keep = false;
                try
                {
                    session.GetState(out var state);
                    session.GetProcessId(out uint pid);
                    if (state == AudioSessionState.Expired || pid == 0 || session is not IAudioMeterInformation meter) continue;
                    string name;
                    try { name = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; }
                    catch { continue; }
                    if (!BelongsTo(name, appId)) continue;
                    if (state == AudioSessionState.Active)
                    {
                        if (inactive is not null) Marshal.ReleaseComObject(inactive);
                        keep = true;
                        return new AudioPeakMeter(meter);
                    }
                    if (inactive is null)
                    {
                        inactive = meter;
                        keep = true;
                    }
                }
                catch { }
                finally
                {
                    // The meter is the same wrapper as the session: release it only when it is not kept.
                    if (!keep) { try { Marshal.ReleaseComObject(session); } catch { } }
                }
            }
            return inactive is null ? null : new AudioPeakMeter(inactive);
        }
        catch (Exception ex)
        {
            Log.Debug($"Session peak meter could not be opened: {ex.Message}");
            return null;
        }
        finally
        {
            if (enumerator is not null) { try { Marshal.ReleaseComObject(enumerator); } catch { } }
            if (mgr is not null) { try { Marshal.ReleaseComObject(mgr); } catch { } }
        }
    }

    public void SetSessionVolume(AudioSessionInfo session, float volume)
    {
        if (session.VolumeControl is null) return;
        Guid ctx = Guid.Empty;
        session.VolumeControl.SetMasterVolume(Math.Clamp(volume, 0f, 1f), ref ctx);
    }

    public void SetSessionMute(AudioSessionInfo session, bool mute)
    {
        if (session.VolumeControl is null) return;
        Guid ctx = Guid.Empty;
        session.VolumeControl.SetMute(mute, ref ctx);
    }


    private void RefreshDevices()
    {
        if (_enumerator is null) return;

        var list = new List<AudioDeviceInfo>();
        string? defaultId = null;

        try
        {
            if (_enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out var defaultDev) == 0)
            {
                defaultDev.GetId(out defaultId);
                Marshal.ReleaseComObject(defaultDev);
            }
        }
        catch { }

        try
        {
            if (_enumerator.EnumAudioEndpoints(EDataFlow.eRender, DeviceState.Active, out var collection) == 0)
            {
                collection.GetCount(out uint count);
                for (uint i = 0; i < count; i++)
                {
                    if (collection.Item(i, out var dev) == 0)
                    {
                        dev.GetId(out string id);
                        string name = GetDeviceFriendlyName(dev);
                        EndpointFormFactor formFactor = GetDeviceFormFactor(dev);
                        bool isDefault = string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase);

                        var info = new AudioDeviceInfo(id, name, formFactor, isDefault);
                        list.Add(info);
                        if (isDefault) DefaultDevice = info;

                        Marshal.ReleaseComObject(dev);
                    }
                }
                Marshal.ReleaseComObject(collection);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to enumerate audio devices");
        }

        Devices = list;
        Application.Current?.Dispatcher.BeginInvoke(() => DevicesChanged?.Invoke(this, EventArgs.Empty));
    }

    private void HookDefaultVolume()
    {
        if (_enumerator is null) return;

        try
        {
            if (_endpointVolume is not null)
            {
                _endpointVolume.UnregisterControlChangeNotify(this);
                Marshal.ReleaseComObject(_endpointVolume);
                _endpointVolume = null;
            }
            if (_defaultDevice is not null)
            {
                Marshal.ReleaseComObject(_defaultDevice);
                _defaultDevice = null;
            }

            if (_enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out _defaultDevice) == 0 && _defaultDevice is not null)
            {
                var iid = typeof(IAudioEndpointVolume).GUID;
                if (_defaultDevice.Activate(ref iid, 1 /* CLSCTX_INPROC_SERVER */, IntPtr.Zero, out var obj) == 0 && obj is IAudioEndpointVolume epv)
                {
                    _endpointVolume = epv;
                    _endpointVolume.RegisterControlChangeNotify(this);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to hook default volume listener");
        }

        // A new default device, not a change of volume by the user.
        Application.Current?.Dispatcher.BeginInvoke(() => RaiseVolumeChanged(fromDockHub: true));
    }

    private static string GetDeviceFriendlyName(IMMDevice device)
    {
        try
        {
            if (device.OpenPropertyStore(0 /* STGM_READ */, out var store) == 0)
            {
                var key = AudioPropertyKeys.PKEY_Device_FriendlyName;
                if (store.GetValue(ref key, out var pv) == 0 && pv.pwszVal != IntPtr.Zero)
                {
                    string name = Marshal.PtrToStringUni(pv.pwszVal) ?? "";
                    AudioPropertyKeys.PropVariantClear(ref pv);
                    Marshal.ReleaseComObject(store);
                    return string.IsNullOrWhiteSpace(name) ? "Audio Device" : name;
                }
                Marshal.ReleaseComObject(store);
            }
        }
        catch { }
        return "Audio Device";
    }

    private static EndpointFormFactor GetDeviceFormFactor(IMMDevice device)
    {
        try
        {
            if (device.OpenPropertyStore(0 /* STGM_READ */, out var store) == 0)
            {
                var key = AudioPropertyKeys.PKEY_AudioEndpoint_FormFactor;
                if (store.GetValue(ref key, out var pv) == 0)
                {
                    uint formFactor = pv.uintVal;
                    AudioPropertyKeys.PropVariantClear(ref pv);
                    Marshal.ReleaseComObject(store);
                    return (EndpointFormFactor)formFactor;
                }
                Marshal.ReleaseComObject(store);
            }
        }
        catch { }
        return EndpointFormFactor.UnknownFormFactor;
    }

    private int _refreshQueued;
    private int _rebindQueued;

    /// <summary>
    /// Device notifications arrive on audio threads, often several at once (a default change comes once per role).
    /// Calling back into the audio API from them can deadlock, and rebinding from two of them at the same time released
    /// the volume object under the other one, so the volume icon and widget stopped responding. All work moves to the
    /// UI thread and a burst of notifications becomes one pass.
    /// </summary>
    private void QueueDeviceRefresh(bool rebindVolume)
    {
        if (rebindVolume) Interlocked.Exchange(ref _rebindQueued, 1);
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 1) return;

        void Run()
        {
            Interlocked.Exchange(ref _refreshQueued, 0);
            bool rebind = Interlocked.Exchange(ref _rebindQueued, 0) == 1;
            if (_disposed) return;
            RefreshDevices();
            if (rebind) HookDefaultVolume();
        }

        if (Application.Current?.Dispatcher is { } dispatcher)
            dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, Run);
        else
            Run();
    }

    // IMMNotificationClient
    int IMMNotificationClient.OnDeviceStateChanged(string pwstrDeviceId, DeviceState dwNewState)
    {
        // A default device that is unplugged may not get its own default-changed notification.
        QueueDeviceRefresh(rebindVolume: true);
        return 0;
    }

    int IMMNotificationClient.OnDeviceAdded(string pwstrDeviceId)
    {
        QueueDeviceRefresh(rebindVolume: false);
        return 0;
    }

    int IMMNotificationClient.OnDeviceRemoved(string pwstrDeviceId)
    {
        QueueDeviceRefresh(rebindVolume: true);
        return 0;
    }

    int IMMNotificationClient.OnDefaultDeviceChanged(EDataFlow flow, ERole role, string pwstrDefaultDeviceId)
    {
        if (flow == EDataFlow.eRender && (role == ERole.eConsole || role == ERole.eMultimedia))
            QueueDeviceRefresh(rebindVolume: true);
        return 0;
    }

    int IMMNotificationClient.OnPropertyValueChanged(string pwstrDeviceId, PROPERTYKEY key) => 0;

    // IAudioEndpointVolumeCallback
    int IAudioEndpointVolumeCallback.OnNotify(IntPtr pNotify)
    {
        // AUDIO_VOLUME_NOTIFICATION_DATA starts with the event context the change was made with.
        bool ours = false;
        try { ours = pNotify != IntPtr.Zero && Marshal.PtrToStructure<Guid>(pNotify) == DockHubContext; }
        catch { }
        Application.Current?.Dispatcher.BeginInvoke(() => RaiseVolumeChanged(ours));
        return 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (_endpointVolume is not null)
            {
                _endpointVolume.UnregisterControlChangeNotify(this);
                Marshal.ReleaseComObject(_endpointVolume);
                _endpointVolume = null;
            }
            if (_defaultDevice is not null)
            {
                Marshal.ReleaseComObject(_defaultDevice);
                _defaultDevice = null;
            }
            if (_enumerator is not null)
            {
                _enumerator.UnregisterEndpointNotificationCallback(this);
                Marshal.ReleaseComObject(_enumerator);
            }
        }
        catch { }
    }
}

/// <summary>Reads the peak level (0-1) of an audio session or output device. Cheap: no audio is captured.</summary>
public sealed class AudioPeakMeter : IDisposable
{
    private IAudioMeterInformation? _meter;

    internal AudioPeakMeter(IAudioMeterInformation meter) => _meter = meter;

    public float Read()
    {
        if (_meter is null) return 0;
        try { return _meter.GetPeakValue(out float peak) == 0 ? Math.Clamp(peak, 0f, 1f) : 0; }
        catch { return 0; }
    }

    public void Dispose()
    {
        if (_meter is null) return;
        try { Marshal.ReleaseComObject(_meter); } catch { }
        _meter = null;
    }
}
