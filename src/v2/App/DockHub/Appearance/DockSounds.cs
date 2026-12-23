using DockHub.Core.Appearance;
using DockHub.Core.Diagnostics;
using DockHub.Platform;

namespace DockHub.Appearance;

/// <summary>1.x's short dock sounds: off by default, never during focus, one at a time.</summary>
internal static class DockSounds
{
    private static long _played;

    public static void Play(AppHost host, DockSound sound)
    {
        if (!host.Shared.DockSounds || host.FocusIfStarted is { Active: true }) return;
        // Several items at once make one sound, not a burst.
        if (Environment.TickCount64 - _played < 120) return;
        _played = Environment.TickCount64;
        Preview(sound);
    }

    /// <summary>Plays it whatever the setting says (the settings page's button).</summary>
    public static bool Preview(DockSound sound)
    {
        try
        {
            return ShortSound.Play(sound.ToString(), () => DockSoundSynth.Wav(sound));
        }
        catch (Exception e)
        {
            Log.Warn("dock sound: " + e.Message);
            return false;
        }
    }
}
