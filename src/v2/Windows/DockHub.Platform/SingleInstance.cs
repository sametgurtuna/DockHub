using DockHub.Core.Diagnostics;

namespace DockHub.Platform;

/// <summary>
/// One DockHub at a time, 1.x and 2.0 alike: the same mutex and event names as 1.x, so they never both hide the
/// taskbar or reserve the screen edge, and "DockHub.exe --exit" (what the installer runs) closes either.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\DockHub.SingleInstance.5B1E7C1A";
    private const string ActivateName = @"Local\DockHub.Activate.5B1E7C1A";
    private const string ExitName = @"Local\DockHub.Exit.5B1E7C1A";

    private readonly Mutex _mutex = new(false, MutexName);
    private EventWaitHandle? _activate;
    private EventWaitHandle? _exit;
    private bool _owned;

    /// <summary>Becomes the running instance. <paramref name="wait"/> gives one that is closing time to let go.</summary>
    public bool TryAcquire(TimeSpan wait = default)
    {
        try { _owned = _mutex.WaitOne(wait); }
        catch (AbandonedMutexException)
        {
            // The last one crashed; the lock is ours.
            _owned = true;
        }
        if (_owned)
        {
            _activate = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateName);
            _exit = new EventWaitHandle(false, EventResetMode.AutoReset, ExitName);
        }
        return _owned;
    }

    /// <summary>Tells the running DockHub that the user started it again (it shows itself).</summary>
    public static void SignalActivate() => Signal(ActivateName);

    /// <summary>Tells the running DockHub to exit cleanly (taskbar restored).</summary>
    public static void SignalExit() => Signal(ExitName);

    private static void Signal(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out var handle)) return;
        using (handle) handle.Set();
    }

    /// <summary>After <see cref="SignalExit"/>: waits until the running one has closed, so files can be replaced.</summary>
    public bool WaitForExit(TimeSpan timeout)
    {
        try
        {
            if (!_mutex.WaitOne(timeout)) return false;
        }
        catch (AbandonedMutexException)
        {
            // Exited without letting go: closed all the same.
        }
        _mutex.ReleaseMutex();
        return true;
    }

    /// <summary>Calls back (on a background thread) when another start asks to activate or to exit.</summary>
    public void Listen(Action onActivate, Action onExit)
    {
        if (_activate is null || _exit is null) return;
        var handles = new WaitHandle[] { _activate, _exit };
        var thread = new Thread(() =>
        {
            try
            {
                while (true)
                {
                    int index = WaitHandle.WaitAny(handles);
                    if (index == 0) onActivate();
                    else
                    {
                        Log.Info("asked to exit by another start");
                        onExit();
                        return;
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                // Exiting.
            }
        })
        { IsBackground = true, Name = "DockHub.SingleInstance" };
        thread.Start();
    }

    public void Dispose()
    {
        if (_owned)
        {
            try { _mutex.ReleaseMutex(); }
            catch (ApplicationException) { }
            _owned = false;
        }
        _mutex.Dispose();
        _activate?.Dispose();
        _exit?.Dispose();
    }
}
