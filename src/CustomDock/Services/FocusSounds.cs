using System.Windows.Threading;
using CustomDock.Core;
using NAudio.Wave;

namespace CustomDock.Services;

/// <summary>
/// Plays the focus sound (<see cref="FocusSoundSynth"/>): with every focus, unless the user only wants it by hand, and
/// not over music that already plays. It fades in, follows the volume setting, and fades out when focus ends. Runs on
/// the UI thread; the sound itself is made on waveOut's thread.
/// </summary>
public static class FocusSounds
{
    private static readonly TimeSpan FadeIn = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan FadeOut = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan SwitchFade = TimeSpan.FromMilliseconds(500);

    private static Player? s_player;
    private static bool s_started, s_withFocus;

    private static AppConfig Config => AppServices.Config;

    /// <summary>The sound that plays now; None when quiet (or fading out).</summary>
    public static FocusSound Playing => s_player is { Stopping: false } player ? player.Kind : FocusSound.None;

    public static event Action? Changed;

    /// <summary>The sounds, in the order the pickers list them.</summary>
    public static IReadOnlyList<FocusSound> All { get; } = new[] { FocusSound.WhiteNoise, FocusSound.Rain, FocusSound.Cafe, FocusSound.Forest };

    public static string Name(FocusSound sound) => sound switch
    {
        FocusSound.WhiteNoise => L.T("White noise"),
        FocusSound.Rain => L.T("Rain"),
        FocusSound.Cafe => L.T("Café"),
        FocusSound.Forest => L.T("Forest"),
        _ => L.T("No sound"),
    };

    /// <summary>A picture for each sound, drawn in Segoe UI Emoji (the icon font has no rain or trees).</summary>
    public static string Emoji(FocusSound sound) => sound switch
    {
        FocusSound.WhiteNoise => "\u3030",
        FocusSound.Rain => "\U0001F327",
        FocusSound.Cafe => "\u2615",
        FocusSound.Forest => "\U0001F332",
        _ => "\U0001F507",
    };

    /// <summary>The sound button's glyph in the icon font (a music note).</summary>
    public const string ButtonGlyph = "\uE8D6";

    /// <summary>A volume of 0 to 100 as a gain, on a curve that sounds even.</summary>
    public static float Gain(int volume) => (float)Math.Pow(Math.Clamp(volume, 0, 100) / 100.0, 1.7);

