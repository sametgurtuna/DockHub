using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using DockHub.Spike.Shared;

namespace DockHub.Spike.WidgetHost;

/// <summary>
/// Faz 0 widget process: a clock and a CPU meter. It connects to the dock's pipe, says hello, sends a heartbeat every
/// second and the widgets' view trees when they change, and answers taps. It exits when the dock goes away.
/// "crash" and "hang" from the dock test how the dock copes with a widget process that dies or stops answering.
/// </summary>
internal static class Program
{
    private static readonly object WriteLock = new();
    private static StreamWriter? _writer;
    private static volatile bool _hung;
    private static bool _seconds;

    private static int Main(string[] args)
    {
        string? pipe = Arg(args, "--pipe");
        int parent = int.TryParse(Arg(args, "--parent"), out int p) ? p : 0;
        if (pipe is null) return 2;

        using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { client.Connect(5000); }
        catch { return 3; }
        _writer = new StreamWriter(client) { AutoFlush = true, NewLine = "\n" };
        var reader = new StreamReader(client);

        WatchParent(parent);
        Send(Protocol.Message(Protocol.Hello, o => o["pid"] = Environment.ProcessId));

        var commands = new Thread(() => ReadCommands(reader)) { IsBackground = true, Name = "commands" };
        commands.Start();

        var cpu = new CpuMeter();
        string lastClock = "";
        int tick = 0;
        while (client.IsConnected)
        {
            if (_hung) Thread.Sleep(Timeout.Infinite); // "hang": stops the heartbeat; the dock must notice and restart us
            Send(Protocol.Message(Protocol.Heartbeat));
            string clock = ClockText();
            if (clock != lastClock) { lastClock = clock; SendClock(); }
            if (tick % 2 == 0) SendCpu(cpu.Sample());
            tick++;
            Thread.Sleep(1000);
        }
        return 0;
    }

    private static void ReadCommands(StreamReader reader)
    {
        try
        {
            while (reader.ReadLine() is { } line)
            {
                JsonNode? message;
                try { message = JsonNode.Parse(line); }
                catch { continue; }
                string? type = message?["t"]?.GetValue<string>();
                string? id = message?["id"]?.GetValue<string>();
                switch (type)
                {
                    case Protocol.Crash:
                        Environment.FailFast("DockHub spike: widget process crash test");
                        break;
                    case Protocol.Hang:
                        _hung = true;
                        break;
                    case Protocol.Action when id == "clock":
                        _seconds = !_seconds;
                        SendClock();
                        break;
                }
            }
        }
        catch (IOException) { }
        Environment.Exit(0); // the dock closed the pipe
    }

    private static string ClockText() => DateTime.Now.ToString(_seconds ? "HH:mm:ss" : "HH:mm", CultureInfo.InvariantCulture);

    private static void SendClock()
    {
        var now = DateTime.Now;
        var root = Protocol.Stack("v", 0,
            Protocol.Text(ClockText(), "title"),
            Protocol.Text(now.ToString("ddd d MMM", CultureInfo.CurrentCulture), "caption", "dim"));
        Send(Protocol.Message(Protocol.Widget, o => { o["id"] = "clock"; o["width"] = 92; o["root"] = root; }));
    }

    private static void SendCpu(double percent)
    {
        var root = Protocol.Stack("v", 4,
            Protocol.Stack("h", 6, Protocol.Glyph("E9D9"), Protocol.Text($"{percent:0}%", "body")),
            Protocol.Bar(percent / 100));
        Send(Protocol.Message(Protocol.Widget, o => { o["id"] = "cpu"; o["width"] = 76; o["root"] = root; }));
    }

    private static void Send(string line)
    {
        lock (WriteLock)
        {
            try { _writer?.WriteLine(line); }
            catch (IOException) { Environment.Exit(0); }
        }
    }

    private static void WatchParent(int pid)
    {
        if (pid == 0) return;
        try
        {
            var process = Process.GetProcessById(pid);
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => Environment.Exit(0);
        }
        catch (ArgumentException) { Environment.Exit(0); }
    }

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>Whole-machine CPU use between two samples (GetSystemTimes).</summary>
    private sealed class CpuMeter
    {
        private long _idle, _total;

        public double Sample()
        {
            if (!GetSystemTimes(out long idle, out long kernel, out long user)) return 0;
            long total = kernel + user; // kernel time includes idle time
            long dIdle = idle - _idle, dTotal = total - _total;
            _idle = idle;
            _total = total;
            return dTotal <= 0 ? 0 : Math.Clamp(100.0 * (dTotal - dIdle) / dTotal, 0, 100);
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(out long idleTime, out long kernelTime, out long userTime);
    }
}
