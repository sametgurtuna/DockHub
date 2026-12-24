using DockHub.Core.Appearance;

namespace DockHub.Core.Pets;

/// <summary>1.x's short sounds for petting, made in code: a "mrrp" for the cat and a soft "boof" for the dog.</summary>
public static class PetSoundSynth
{
    private const int Rate = 22050;
    private const double Volume = 0.35;

    public static byte[] Wav(bool dog)
    {
        var mix = dog ? Boof() : Mrrp();
        var samples = new short[mix.Length];
        for (int i = 0; i < mix.Length; i++) samples[i] = (short)Math.Clamp(mix[i] * short.MaxValue * Volume, short.MinValue, short.MaxValue);
        return DockSoundSynth.Wav(samples, Rate);
    }

    /// <summary>A rising and falling chirp with a little trill.</summary>
    private static double[] Mrrp()
    {
        int n = (int)(Rate * 0.34);
        var buffer = new double[n];
        double phase = 0;
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / n;
            double freq = 520 + 380 * Math.Sin(Math.PI * Math.Min(1, t * 1.3)) + 25 * Math.Sin(2 * Math.PI * 28 * t * 0.34);
            phase += 2 * Math.PI * freq / Rate;
            double envelope = Math.Min(1, t * 14) * Math.Pow(1 - t, 1.6);
            buffer[i] = envelope * (0.7 * Math.Sin(phase) + 0.2 * Math.Sin(2 * phase) + 0.1 * Math.Sin(3 * phase));
        }
        return buffer;
    }

    /// <summary>Two soft, low barks.</summary>
    private static double[] Boof()
    {
        int one = (int)(Rate * 0.12), gap = (int)(Rate * 0.07);
        var buffer = new double[one * 2 + gap];
        var random = new Random(7);
        for (int bark = 0; bark < 2; bark++)
        {
            double phase = 0;
            int start = bark * (one + gap);
            for (int i = 0; i < one; i++)
            {
                double t = (double)i / one;
                double freq = (bark == 0 ? 300 : 270) - 110 * t;
                phase += 2 * Math.PI * freq / Rate;
                double envelope = Math.Min(1, t * 25) * Math.Pow(1 - t, 2.2);
                double tone = 0.6 * Math.Sin(phase) + 0.25 * Math.Sin(2 * phase) + 0.1 * Math.Sin(3.01 * phase);
                buffer[start + i] = envelope * (tone + 0.12 * (random.NextDouble() * 2 - 1));
            }
        }
        return buffer;
    }
}
