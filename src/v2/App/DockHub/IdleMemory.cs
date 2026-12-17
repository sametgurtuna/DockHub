using DockHub.Core.Diagnostics;
using DockHub.Platform;
using Microsoft.UI.Dispatching;

namespace DockHub;

/// <summary>
/// Gives memory back while nobody uses the computer, as 1.x does: once two minutes after start (start-up leaves a lot
/// behind), then once each time there has been no input for five minutes. Task Manager then shows what DockHub needs,
/// not what it once used. Checks once a minute; it never wakes the dock more often than that.
/// </summary>
internal sealed class IdleMemory
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan IdleAfter = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan AfterStart = TimeSpan.FromMinutes(2);

    private readonly DispatcherQueueTimer _timer;
    private readonly DateTime _started = DateTime.UtcNow;
    private bool _startTrimDone;
    private bool _trimmedThisIdle;

    public IdleMemory(DispatcherQueue ui)
    {
        _timer = ui.CreateTimer();
        _timer.Interval = CheckEvery;
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => Check();
    }

    public void Start() => _timer.Start();

    public void Stop() => _timer.Stop();

    private void Check()
    {
        if (!_startTrimDone && DateTime.UtcNow - _started >= AfterStart)
        {
            _startTrimDone = true;
            Trim("after start");
            return;
        }
        if (Memory.IdleTime() < IdleAfter)
        {
            _trimmedThisIdle = false;
            return;
        }
        if (_trimmedThisIdle) return;
        _trimmedThisIdle = true;
        Trim("idle");
    }

    public static (long Before, long After) Trim(string why)
    {
        var (before, after) = Memory.Trim();
        Log.Info($"memory trimmed ({why}): working set {before / 1048576} MB, now {after / 1048576} MB");
        return (before, after);
    }
}
