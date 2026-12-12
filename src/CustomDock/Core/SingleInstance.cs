using System.Windows.Threading;

namespace CustomDock.Core;

/// <summary>
/// Single-instance control. If a second instance is launched, signals the running instance to show settings;
/// if launched with "--exit", gracefully closes the running instance (restores taskbar).
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\DockHub.SingleInstance.5B1E7C1A";
    private const string EventName = @"Local\DockHub.Activate.5B1E7C1A";
    private const string ExitEventName = @"Local\DockHub.Exit.5B1E7C1A";
    private const string PinEventName = @"Local\DockHub.Pin.5B1E7C1A";
    private const string WidgetEventName = @"Local\DockHub.Widget.5B1E7C1A";
    private const string ActivityEventName = @"Local\DockHub.Activity.5B1E7C1A";

    private readonly Mutex _mutex = new(false, MutexName);
    private EventWaitHandle? _event;
    private EventWaitHandle? _exitEvent;
    private EventWaitHandle? _pinEvent;
    private EventWaitHandle? _widgetEvent;
    private EventWaitHandle? _activityEvent;
    private bool _owned;

    /// <summary>
    /// Becomes the running instance. <paramref name="wait"/> gives an instance that is closing (the one an update
    /// replaces) time to let go first.
    /// </summary>
    public bool TryAcquire(TimeSpan wait = default)
    {
        try
        {
            _owned = _mutex.WaitOne(wait);
        }
        catch (AbandonedMutexException)
        {
            // Previous instance crashed; ownership transferred to us.
            _owned = true;
        }

        if (_owned)
        {
            _event = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
            _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
            _pinEvent = new EventWaitHandle(false, EventResetMode.AutoReset, PinEventName);
            _widgetEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WidgetEventName);
            _activityEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivityEventName);
        }
        return _owned;
    }

    public static void SignalExisting()
    {
        if (EventWaitHandle.TryOpenExisting(EventName, out var handle))
        {
            using (handle)
                handle.Set();
        }
    }

    public static void SignalExit()
    {
        if (EventWaitHandle.TryOpenExisting(ExitEventName, out var handle))
        {
            using (handle)
                handle.Set();
        }
    }

    /// <summary>
    /// After <see cref="SignalExit"/>: waits until the running instance has closed (it lets go of the mutex as it
    /// exits), so an installer that runs "--exit" only replaces files once they are free.
    /// </summary>
    public bool WaitForExit(TimeSpan timeout)
    {
        try
        {
            if (!_mutex.WaitOne(timeout)) return false;
        }
        catch (AbandonedMutexException)
        {
            // It exited without releasing: closed all the same.
        }
        _mutex.ReleaseMutex();
        return true;
    }

    public static void SignalPin()
    {
        if (EventWaitHandle.TryOpenExisting(PinEventName, out var handle))
        {
            using (handle)
                handle.Set();
        }
    }

    /// <summary>Tells the running instance that a widget package is waiting in <see cref="RequestQueue.WidgetPackages"/>.</summary>
    public static void SignalWidget()
    {
        if (EventWaitHandle.TryOpenExisting(WidgetEventName, out var handle))
        {
            using (handle)
                handle.Set();
        }
    }

    /// <summary>Whether another DockHub holds the single-instance lock (without taking it).</summary>
    public static bool IsRunning() => EventWaitHandle.TryOpenExisting(ActivityEventName, out var handle) && Dispose(handle);

    private static bool Dispose(IDisposable handle)
    {
        handle.Dispose();
        return true;
    }

    /// <summary>Tells the running instance that notch activities wait in the queue; false when DockHub isn't running.</summary>
    public static bool SignalActivity()
    {
        if (!EventWaitHandle.TryOpenExisting(ActivityEventName, out var handle)) return false;
        using (handle)
            handle.Set();
        return true;
    }

    public void Listen(Dispatcher dispatcher, Action onActivate, Action onExit, Action onPin, Action onWidget, Action onActivity)
    {
        if (_event is null || _exitEvent is null || _pinEvent is null || _widgetEvent is null || _activityEvent is null) return;
        var handles = new WaitHandle[] { _event, _exitEvent, _pinEvent, _widgetEvent, _activityEvent };
        var thread = new Thread(() =>
        {
            try
            {
                while (true)
                {
                    int index = WaitHandle.WaitAny(handles);
                    dispatcher.BeginInvoke(index switch { 0 => onActivate, 1 => onExit, 2 => onPin, 3 => onWidget, _ => onActivity });
                    if (index == 1) break;
                }
            }
            catch (ObjectDisposedException)
            {
                // shutdown
            }
        })
        {
            IsBackground = true,
            Name = "DockHub.SingleInstance",
        };
        thread.Start();
    }

    public void Dispose()
    {
        if (_owned)
        {
            try { _mutex.ReleaseMutex(); } catch { /* ignore */ }
        }
        _mutex.Dispose();
        _event?.Dispose();
        _exitEvent?.Dispose();
        _pinEvent?.Dispose();
        _widgetEvent?.Dispose();
        _activityEvent?.Dispose();
    }
}
