using System.Diagnostics;
using System.Runtime.InteropServices;
using DockHub.Core.Diagnostics;
using Windows.Devices.Enumeration;
using Windows.Media.Devices;

namespace DockHub.Platform;

/// <summary>
/// The output's volume and the microphone's mute, told when they change (Core Audio's endpoint callbacks on the default
/// devices, moved to the new default when it changes). Callbacks come on Core Audio's threads and are handed to
/// <c>post</c> (the UI thread). Changes DockHub makes itself (<see cref="Volume.Context"/>) are marked as such.
/// </summary>
public sealed class VolumeWatch : IDisposable
{
    private readonly Action<Action> _post;
    private Endpoint? _output, _microphone;
    private bool _disposed;

    public VolumeWatch(Action<Action> post)
    {
        _post = post;
        _output = Endpoint.Open(0 /* render */, 1 /* multimedia */, OnOutput);
        _microphone = Endpoint.Open(1 /* capture */, 0 /* console */, OnMicrophone);
        MicrophoneMuted = _microphone?.Muted;
        try
        {
            MediaDevice.DefaultAudioRenderDeviceChanged += OnDefaultOutputChanged;
            MediaDevice.DefaultAudioCaptureDeviceChanged += OnDefaultMicrophoneChanged;
        }
        catch (Exception e)
        {
            Log.Info("volume watch, default devices: " + e.Message.Split('\n')[0].Trim());
        }
    }

    /// <summary>The output's level or mute changed: true when DockHub changed it.</summary>
    public event Action<bool>? OutputChanged;

    /// <summary>The microphone was muted (true) or unmuted, by a key, a headset or a call app.</summary>
    public event Action<bool>? MicrophoneChanged;

    /// <summary>The microphone's mute now (null without one).</summary>
    public bool? MicrophoneMuted { get; private set; }

    public bool Watching => _output is not null;

    private void OnOutput(Guid context, bool muted, float level) => _post(() =>
    {
        if (!_disposed) OutputChanged?.Invoke(context == Volume.Context);
    });

    private void OnMicrophone(Guid context, bool muted, float level) => _post(() =>
    {
        if (_disposed || MicrophoneMuted == muted) return;
        bool known = MicrophoneMuted is not null;
        MicrophoneMuted = muted;
        if (known) MicrophoneChanged?.Invoke(muted);
    });

    private void OnDefaultOutputChanged(object? sender, DefaultAudioRenderDeviceChangedEventArgs args)
    {
        if (args.Role != AudioDeviceRole.Default) return;
        _post(() =>
        {
            if (_disposed) return;
            _output?.Dispose();
            _output = Endpoint.Open(0, 1, OnOutput);
        });
    }

    private void OnDefaultMicrophoneChanged(object? sender, DefaultAudioCaptureDeviceChangedEventArgs args)
    {
        if (args.Role != AudioDeviceRole.Default) return;
        _post(() =>
        {
            if (_disposed) return;
            _microphone?.Dispose();
            _microphone = Endpoint.Open(1, 0, OnMicrophone);
            // Another microphone is not a mute change.
            MicrophoneMuted = _microphone?.Muted;
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            MediaDevice.DefaultAudioRenderDeviceChanged -= OnDefaultOutputChanged;
            MediaDevice.DefaultAudioCaptureDeviceChanged -= OnDefaultMicrophoneChanged;
        }
        catch (Exception)
        {
            // Closing as the app ends.
        }
        _output?.Dispose();
        _microphone?.Dispose();
        _output = _microphone = null;
    }

    /// <summary>One device's endpoint volume with DockHub's callback registered on it.</summary>
    private sealed class Endpoint : IDisposable
    {
        private readonly CoreAudio.IAudioEndpointVolume _volume;
        private readonly Callback _callback;
        private nint _registered;

        private Endpoint(CoreAudio.IAudioEndpointVolume volume, Callback callback)
        {
            _volume = volume;
            _callback = callback;
        }

        public bool Muted => _volume.GetMute(out bool muted) == 0 && muted;

        public static Endpoint? Open(int flow, int role, Action<Guid, bool, float> changed)
        {
            if (CoreAudio.Activate<CoreAudio.IAudioEndpointVolume>(flow, role) is not { } volume) return null;
            var endpoint = new Endpoint(volume, new Callback(changed));
            try
            {
                nint pointer = Marshal.GetComInterfaceForObject(endpoint._callback, typeof(CoreAudio.IAudioEndpointVolumeCallback));
                if (volume.RegisterControlChangeNotify(pointer) == 0) endpoint._registered = pointer;
                else Marshal.Release(pointer);
            }
            catch (Exception e)
            {
                Log.Info("volume watch: " + e.Message.Split('\n')[0].Trim());
            }
            return endpoint;
        }

        public void Dispose()
        {
            try
            {
                if (_registered != 0)
                {
                    _volume.UnregisterControlChangeNotify(_registered);
                    Marshal.Release(_registered);
                    _registered = 0;
                }
                Marshal.ReleaseComObject(_volume);
            }
            catch (Exception e)
            {
                Log.Info("volume watch, release: " + e.Message.Split('\n')[0].Trim());
            }
        }
    }

    /// <summary>Core Audio calls this on its own thread with AUDIO_VOLUME_NOTIFICATION_DATA: the context, the mute, the level.</summary>
    [ComVisible(true)]
    private sealed class Callback(Action<Guid, bool, float> changed) : CoreAudio.IAudioEndpointVolumeCallback
    {
        public int OnNotify(nint data)
        {
            if (data == 0) return 0;
            try
            {
                var context = Marshal.PtrToStructure<Guid>(data);
                bool muted = Marshal.ReadInt32(data, 16) != 0;
                float level = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(data, 20));
                changed(context, muted, level);
            }
            catch (Exception e)
            {
                Log.Info("volume callback: " + e.Message.Split('\n')[0].Trim());
            }
            return 0;
        }
    }
}

