using System.Collections.Concurrent;
using System.Diagnostics;

namespace DockHub.Widgets.Runtime;

/// <summary>
/// The widget thread: runs work one item at a time and remembers which widget it is running, so the host can name
/// a widget that stops answering.
/// </summary>
internal sealed class WidgetLoop : IDisposable
{
    private readonly BlockingCollection<(string Owner, Action Work)> _queue = [];
    private readonly Thread _thread;
    private string? _owner;
    private long _startedAt;

    public WidgetLoop()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Widgets" };
        _thread.Start();
    }

    /// <summary>Called when work throws, with the owner and the exception.</summary>
    public event Action<string, Exception>? Failed;

    public void Post(string owner, Action work)
    {
        if (!_queue.IsAddingCompleted) _queue.Add((owner, work));
    }

    /// <summary>Who has been running for how long, or null when the thread is idle.</summary>
    public (string Owner, TimeSpan For)? Busy
    {
        get
        {
            string? owner = Volatile.Read(ref _owner);
            long started = Volatile.Read(ref _startedAt);
            return owner is null ? null : (owner, Stopwatch.GetElapsedTime(started));
        }
    }

    private void Run()
    {
        foreach (var (owner, work) in _queue.GetConsumingEnumerable())
        {
            Volatile.Write(ref _startedAt, Stopwatch.GetTimestamp());
            Volatile.Write(ref _owner, owner);
            try
            {
                work();
            }
            catch (Exception e)
            {
                Failed?.Invoke(owner, e);
            }
            finally
            {
                Volatile.Write(ref _owner, null);
            }
        }
    }

    /// <summary>Waits until everything posted so far has run (tests).</summary>
    public void Drain(TimeSpan limit)
    {
        using var done = new ManualResetEventSlim();
        Post("", done.Set);
        done.Wait(limit);
    }

    public void Dispose() => _queue.CompleteAdding();
}
