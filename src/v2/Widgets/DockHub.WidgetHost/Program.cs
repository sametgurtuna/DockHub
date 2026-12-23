using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DockHub.Core.Protocol;
using DockHub.Widgets.Runtime;

namespace DockHub.WidgetHost;

/// <summary>
/// DockHub.WidgetHost.exe --pipe NAME --parent PID: connects to the dock's pipe (current user only, no network),
/// says hello, runs the widgets the dock asks for and sends a heartbeat every second. If a widget keeps the widget
/// thread for two seconds, the host names it and exits; the dock starts a new host without that widget. The host
/// also exits when the dock does.
/// </summary>
internal static class Program
{
    private static readonly TimeSpan StuckLimit = TimeSpan.FromSeconds(2);

    private static async Task<int> Main(string[] args)
    {
        string? pipeName = Value(args, "--pipe");
        if (pipeName is null) return 2;
        if (int.TryParse(Value(args, "--parent"), out int parentId)) WatchParent(parentId);

        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(5000);
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return 3;
        }

        var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        var gate = new Lock();
        void Send(JsonObject message)
        {
            lock (gate)
            {
                try { writer.WriteLine(WidgetProtocol.Serialize(message)); }
                catch (Exception e) when (e is IOException or ObjectDisposedException) { Environment.Exit(0); }
            }
        }

        using var runner = new WidgetRunner(Send);
        Send(runner.Hello());

        int tick = 0;
        using var watchdog = new Timer(_ =>
        {
            var busy = runner.Busy;
            if (busy is { } b && b.For > StuckLimit)
            {
                Send(WidgetProtocol.Message(WidgetProtocol.Error, m =>
                {
                    m["id"] = b.Owner;
                    m["message"] = $"stopped responding for {b.For.TotalSeconds:0.0} s";
                    m["stuck"] = true;
                }));
                Environment.Exit(4);
            }
            // Beats go on while a busy thread is still under the stuck limit, so the dock's silence check can't
            // restart the process before the stuck widget is named (a race seen on a slow runner). They come at every
            // look then, for more room when the machine is slow.
            if (busy is null ? ++tick % 2 == 0 : busy.Value.For < StuckLimit)
                Send(WidgetProtocol.Message(WidgetProtocol.Heartbeat));
        }, null, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500));

        var reader = new LineReader(pipe);
        while (await reader.ReadLineAsync() is { } line)
        {
            JsonObject? message;
            try { message = JsonNode.Parse(line) as JsonObject; }
            catch (JsonException) { continue; }
            if (message is null) continue;

            if (WidgetProtocol.TypeOf(message) == WidgetProtocol.Fault)
            {
                switch (message["kind"]?.GetValue<string>())
                {
                    case "crash":
                        Environment.FailFast("DockHub widget process: crash test");
                        break;
                    case "hang":
                        runner.Hang();
                        break;
                }
                continue;
            }
            runner.Handle(message);
        }
        return 0;
    }

    private static string? Value(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>The host never outlives the dock that started it.</summary>
    private static void WatchParent(int id)
    {
        try
        {
            var parent = Process.GetProcessById(id);
            parent.EnableRaisingEvents = true;
            parent.Exited += (_, _) => Environment.Exit(0);
            if (parent.HasExited) Environment.Exit(0);
        }
        catch (ArgumentException)
        {
            Environment.Exit(0);
        }
    }
}
