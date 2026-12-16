using CustomDock.Core;
using NAudio.Wave;

namespace CustomDock.Services;

/// <summary>
/// The dock's short sounds (<see cref="DockSoundSynth"/>): only when Settings › Dock › Sounds is on (off by default),
/// never while focus mode is on, at most one at a time.
/// </summary>
public static class DockSounds
{
    private static readonly Dictionary<DockSound, byte[]> s_cache = new();
    private static WaveOut? s_output;
    private static DateTime s_lastPlayed;

    public static void Play(DockSound sound)
    {
        if (!AppServices.Config.DockSounds || FocusMode.Active) return;
        // Several items added at once (a profile, an import) make one sound, not a burst.
        if (DateTime.UtcNow - s_lastPlayed < TimeSpan.FromMilliseconds(120)) return;
        s_lastPlayed = DateTime.UtcNow;
        Preview(sound);
    }

    /// <summary>Plays the sound whatever the setting says (the settings page's preview).</summary>
    public static void Preview(DockSound sound)
    {
        try
        {
            if (!s_cache.TryGetValue(sound, out var wav)) s_cache[sound] = wav = DockSoundSynth.Wav(sound);
            s_output?.Dispose();
            var reader = new WaveFileReader(new MemoryStream(wav));
            var output = new WaveOut { BufferMilliseconds = 60, NumberOfBuffers = 2 };
            output.Init(reader);
            output.PlaybackStopped += (_, _) =>
            {
                reader.Dispose();
                if (ReferenceEquals(s_output, output)) s_output = null;
                output.Dispose();
            };
            s_output = output;
            output.Play();
        }
        catch (Exception ex)
        {
            Log.Warn($"Dock sound could not play: {ex.Message}");
        }
    }
}
