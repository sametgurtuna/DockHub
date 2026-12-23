using System.Runtime.InteropServices;
using DockHub.Core.Diagnostics;

namespace DockHub.Platform;

/// <summary>
/// Plays a sound that is made as it goes, on the default output (waveOut, 16 bit stereo): <c>fill</c> writes the next
/// piece on this class's thread. Fades in, to another volume, and out; ends by itself after fading out or when the
/// device goes away.
/// </summary>
public sealed class SoundStream : IDisposable
{
    public const int Rate = 44100, Channels = 2;
    private const int Frames = Rate / 10, Buffers = 3, HeaderDone = 1;

    private readonly Action<float[]> _fill;
    private readonly Action _ended;
    private readonly Thread _thread;
    private readonly AutoResetEvent _ready = new(false);
    private readonly Lock _gate = new();
    private float _gain, _target, _step = 1;
    private volatile bool _stopping, _now;

    /// <param name="ended">Called on the stream's thread when it ended without being stopped (no device, or it went away).</param>
    public SoundStream(Action<float[]> fill, Action ended)
    {
        _fill = fill;
        _ended = ended;
        _thread = new Thread(Run) { IsBackground = true, Name = "DockHub sound" };
    }

    public void Start(float gain, TimeSpan fade)
    {
        FadeTo(gain, fade);
        _thread.Start();
    }

    public void FadeTo(float target, TimeSpan duration)
    {
        lock (_gate)
        {
            _target = target;
            _step = (float)(Math.Abs(target - _gain) / Math.Max(1, duration.TotalSeconds * Rate));
            if (_step == 0) _step = 1;
        }
    }

    public void Stop(TimeSpan fade)
    {
        FadeTo(0, fade);
        _stopping = true;
    }

    /// <summary>Silence at once.</summary>
    public void Dispose()
    {
        _stopping = _now = true;
        _ready.Set();
        if (_thread.IsAlive) _thread.Join(500);
    }

    private void Run()
    {
        nint device = 0;
        var headers = new nint[Buffers];
        int size = Marshal.SizeOf<Header>(), bytes = Frames * Channels * 2;
        bool failed = false;
        try
        {
            var format = new Format { Tag = 1, Channels = Channels, Rate = Rate, BytesPerSecond = Rate * Channels * 2, Align = Channels * 2, Bits = 16 };
            if (waveOutOpen(out device, 0xFFFFFFFF, ref format, _ready.SafeWaitHandle.DangerousGetHandle(), 0, 0x00050000 /* CALLBACK_EVENT */) != 0)
            {
                Log.Warn("focus sound: no sound output");
                failed = true;
                return;
            }
            var samples = new float[Frames * Channels];
            var pcm = new short[Frames * Channels];
            for (int i = 0; i < Buffers; i++)
            {
                headers[i] = Marshal.AllocHGlobal(size);
                Marshal.StructureToPtr(new Header { Data = Marshal.AllocHGlobal(bytes), Length = (uint)bytes, Flags = HeaderDone }, headers[i], false);
            }
            while (!_now)
            {
                for (int i = 0; i < Buffers && !_now; i++)
                {
                    var header = Marshal.PtrToStructure<Header>(headers[i]);
                    if ((header.Flags & HeaderDone) == 0) continue;
                    if (_stopping && Silent()) return;
                    if (header.Prepared) waveOutUnprepareHeader(device, headers[i], (uint)size);
                    _fill(samples);
                    Shape(samples, pcm);
                    Marshal.Copy(pcm, 0, header.Data, pcm.Length);
                    Marshal.StructureToPtr(new Header { Data = header.Data, Length = (uint)bytes }, headers[i], false);
                    if (waveOutPrepareHeader(device, headers[i], (uint)size) != 0 || waveOutWrite(device, headers[i], (uint)size) != 0)
                    {
                        failed = true;
                        return;
                    }
                }
                _ready.WaitOne(1000);
            }
        }
        catch (Exception e)
        {
            Log.Error("focus sound", e);
            failed = true;
        }
        finally
        {
            if (device != 0)
            {
                waveOutReset(device);
                foreach (nint header in headers)
                    if (header != 0) waveOutUnprepareHeader(device, header, (uint)size);
                waveOutClose(device);
            }
            foreach (nint header in headers)
            {
                if (header == 0) continue;
                Marshal.FreeHGlobal(Marshal.PtrToStructure<Header>(header).Data);
                Marshal.FreeHGlobal(header);
            }
            if (failed && !_stopping) _ended();
        }
    }

    private bool Silent()
    {
        lock (_gate) return _gain <= 0;
    }

    private void Shape(float[] samples, short[] pcm)
    {
        float gain, target, step;
        lock (_gate) (gain, target, step) = (_gain, _target, _step);
        for (int i = 0; i < samples.Length; i += Channels)
        {
            if (gain < target) gain = Math.Min(target, gain + step);
            else if (gain > target) gain = Math.Max(target, gain - step);
            for (int c = 0; c < Channels; c++) pcm[i + c] = (short)(Math.Clamp(samples[i + c] * gain, -1f, 1f) * short.MaxValue);
        }
        lock (_gate) _gain = gain;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct Format { public ushort Tag, Channels; public uint Rate, BytesPerSecond; public ushort Align, Bits, Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public nint Data;
        public uint Length, Recorded;
        public nint User;
        public uint Flags, Loops;
        public nint Next, Reserved;

        public readonly bool Prepared => (Flags & 2) != 0;
    }

    [DllImport("winmm.dll")]
    private static extern int waveOutOpen(out nint device, uint id, ref Format format, nint callback, nint instance, uint flags);

    [DllImport("winmm.dll")]
    private static extern int waveOutPrepareHeader(nint device, nint header, uint size);

    [DllImport("winmm.dll")]
    private static extern int waveOutUnprepareHeader(nint device, nint header, uint size);

    [DllImport("winmm.dll")]
    private static extern int waveOutWrite(nint device, nint header, uint size);

    [DllImport("winmm.dll")]
    private static extern int waveOutReset(nint device);

    [DllImport("winmm.dll")]
    private static extern int waveOutClose(nint device);
}
