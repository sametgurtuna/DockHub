using CustomDock.Core;
using static CustomDock.Native.NativeMethods;

namespace CustomDock.Native;

/// <summary>
/// Windows calls hook and event callbacks from native code. An exception that leaves such a callback cannot be caught by
/// the dispatcher's handler: .NET ends the whole process. Every callback DockHub hands to Windows goes through here, so a
/// bug in one of them is logged and the dock keeps running.
/// </summary>
internal static class SafeCallbacks
{
    private static int s_failures;

    public static WinEventProc Guard(WinEventProc callback, string name)
        => (hook, eventType, hwnd, idObject, idChild, thread, time) =>
        {
            try
            {
                callback(hook, eventType, hwnd, idObject, idChild, thread, time);
            }
            catch (Exception ex)
            {
                Report(ex, name);
            }
        };

    /// <summary>For low-level hooks: runs <paramref name="body"/>, and on an error passes the event on unchanged.</summary>
    public static IntPtr Hook(Func<IntPtr> body, Func<IntPtr> passOn, string name)
    {
        try
        {
            return body();
        }
        catch (Exception ex)
        {
            Report(ex, name);
            return passOn();
        }
    }

    private static void Report(Exception ex, string name)
    {
        // A callback that fails on every event (mouse moves, window changes) would flood the log.
        if (Interlocked.Increment(ref s_failures) <= 20) Log.Error(ex, $"{name} callback failed");
    }
}
