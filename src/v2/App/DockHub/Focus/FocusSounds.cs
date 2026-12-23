using DockHub.Core.Diagnostics;
using DockHub.Core.Focus;
using DockHub.Platform;

namespace DockHub.Focus;

/// <summary>
/// 1.x's focus sounds, made as they play: with every focus unless they are only wanted by hand, and not over music
/// that already plays. UI thread; the sound is made on its own.
/// </summary>
internal sealed class FocusSounds
{
    private static readonly TimeSpan FadeIn = TimeSpan.FromSeconds(3), FadeOut = TimeSpan.FromSeconds(4), Switch = TimeSpan.FromMilliseconds(500);

    private readonly AppHost _host;
    private readonly FocusMode _focus;
    private SoundStream? _stream;
    private bool _withFocus, _was;

    public FocusSounds(AppHost host, FocusMode focus)
    {
        _host = host;
        _focus = focus;
        focus.Changed += OnFocusChanged;
    }

    /// <summary>The sound that plays now; None when quiet.</summary>
    public FocusSound Playing { get; private set; }

    public event Action? Changed;

    public static IReadOnlyList<FocusSound> All { get; } = new[] { FocusSound.WhiteNoise, FocusSound.Rain, FocusSound.Cafe, FocusSound.Forest };

    public static string Name(FocusSound sound) => Strings.L(sound switch
    {
        FocusSound.WhiteNoise => "White noise",
        FocusSound.Rain => "Rain",
        FocusSound.Cafe => "Café",
        FocusSound.Forest => "Forest",
        _ => "No sound",
    });

    private float Gain => (float)Math.Pow(_host.Shared.FocusSoundVolume / 100.0, 1.7);

    /// <summary>By hand: it keeps playing after focus ends.</summary>
    public void Play(FocusSound sound)
    {
        _withFocus = false;
        if (sound == FocusSound.None) Stop(Switch);
        else if (sound != Playing) Start(sound, Switch);
    }

    public void Toggle()
    {
        if (Playing != FocusSound.None) Play(FocusSound.None);
        else Play(_host.Shared.FocusSound == FocusSound.None ? FocusSound.Rain : _host.Shared.FocusSound);
    }

    public void OnSettingChanged(string name)
    {
        if (Playing == FocusSound.None) return;
        if (name == "focusSoundVolume") _stream?.FadeTo(Gain, TimeSpan.FromMilliseconds(150));
        else if (_host.Shared.FocusSound == FocusSound.None) Stop(Switch);
        else if (_host.Shared.FocusSound != Playing) Start(_host.Shared.FocusSound, Switch);
    }

    private void OnFocusChanged()
    {
        if (_focus.Active == _was) return;
        _was = _focus.Active;
        if (_was)
        {
            if (_host.Shared.FocusSoundManual || _host.Shared.FocusSound == FocusSound.None || Playing != FocusSound.None) return;
            if (_host.Media?.Current is { HasSession: true, Playing: true })
            {
                Log.Info("focus sound waits: music is playing");
                return;
            }
            Start(_host.Shared.FocusSound, FadeIn);
            _withFocus = true;
        }
        else if (_withFocus)
        {
            _withFocus = false;
            Stop(FadeOut);
        }
    }

    private void Start(FocusSound sound, TimeSpan fade)
    {
        _stream?.Stop(Switch);
        var synth = new FocusSoundSynth(sound, SoundStream.Rate, Environment.TickCount);
        SoundStream? made = null;
        made = new SoundStream(buffer => synth.Read(buffer), () => _host.Ui.TryEnqueue(() =>
        {
            if (!ReferenceEquals(_stream, made)) return;
            _stream = null;
            Playing = FocusSound.None;
            Changed?.Invoke();
        }));
        _stream = made;
        Playing = sound;
        made.Start(Gain, fade);
        Changed?.Invoke();
    }

    private void Stop(TimeSpan fade)
    {
        if (_stream is null) return;
        _stream.Stop(fade);
        _stream = null;
        Playing = FocusSound.None;
        Changed?.Invoke();
    }

    public void StopNow()
    {
        _stream?.Dispose();
        _stream = null;
        Playing = FocusSound.None;
    }
}