/// <summary>
/// One app's sound in Windows' volume mixer, for the side indicator's mixer: its name, its level and mute, and its live
/// peak. Holds the session until disposed.
/// </summary>
public sealed class AudioApp : IDisposable
{
    private CoreAudio.IAudioSessionControl2? _control;

    internal AudioApp(CoreAudio.IAudioSessionControl2 control, uint processId, string name, string? path, bool system, bool active)
    {
        _control = control;
        ProcessId = processId;
        Name = name;
        Path = path;
        IsSystemSounds = system;
        IsActive = active;
    }

    public uint ProcessId { get; }

    /// <summary>The program's description ("Spotify", "Google Chrome"), else its process name; empty for the system sounds.</summary>
    public string Name { get; }

    /// <summary>The program's file, for its icon (null when Windows does not say).</summary>
    public string? Path { get; }

    public bool IsSystemSounds { get; }

    /// <summary>Making sound now or ready to (Windows' "active" session).</summary>
    public bool IsActive { get; }

    public float Volume => _control is CoreAudio.ISimpleAudioVolume volume && volume.GetMasterVolume(out float level) == 0 ? level : 0;

    public bool Muted => _control is CoreAudio.ISimpleAudioVolume volume && volume.GetMute(out bool muted) == 0 && muted;

