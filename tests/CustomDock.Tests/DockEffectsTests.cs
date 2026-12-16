using CustomDock.Core;
using Xunit;

namespace CustomDock.Tests;

/// <summary>Mirrors macos/Tests/DockHubCoreTests/DockEffectsTests.swift (the same sample values on both).</summary>
public class DockEffectsTests
{
    [Fact]
    public void Magnification_falls_off_towards_the_neighbours()
    {
        Assert.Equal(1.16, DockMagnification.Scale(0, 48, 0.16), 6);
        double near = DockMagnification.Scale(48, 48, 0.16);
        Assert.True(near is > 1 and < 1.16);
        Assert.Equal(1, DockMagnification.Scale(48 * 1.7, 48, 0.16));
        Assert.Equal(1, DockMagnification.Scale(500, 48, 0.16));
        Assert.Equal(DockMagnification.Scale(-20, 48, 0.3), DockMagnification.Scale(20, 48, 0.3));
        Assert.Equal(1, DockMagnification.Scale(0, 48, 0));
    }

    [Fact]
    public void Magnification_is_off_with_reduced_motion_and_clamped()
    {
        Assert.Equal(0.16, DockMagnification.Effective(16, reducedMotion: false), 6);
        Assert.Equal(0, DockMagnification.Effective(16, reducedMotion: true));
        Assert.Equal(40, DockMagnification.Clamp(80));
        Assert.Equal(0, DockMagnification.Clamp(-5));
        Assert.Equal(DockMagnification.DefaultPercent, DockMagnification.Clamp(double.NaN));
    }

    [Theory]
    [InlineData(DockSound.Launch, 4851, 3538, -2780)]
    [InlineData(DockSound.Add, 6174, 80, -617)]
    [InlineData(DockSound.Remove, 7056, -2799, -4039)]
    [InlineData(DockSound.Open, 1323, -2809, 618)]
    public void Sounds_are_the_same_on_every_platform(DockSound sound, int count, int at100, int at1000)
    {
        var samples = DockSoundSynth.Samples(sound);
        Assert.Equal(count, samples.Length);
        Assert.Equal(0, samples[0]);
        Assert.InRange(samples[100], at100 - 1, at100 + 1);
        Assert.InRange(samples[1000], at1000 - 1, at1000 + 1);
        // Soft: never above a quarter of full scale, and silent at the end (no click).
        Assert.True(samples.Max(s => Math.Abs((int)s)) < short.MaxValue / 4);
        Assert.InRange((int)samples[^1], -60, 60);
    }

    [Fact]
    public void Wav_has_a_valid_header()
    {
        var wav = DockSoundSynth.Wav(DockSound.Open);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal(wav.Length - 8, BitConverter.ToInt32(wav, 4));
        Assert.Equal(44100, BitConverter.ToInt32(wav, 24));
        Assert.Equal(1323 * 2, BitConverter.ToInt32(wav, 40));
        Assert.Equal(44 + 1323 * 2, wav.Length);
    }
}
