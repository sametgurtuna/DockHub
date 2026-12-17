using System.Diagnostics;
using Microsoft.UI.Xaml.Media;

namespace DockHub.UI.Motion;

/// <summary>
/// Calls a step function once per rendered frame while it says something still moves, then stops listening: when
/// nothing moves, DockHub draws nothing and its UI thread sleeps. Records frame intervals for the measurement.
/// </summary>
public sealed class FrameLoop(Func<double, bool> step)
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _last;
    private bool _first;

    public bool Running { get; private set; }

    public FrameStats Stats { get; } = new();

    /// <summary>Starts calling step(dt) each frame; does nothing if already running.</summary>
    public void Start()
    {
        if (Running) return;
        Running = true;
        _first = true;
        _last = _clock.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += OnRendering;
    }

    public void Stop()
    {
        if (!Running) return;
        Running = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, object e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = now - _last;
        _last = now;
        // The first interval includes the time before the animation began.
        if (!_first) Stats.Add(dt * 1000);
        _first = false;
        if (!step(Math.Clamp(dt, 0, 0.1))) Stop();
    }
}

/// <summary>Frame intervals while DockHub animates: how smooth it is.</summary>
public sealed class FrameStats
{
    public int Count { get; private set; }
    public double TotalMs { get; private set; }
    public double WorstMs { get; private set; }

    /// <summary>Frames that took longer than 25 ms (a visible hitch at 60 Hz).</summary>
    public int Slow { get; private set; }

    public double AverageMs => Count == 0 ? 0 : TotalMs / Count;

    public void Add(double ms)
    {
        Count++;
        TotalMs += ms;
        WorstMs = Math.Max(WorstMs, ms);
        if (ms > 25) Slow++;
    }
}