    /// <summary>The loudest sample since the last look, 0 to 1.</summary>
    public float Peak()
    {
        try
        {
            return _control is CoreAudio.IAudioMeterInformation meter && meter.GetPeakValue(out float peak) == 0 ? peak : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    public void SetVolume(float level)
    {
        if (_control is not CoreAudio.ISimpleAudioVolume volume) return;
        var context = Platform.Volume.Context;
        volume.SetMasterVolume(Math.Clamp(level, 0f, 1f), ref context);
    }

    public void SetMuted(bool muted)
    {
        if (_control is not CoreAudio.ISimpleAudioVolume volume) return;
        var context = Platform.Volume.Context;
        volume.SetMute(muted, ref context);
    }

    public void Dispose()
    {
        if (_control is null) return;
        Marshal.ReleaseComObject(_control);
        _control = null;
    }

    /// <summary>The apps with sound on the default output now (expired sessions left out); dispose each.</summary>
    public static List<AudioApp> List()
    {
        var found = new List<AudioApp>();
        var manager = CoreAudio.Activate<CoreAudio.IAudioSessionManager2>();
        if (manager is null) return found;
        CoreAudio.IAudioSessionEnumerator? sessions = null;
        try
        {
            if (manager.GetSessionEnumerator(out sessions) != 0 || sessions is null) return found;
            sessions.GetCount(out int count);
            var seen = new HashSet<uint>();
            for (int i = 0; i < count; i++)
            {
                if (sessions.GetSession(i, out var session) != 0 || session is null) continue;
                bool keep = false;
                try
                {
                    if (session.GetState(out int state) != 0 || state == 2 /* expired */) continue;
                    bool system = session.IsSystemSoundsSession() == 0;
                    session.GetProcessId(out uint pid);
                    // One row per program: a browser can hold several sessions; the first stands for them.
                    if (!system && (pid == 0 || !seen.Add(pid))) continue;
                    var (name, path) = system ? ("", null) : Describe(pid, session);
                    if (!system && name.Length == 0) continue;
                    found.Add(new AudioApp(session, pid, name, path, system, state == 1));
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
            Log.Warn("audio apps: " + e.Message);
        }
        finally
        {
            if (sessions is not null) Marshal.ReleaseComObject(sessions);
            Marshal.ReleaseComObject(manager);
        }
        return found;
    }

    private static readonly Dictionary<uint, (string Name, string? Path)> Known = [];

    /// <summary>The program's name as Windows describes it, read once per process.</summary>
    private static (string Name, string? Path) Describe(uint pid, CoreAudio.IAudioSessionControl2 session)
    {
        if (Known.TryGetValue(pid, out var known)) return known;
        string name = session.GetDisplayName(out string display) == 0 && !display.StartsWith('@') ? display : "";
        string? path = null;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            try
            {
                path = process.MainModule?.FileName;
                if (path is not null && FileVersionInfo.GetVersionInfo(path).FileDescription is { Length: > 0 } description)
                    name = description.Trim();
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                // An elevated or protected process: its name will do.
            }
            if (name.Length == 0) name = process.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return ("", null);
        }
        if (Known.Count > 200) Known.Clear();
        known = (name, path);
        Known[pid] = known;
        return known;
    }
}

/// <summary>The audio outputs and the choice of the default one (as Windows' Sound settings make it).</summary>
public static class AudioOutputs
{
    private const string FormFactorProperty = "{1da5d803-d492-4edd-8c23-e0c0ffee7f0e} 0";

    public sealed record Output(string Id, string Name, bool Headphones, bool Default);

    /// <summary>The outputs that are on now, the default one marked.</summary>
    public static async Task<IReadOnlyList<Output>> ListAsync()
    {
        try
        {
            string current = MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Default) ?? "";
            var devices = await DeviceInformation.FindAllAsync(MediaDevice.GetAudioRenderSelector(), new[] { FormFactorProperty });
            return devices
                .Select(d => new Output(d.Id, d.Name,
                    d.Properties.TryGetValue(FormFactorProperty, out var form) && form is uint f && f is 3 or 5,
                    string.Equals(d.Id, current, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }
        catch (Exception e)
        {
            Log.Info("audio outputs: " + e.Message.Split('\n')[0].Trim());
            return [];
        }
    }

    /// <summary>The default output now, or null without one.</summary>
    public static async Task<Output?> DefaultAsync() => (await ListAsync()).FirstOrDefault(o => o.Default);

    /// <summary>Makes an output the default for sounds and media (its WinRT id, as <see cref="ListAsync"/> gives it).</summary>
    public static bool SetDefault(string id)
    {
        string endpoint = Core.Media.SideIndicatorRules.EndpointId(id);
        try
        {
            var policy = (CoreAudio.IPolicyConfig)new CoreAudio.PolicyConfigClient();
            try
            {
                bool ok = policy.SetDefaultEndpoint(endpoint, 0 /* console */) == 0;
                ok &= policy.SetDefaultEndpoint(endpoint, 1 /* multimedia */) == 0;
                return ok;
            }
            finally
            {
                Marshal.ReleaseComObject(policy);
            }
        }
        catch (Exception e)
        {
            Log.Warn("default output: " + e.Message.Split('\n')[0].Trim());
            return false;
        }
    }
}

/// <summary>
/// Windows' own volume indicator (the "NativeHWNDHost" window with a DirectUI child), kept minimized while DockHub's
/// stands in for it, and brought back when that ends or DockHub closes. Some Windows 11 versions draw it elsewhere and
/// cannot be hidden this way: then nothing is found and nothing changes.
/// </summary>
public static class VolumeOsd
{
    private const int SW_MINIMIZE = 6, SW_RESTORE = 9;
    private static nint _host;
    private static bool _hidden;

    /// <summary>Whether it was found (measurement).</summary>
    public static bool Found => Find() != 0;

    public static void Hide()
    {
        try
        {
            if (_hidden && _host != 0 && IsWindow(_host) && IsIconic(_host)) return;
            nint host = Find();
            if (host == 0) return;
            ShowWindow(host, SW_MINIMIZE);
            _host = host;
            if (!_hidden) Log.Info("Windows' volume indicator hidden");
            _hidden = true;
        }
        catch (Exception e)
        {
            Log.Info("Windows' volume indicator not hidden: " + e.Message);
        }
    }

    /// <summary>Brings it back; with <paramref name="evenIfNotHiddenHere"/> also after an earlier run that could not.</summary>
    public static void Restore(bool evenIfNotHiddenHere = false)
    {
        if (!_hidden && !evenIfNotHiddenHere) return;
        try
        {
            nint host = _host != 0 && IsWindow(_host) ? _host : Find();
            if (host != 0 && IsIconic(host))
            {
                ShowWindow(host, SW_RESTORE);
                Log.Info("Windows' volume indicator restored");
            }
        }
        catch (Exception e)
        {
            Log.Info("Windows' volume indicator not restored: " + e.Message);
        }
        _hidden = false;
        _host = 0;
    }

    private static nint Find()
    {
        nint host = 0;
        while ((host = FindWindowEx(0, host, "NativeHWNDHost", "")) != 0)
            if (FindWindowEx(host, 0, "DirectUIHWND", "") != 0) return host;
        return 0;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint after, string? className, string? title);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hwnd, int command);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hwnd);
}
