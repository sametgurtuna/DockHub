namespace DockHub.Core.Focus;

/// <summary>The background sounds for focus. None plays nothing.</summary>
public enum FocusSound { None, WhiteNoise, Rain, Cafe, Forest }

/// <summary>
/// Makes the focus sounds as they play, so they never loop audibly and need no recordings: soft white noise, rain
/// (a hiss with drops), a café (murmuring voices, room tone and cups) and a forest (wind, leaves and birds). Interleaved
/// stereo floats; one instance per playing sound, used from the audio thread only.
/// </summary>
public sealed class FocusSoundSynth
{
    public const int Channels = 2;

    private readonly FocusSound _kind;
    private readonly int _rate;
    private uint _seed;
    private long _sample;

    // Noise filters, per channel.
    private readonly double[] _pink0 = new double[Channels], _pink1 = new double[Channels], _pink2 = new double[Channels];
    private readonly double[] _brown = new double[Channels];
    private readonly double[] _low = new double[Channels], _low2 = new double[Channels], _high = new double[Channels];

    public FocusSoundSynth(FocusSound kind, int sampleRate = 44100, int seed = 12345)
    {
        _kind = kind;
        _rate = sampleRate;
        _seed = (uint)(seed == 0 ? 1 : seed);
        for (int i = 0; i < _voices.Length; i++) _voices[i] = new Voice { Pan = -0.7 + 1.4 * i / (_voices.Length - 1) };
        _nextClink = Seconds(2 + 4 * Unit());
        _nextPhrase = Seconds(1 + 3 * Unit());
    }

    // Evens out how loud the sounds are, so switching between them keeps the volume.
    private double Gain => _kind switch
    {
        FocusSound.WhiteNoise => 0.8,
        FocusSound.Cafe => 1.4,
        FocusSound.Forest => 1.8,
        _ => 1,
    };

    public FocusSound Kind => _kind;

