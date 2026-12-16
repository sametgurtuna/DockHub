namespace CustomDock.Core;

/// <summary>
/// The dock's hover magnification: the icon under the pointer grows the most and its neighbours less, like a wave.
/// Mirrors macos/Sources/DockHubCore/DockEffects.swift.
/// </summary>
public static class DockMagnification
{
    public const double DefaultPercent = 16;
    public const double MaxPercent = 40;

    /// <summary>How far the wave reaches, in item sizes from the pointer.</summary>
    public const double Reach = 1.7;

    public static double Clamp(double percent) => double.IsNaN(percent) ? DefaultPercent : Math.Clamp(Math.Round(percent), 0, MaxPercent);

    /// <summary>The growth actually used: none with reduced motion or animations off.</summary>
    public static double Effective(double percent, bool reducedMotion) => reducedMotion ? 0 : Clamp(percent) / 100;

    /// <summary>The scale of an item whose centre is <paramref name="distance"/> from the pointer (quadratic falloff).</summary>
    public static double Scale(double distance, double itemSize, double amount)
    {
        if (amount <= 0 || itemSize <= 0) return 1;
        double closeness = Math.Clamp(1 - Math.Abs(distance) / (itemSize * Reach), 0, 1);
        return 1 + amount * closeness * closeness;
    }
}

public enum DockSound { Launch, Add, Remove, Open }

/// <summary>
/// The dock's short sounds, made in code (no sound files, nothing to license): soft sine tones with a quick attack and
/// an exponential fade, as 16-bit mono PCM. Mirrors DockSoundSynth in macos/Sources/DockHubCore/DockEffects.swift.
/// </summary>
public static class DockSoundSynth
{
    public const int SampleRate = 44100;
    private const double Volume = 0.22;

    /// <summary>One tone: frequency glides from <c>From</c> to <c>To</c> over its length.</summary>
    private readonly record struct Tone(double Start, double Length, double From, double To, double Decay);

    private static Tone[] Tones(DockSound sound) => sound switch
    {
        // A small rising pop when an app opens.
        DockSound.Launch => new[] { new Tone(0, 0.11, 520, 880, 0.035) },
        // Two quick notes going up when something lands on the dock.
        DockSound.Add => new[] { new Tone(0, 0.06, 660, 660, 0.025), new Tone(0.05, 0.09, 990, 990, 0.035) },
        // A falling glide when something leaves the dock.
        DockSound.Remove => new[] { new Tone(0, 0.16, 720, 300, 0.06) },
        // A tiny tick when a panel opens.
        _ => new[] { new Tone(0, 0.03, 1250, 1250, 0.01) },
    };

    public static double Duration(DockSound sound) => Tones(sound).Max(t => t.Start + t.Length);

    public static short[] Samples(DockSound sound)
    {
        var tones = Tones(sound);
        int count = (int)Math.Round(Duration(sound) * SampleRate, MidpointRounding.AwayFromZero);
        var mix = new double[count];
        foreach (var tone in tones)
        {
            int start = (int)Math.Round(tone.Start * SampleRate, MidpointRounding.AwayFromZero);
            int length = (int)Math.Round(tone.Length * SampleRate, MidpointRounding.AwayFromZero);
            double phase = 0;
            for (int i = 0; i < length && start + i < count; i++)
            {
                double t = (double)i / SampleRate;
                double frequency = tone.From + (tone.To - tone.From) * (i / (double)length);
                double attack = Math.Min(1, t / 0.004);
                // The last 5 ms fade to silence so a tone never ends with a click.
                double release = Math.Min(1, (length - i) / (0.005 * SampleRate));
                mix[start + i] += Math.Sin(phase) * attack * release * Math.Exp(-t / tone.Decay);
                phase += 2 * Math.PI * frequency / SampleRate;
            }
        }
        var samples = new short[count];
        for (int i = 0; i < count; i++)
            samples[i] = (short)Math.Round(Math.Clamp(mix[i] * Volume, -1, 1) * short.MaxValue, MidpointRounding.AwayFromZero);
        return samples;
    }

    /// <summary>The sound as a WAV file in memory.</summary>
    public static byte[] Wav(DockSound sound)
    {
        var samples = Samples(sound);
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        int data = samples.Length * 2;
        w.Write("RIFF"u8);
        w.Write(36 + data);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(16);
        w.Write((short)1);          // PCM
        w.Write((short)1);          // mono
        w.Write(SampleRate);
        w.Write(SampleRate * 2);    // bytes per second
        w.Write((short)2);          // block align
        w.Write((short)16);         // bits per sample
        w.Write("data"u8);
        w.Write(data);
        foreach (var s in samples) w.Write(s);
        w.Flush();
        return stream.ToArray();
    }
}