    /// <summary>Called once the shell runs.</summary>
    public static void Start()
    {
        if (s_started) return;
        s_started = true;
        FocusMode.Changed += OnFocusChanged;
        Config.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(AppConfig.FocusSoundVolume):
                    s_player?.FadeTo(Gain(Config.FocusSoundLevel), TimeSpan.FromMilliseconds(150));
                    break;
                case nameof(AppConfig.FocusSound) when Playing != FocusSound.None && Playing != Config.FocusSound:
                    if (Config.FocusSound == FocusSound.None) Stop();
                    else Switch(Config.FocusSound);
                    break;
            }
        };
        if (FocusMode.Active) OnFocusChanged();
    }

    /// <summary>Plays <paramref name="sound"/> (by hand: it keeps playing after focus ends) and remembers it.</summary>
    public static void Play(FocusSound sound)
    {
        if (sound == FocusSound.None)
        {
            Stop();
            return;
        }
        s_withFocus = false;
        if (Config.FocusSound != sound) Config.FocusSound = sound;
        if (Playing != sound) Switch(sound);
    }

    /// <summary>The notch's and the control center's sound button: plays the chosen sound, or stops it.</summary>
    public static void Toggle()
    {
        if (Playing != FocusSound.None) Stop();
        else Play(Config.FocusSound == FocusSound.None ? FocusSound.Rain : Config.FocusSound);
    }

    public static void Stop() => Stop(SwitchFade + SwitchFade);

    /// <summary>DockHub exits: silence at once.</summary>
    public static void StopNow()
    {
        s_player?.DisposeNow();
        s_player = null;
    }

    private static void OnFocusChanged()
    {
        if (FocusMode.Active)
        {
            if (Config.FocusSoundManual || Config.FocusSound == FocusSound.None || Playing != FocusSound.None) return;
            if (MusicPlays())
            {
                Log.Info("Focus sound waits: music is playing");
                return;
            }
            Switch(Config.FocusSound, FadeIn);
            s_withFocus = true;
        }
        else if (s_withFocus)
        {
            s_withFocus = false;
            Stop(FadeOut);
        }
    }

    private static bool MusicPlays()
    {
        try
        {
            return AppServices.Media.Current is { HasSession: true, IsPlaying: true };
        }
        catch
        {
            return false;
        }
    }

    private static void Switch(FocusSound sound, TimeSpan? fade = null)
    {
        s_player?.Stop(SwitchFade);
        s_player = Player.TryStart(sound, Gain(Config.FocusSoundLevel), fade ?? SwitchFade, OnPlayerEnded);
        Changed?.Invoke();
    }

    private static void Stop(TimeSpan fade)
    {
        if (s_player is null) return;
        s_player.Stop(fade);
        s_player = null;
        s_withFocus = false;
        Changed?.Invoke();
    }

    // The audio device went away (unplugged, or the driver stopped).
    private static void OnPlayerEnded(Player player)
    {
        if (s_player != player) return;
        s_player = null;
        Changed?.Invoke();
    }

    /// <summary>One sound on one waveOut device, with its own fade.</summary>
    private sealed class Player : ISampleProvider
    {
        private readonly FocusSoundSynth _synth;
        private readonly WaveOut _output = new() { BufferMilliseconds = 100, NumberOfBuffers = 3 };
        private readonly Action<Player> _ended;
        private readonly DispatcherTimer _disposeTimer = new(DispatcherPriority.Background);
        private float _gain, _target, _step;
        private readonly object _lock = new();

        public FocusSound Kind { get; }
        public bool Stopping { get; private set; }
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(44100, FocusSoundSynth.Channels);

        private Player(FocusSound kind, Action<Player> ended)
        {
            Kind = kind;
            _ended = ended;
            _synth = new FocusSoundSynth(kind, 44100, Environment.TickCount);
            _disposeTimer.Tick += (_, _) => Dispose();
        }

        public static Player? TryStart(FocusSound kind, float gain, TimeSpan fade, Action<Player> ended)
        {
            var player = new Player(kind, ended);
            try
            {
                player._output.Init(new NAudio.Wave.SampleProviders.SampleToWaveProvider16(player));
                player._output.PlaybackStopped += (_, e) =>
                {
                    if (e.Exception is { } ex) Log.Warn($"Focus sound stopped: {ex.Message}");
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                    {
                        if (!player.Stopping) ended(player);
                        player.Dispose();
                    });
                };
                player.FadeTo(gain, fade);
                player._output.Play();
                Log.Info($"Focus sound: {kind}");
                return player;
            }
            catch (Exception ex)
            {
                Log.Warn($"Focus sound could not play: {ex.Message}");
                player.Dispose();
                return null;
            }
        }

        public void FadeTo(float target, TimeSpan duration)
        {
            lock (_lock)
            {
                _target = target;
                double samples = Math.Max(1, duration.TotalSeconds * WaveFormat.SampleRate);
                _step = (float)(Math.Abs(target - _gain) / samples);
                if (_step == 0) _step = 1;
            }
        }

        public void Stop(TimeSpan fade)
        {
            if (Stopping) return;
            Stopping = true;
            FadeTo(0, fade);
            _disposeTimer.Interval = fade + TimeSpan.FromMilliseconds(400);
            _disposeTimer.Start();
        }

        public int Read(Span<float> buffer)
        {
            _synth.Read(buffer);
            float gain, target, step;
            lock (_lock)
            {
                gain = _gain;
                target = _target;
                step = _step;
            }
            for (int i = 0; i < buffer.Length; i += FocusSoundSynth.Channels)
            {
                if (gain < target) gain = Math.Min(target, gain + step);
                else if (gain > target) gain = Math.Max(target, gain - step);
                buffer[i] *= gain;
                if (i + 1 < buffer.Length) buffer[i + 1] *= gain;
            }
            lock (_lock) _gain = gain;
            return buffer.Length;
        }

        private bool _disposed;

        public void DisposeNow()
        {
            Stopping = true;
            Dispose();
        }

        private void Dispose()
        {
            _disposeTimer.Stop();
            if (_disposed) return;
            _disposed = true;
            try
            {
                _output.Stop();
                _output.Dispose();
            }
            catch (Exception ex)
            {
                Log.Warn($"Focus sound: {ex.Message}");
            }
        }
    }
}