    /// <summary>Writes <paramref name="count"/> floats (frames × 2) of sound at <paramref name="offset"/>.</summary>
    public void Read(float[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <summary>Fills <paramref name="buffer"/> (frames × 2) with sound.</summary>
    public void Read(Span<float> buffer)
    {
        int count = buffer.Length, offset = 0;
        for (int i = 0; i < count - 1; i += Channels)
        {
            (double left, double right) = _kind switch
            {
                FocusSound.WhiteNoise => White(),
                FocusSound.Rain => Rain(),
                FocusSound.Cafe => Cafe(),
                FocusSound.Forest => Forest(),
                _ => (0, 0),
            };
            buffer[offset + i] = (float)Math.Clamp(left * Gain, -1, 1);
            buffer[offset + i + 1] = (float)Math.Clamp(right * Gain, -1, 1);
            _sample++;
        }
    }

    // ------------------------------------------------------------------ Building blocks

    private double Time => (double)_sample / _rate;

    private long Seconds(double seconds) => _sample + (long)(seconds * _rate);

    /// <summary>xorshift32: fast and deterministic for a seed.</summary>
    private double Unit()
    {
        _seed ^= _seed << 13;
        _seed ^= _seed >> 17;
        _seed ^= _seed << 5;
        return _seed / (double)uint.MaxValue;
    }

    private double Noise() => Unit() * 2 - 1;

    private double Coefficient(double hz) => 1 - Math.Exp(-2 * Math.PI * hz / _rate);

    private double Pink(int ch, double white)
    {
        _pink0[ch] = 0.99765 * _pink0[ch] + white * 0.0990460;
        _pink1[ch] = 0.96300 * _pink1[ch] + white * 0.2965164;
        _pink2[ch] = 0.57000 * _pink2[ch] + white * 1.0526913;
        return (_pink0[ch] + _pink1[ch] + _pink2[ch] + white * 0.1848) * 0.22;
    }

    private double Brown(int ch, double white)
    {
        _brown[ch] = (_brown[ch] + 0.02 * white) / 1.02;
        return _brown[ch] * 3.5;
    }

    private static double Lowpass(ref double state, double x, double a) => state += a * (x - state);

    private static (double L, double R) Pan(double x, double pan)
        => (x * Math.Sqrt((1 - pan) / 2), x * Math.Sqrt((1 + pan) / 2));

    // ------------------------------------------------------------------ White noise

    private (double, double) White()
    {
        double a = Coefficient(9000);
        double l = Lowpass(ref _low[0], Noise(), a), r = Lowpass(ref _low[1], Noise(), a);
        return (l * 0.3, r * 0.3);
    }

    // ------------------------------------------------------------------ Rain

    private struct Drop
    {
        public double Level, Decay, Pan;
    }

    private readonly Drop[] _drops = new Drop[24];

    private (double, double) Rain()
    {
        // A steady hiss that swells slowly, with a low rumble under it.
        double swell = 0.85 + 0.15 * Math.Sin(2 * Math.PI * 0.031 * Time) * Math.Sin(2 * Math.PI * 0.007 * Time + 1);
        double aHigh = Coefficient(500), aRumble = Coefficient(180);
        double l = 0, r = 0;
        for (int ch = 0; ch < Channels; ch++)
        {
            double white = Noise();
            double pink = Pink(ch, white);
            double hiss = pink - Lowpass(ref _high[ch], pink, aHigh);
            double rumble = Lowpass(ref _low[ch], Brown(ch, Noise()), aRumble);
            double v = (hiss * 0.55 + rumble * 0.35) * swell;
            if (ch == 0) l = v; else r = v;
        }

        // Drops: short bursts here and there, about forty a second.
        if (Unit() < 40.0 / _rate)
        {
            for (int i = 0; i < _drops.Length; i++)
            {
                if (_drops[i].Level > 0.002) continue;
                _drops[i] = new Drop
                {
                    Level = 0.05 + 0.25 * Unit() * Unit(),
                    Decay = Math.Exp(-1.0 / (_rate * (0.002 + 0.008 * Unit()))),
                    Pan = Noise() * 0.9,
                };
                break;
            }
        }
        double dropsL = 0, dropsR = 0;
        for (int i = 0; i < _drops.Length; i++)
        {
            ref var drop = ref _drops[i];
            if (drop.Level <= 0.002) continue;
            var (dl, dr) = Pan(drop.Level * Noise(), drop.Pan);
            dropsL += dl;
            dropsR += dr;
            drop.Level *= drop.Decay;
        }
        // Brighten the drops: what a lowpass takes out of them.
        double aDrop = Coefficient(1800);
        dropsL -= Lowpass(ref _low2[0], dropsL, aDrop);
        dropsR -= Lowpass(ref _low2[1], dropsR, aDrop);
        return (l + dropsL, r + dropsR);
    }

    // ------------------------------------------------------------------ Café

    private sealed class Voice
    {
        public double Pan, Center = 800, CenterTarget = 800, Level, LevelTarget, Low, Band;
        public long NextSyllable, QuietUntil;
    }

    private readonly Voice[] _voices = new Voice[4];
    private long _nextClink;
    private double _clinkLevel, _clinkDecay, _clinkFreq, _clinkPan, _clinkPhase0, _clinkPhase1, _clinkPhase2;
    private double _cafeLow0, _cafeLow1;

    private (double, double) Cafe()
    {
        // Room tone.
        double room = Lowpass(ref _low[0], Brown(0, Noise()), Coefficient(500)) * 0.35;
        double l = room, r = room;

        // Voices: noise through a moving formant, in syllables and phrases, at a distance.
        double aCenter = Coefficient(8), aLevel = Coefficient(25);
        foreach (var voice in _voices)
        {
            if (_sample >= voice.NextSyllable)
            {
                voice.NextSyllable = Seconds(0.11 + 0.16 * Unit());
                voice.CenterTarget = 350 + 1900 * Unit();
                bool quiet = _sample < voice.QuietUntil;
                if (!quiet && Unit() < 0.04) voice.QuietUntil = Seconds(0.6 + 2.2 * Unit());
                voice.LevelTarget = quiet || _sample < voice.QuietUntil ? 0 : 0.35 + 0.65 * Unit();
            }
            voice.Center += aCenter * (voice.CenterTarget - voice.Center);
            voice.Level += aLevel * (voice.LevelTarget - voice.Level);

            // Chamberlin state-variable bandpass.
            double f = 2 * Math.Sin(Math.PI * voice.Center / _rate);
            double source = Pink(1, Noise());
            voice.Low += f * voice.Band;
            double high = source - voice.Low - 0.35 * voice.Band;
            voice.Band += f * high;
            var (vl, vr) = Pan(voice.Band * voice.Level * 0.16, voice.Pan);
            l += vl;
            r += vr;
        }
        double aFar = Coefficient(2600);
        l = Lowpass(ref _cafeLow0, l, aFar);
        r = Lowpass(ref _cafeLow1, r, aFar);

        // Now and then a cup or a spoon.
        if (_sample >= _nextClink)
        {
            _nextClink = Seconds(3 + 6 * Unit());
            _clinkLevel = 0.05 + 0.09 * Unit();
            _clinkDecay = Math.Exp(-1.0 / (_rate * (0.12 + 0.25 * Unit())));
            _clinkFreq = 2000 + 1500 * Unit();
            _clinkPan = Noise() * 0.8;
        }
        if (_clinkLevel > 0.0005)
        {
            double step = 2 * Math.PI * _clinkFreq / _rate;
            _clinkPhase0 += step;
            _clinkPhase1 += step * 2.76;
            _clinkPhase2 += step * 5.4;
            double clink = _clinkLevel * (Math.Sin(_clinkPhase0) + 0.6 * Math.Sin(_clinkPhase1) + 0.3 * Math.Sin(_clinkPhase2)) / 1.9;
            _clinkLevel *= _clinkDecay;
            var (cl, cr) = Pan(clink, _clinkPan);
            l += cl;
            r += cr;
        }
        return (l, r);
    }

    // ------------------------------------------------------------------ Forest

    private long _nextPhrase, _nextChirp, _chirpEnd, _chirpStart;
    private int _chirpsLeft;
    private double _birdBase, _birdSweep, _birdPan, _birdLevel, _birdPhase, _chirpFrom, _chirpTo;

    private (double, double) Forest()
    {
        double t = Time;
        // Gusts: two slow waves, never quite still.
        double gust = 0.45 + 0.35 * Math.Sin(2 * Math.PI * 0.071 * t) * Math.Sin(2 * Math.PI * 0.13 * t + 0.7) + 0.2 * Math.Sin(2 * Math.PI * 0.023 * t);
        gust = Math.Clamp(gust, 0.15, 1);
        double aWind = Coefficient(420), aLeaves = Coefficient(2400);
        double l = 0, r = 0;
        for (int ch = 0; ch < Channels; ch++)
        {
            double wind = Lowpass(ref _low[ch], Brown(ch, Noise()), aWind) * 0.55 * gust;
            double pink = Pink(ch, Noise());
            double leaves = (pink - Lowpass(ref _high[ch], pink, aLeaves)) * 0.25 * gust * gust;
            if (ch == 0) l = wind + leaves; else r = wind + leaves;
        }

        // Birds: a phrase of a few chirps every few seconds, each bird with its own pitch and place.
        if (_chirpsLeft == 0 && _sample >= _nextPhrase)
        {
            _chirpsLeft = 2 + (int)(Unit() * 5);
            _birdBase = 2400 + 2600 * Unit();
            _birdSweep = (Unit() < 0.5 ? -1 : 1) * (0.2 + 0.4 * Unit());
            _birdPan = Noise() * 0.85;
            _birdLevel = 0.05 + 0.08 * Unit();
            _nextChirp = _sample;
        }
        if (_chirpsLeft > 0 && _sample >= _nextChirp && _sample >= _chirpEnd)
        {
            double length = 0.05 + 0.12 * Unit();
            _chirpStart = _sample;
            _chirpEnd = Seconds(length);
            _nextChirp = _chirpEnd + (long)((0.04 + 0.12 * Unit()) * _rate);
            _chirpFrom = _birdBase * (0.95 + 0.1 * Unit());
            _chirpTo = _chirpFrom * (1 + _birdSweep);
            if (--_chirpsLeft == 0) _nextPhrase = _nextChirp + (long)((2 + 5 * Unit()) * _rate);
        }
        if (_sample < _chirpEnd)
        {
            double span = Math.Max(1, _chirpEnd - _chirpStart);
            double p = (_sample - _chirpStart) / span;
            double freq = _chirpFrom + (_chirpTo - _chirpFrom) * p;
            freq *= 1 + 0.03 * Math.Sin(2 * Math.PI * 38 * (_sample - _chirpStart) / _rate);
            _birdPhase += 2 * Math.PI * freq / _rate;
            double env = Math.Sin(Math.PI * p);
            var (bl, br) = Pan(Math.Sin(_birdPhase) * env * env * _birdLevel, _birdPan);
            l += bl;
            r += br;
        }
        return (l, r);
    }
}
