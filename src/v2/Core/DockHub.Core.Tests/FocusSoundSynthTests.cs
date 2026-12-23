using DockHub.Core.Automations;
using DockHub.Core.Focus;
using DockHub.Core.Scenes;
using DockHub.Core.Settings;
using DockHub.Core.Windowing;

namespace DockHub.Core.Tests;

public class FocusSoundSynthTests
{
    private static float[] Render(FocusSound kind, double seconds, int seed = 7)
    {
        var synth = new FocusSoundSynth(kind, 44100, seed);
        var buffer = new float[(int)(44100 * seconds) * 2];
        // In blocks, as the audio device asks for them.
        for (int offset = 0; offset < buffer.Length; offset += 4410 * 2)
            synth.Read(buffer, offset, Math.Min(4410 * 2, buffer.Length - offset));
        return buffer;
    }

    private static double Rms(float[] samples) => Math.Sqrt(samples.Average(s => (double)s * s));

    [Theory]
    [InlineData(FocusSound.WhiteNoise)]
    [InlineData(FocusSound.Rain)]
    [InlineData(FocusSound.Cafe)]
    [InlineData(FocusSound.Forest)]
    public void Every_sound_is_audible_and_never_clips(FocusSound kind)
    {
        var samples = Render(kind, 20);
        Assert.All(samples, s => Assert.True(float.IsFinite(s) && Math.Abs(s) <= 1));
        double rms = Rms(samples);
        Assert.InRange(rms, 0.02, 0.3);
        Assert.True(samples.Count(s => Math.Abs(s) >= 0.999f) < samples.Length / 10000, "clips too often");
    }

    [Fact]
    public void Each_channel_has_its_own_sound()
    {
        var samples = Render(FocusSound.Rain, 2);
        Assert.Contains(Enumerable.Range(0, samples.Length / 2), i => samples[2 * i] != samples[2 * i + 1]);
    }

    [Fact]
    public void None_is_silent_and_a_seed_repeats()
    {
        Assert.All(Render(FocusSound.None, 1), s => Assert.Equal(0, s));
        Assert.Equal(Render(FocusSound.Forest, 3, seed: 3), Render(FocusSound.Forest, 3, seed: 3));
    }
}
