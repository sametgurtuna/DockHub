using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json.Nodes;
using DockHub.Spike.Shared;
using Microsoft.UI.Dispatching;

namespace DockHub.Spike;

/// <summary>
/// Starts the widget process, talks to it over a named pipe (local, current user only, no network) and keeps it
/// alive: if it exits, or sends no heartbeat for two seconds, it is killed and started again. The dock never waits on it.
/// </summary>
internal sealed class WidgetHostClient : IDisposable
{
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(6);

    private readonly DispatcherQueue _ui;
    private readonly DispatcherQueueTimer _watchdog;
    private readonly object _writeLock = new();
    private Process? _process;
    private NamedPipeServerStream? _pipe;
    private StreamWriter? _writer;
    private CancellationTokenSource? _cts;
    private int _generation;
    private DateTime _lastBeat;
    private DateTime _startedAt;
    private bool _running;
    private Stopwatch? _recovery;
    private string _recoveryKind = "";
    private bool _disposed;

    /// <summary>A widget's new view: id, width (DIP), tree. Raised on the UI thread.</summary>
    public event Action<string, double, JsonNode>? WidgetUpdated;

    /// <summary>"starting", "running" or "restarting". Raised on the UI thread.</summary>
    public event Action<string>? StateChanged;

    public int Restarts { get; private set; }
    public Dictionary<string, double> RecoveryMs { get; } = [];
    public int? ProcessId => _process is { HasExited: false } p ? p.Id : null;

    public WidgetHostClient(DispatcherQueue ui)
    {
        _ui = ui;
        _watchdog = ui.CreateTimer();
        _watchdog.Interval = TimeSpan.FromMilliseconds(500);
        _watchdog.Tick += (_, _) => Check();
    }

    public void Start()
    {
        StartProcess();
        _watchdog.Start();
    }

    public void Tap(string id) => Send(Protocol.Message(Protocol.Action, o => { o["id"] = id; o["action"] = "tap"; }));

    /// <summary>Test: the widget process dies (FailFast). Recovery time is measured up to its first widget.</summary>
    public void Crash() => Fault(Protocol.Crash);

    /// <summary>Test: the widget process stops answering. Recovery time is measured up to its first widget.</summary>
    public void Hang() => Fault(Protocol.Hang);

    private void Fault(string kind)
    {
        _recovery = Stopwatch.StartNew();
        _recoveryKind = kind;
        Log.Write($"widget process: {kind} test");
        Send(Protocol.Message(kind));
    }

    private void StartProcess()
    {
        int generation = ++_generation;
        string name = "dockhub-spike-" + Guid.NewGuid().ToString("N");
        _pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        _cts = new CancellationTokenSource();
        _running = false;
        _startedAt = DateTime.UtcNow;
        // The widget process is published into its own folder next to the dock, so the two never share DLLs.
        string exe = Path.Combine(AppContext.BaseDirectory, "widgets", "DockHub.Spike.WidgetHost.exe");
        if (!File.Exists(exe)) exe = Path.Combine(AppContext.BaseDirectory, "DockHub.Spike.WidgetHost.exe");
        try
        {
            _process = Process.Start(new ProcessStartInfo(exe, (string[])["--pipe", name, "--parent", Environment.ProcessId.ToString()])
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (_process is not null)
            {
                _process.EnableRaisingEvents = true;
                _process.Exited += (_, _) => _ui.TryEnqueue(() => { if (generation == _generation && !_disposed) Restart("exited"); });
            }
        }
        catch (Exception e)
        {
            Log.Write("widget process didn't start: " + e.Message);
        }
        StateChanged?.Invoke(Restarts == 0 ? "starting" : "restarting");
        var pipe = _pipe;
        var token = _cts.Token;
        _ = Task.Run(() => ReadAsync(pipe, generation, token));
    }

    private async Task ReadAsync(NamedPipeServerStream pipe, int generation, CancellationToken token)
    {
        try
        {
            await pipe.WaitForConnectionAsync(token);
            lock (_writeLock) _writer = new StreamWriter(pipe) { AutoFlush = true, NewLine = "\n" };
            using var reader = new StreamReader(pipe);
            while (!token.IsCancellationRequested && await reader.ReadLineAsync(token) is { } line)
            {
                JsonNode? message;
                try { message = JsonNode.Parse(line); }
                catch { continue; }
                if (message is null) continue;
                _ui.TryEnqueue(() => { if (generation == _generation) Handle(message); });
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    private void Handle(JsonNode message)
    {
        _lastBeat = DateTime.UtcNow;
        switch (message["t"]?.GetValue<string>())
        {
            case Protocol.Hello:
                _running = true;
                Log.Write($"widget process {message["pid"]} running");
                StateChanged?.Invoke("running");
                break;
            case Protocol.Widget when message["root"] is { } root:
                if (_recovery is { } r && Restarts > 0)
                {
                    RecoveryMs[_recoveryKind] = r.Elapsed.TotalMilliseconds;
                    Log.Write($"widget process back after {_recoveryKind}: {r.Elapsed.TotalMilliseconds:0} ms");
                    _recovery = null;
                }
                double width = message["width"]?.GetValue<double>() ?? 80;
                WidgetUpdated?.Invoke(message["id"]?.GetValue<string>() ?? "", width, root);
                break;
        }
    }

    private void Check()
    {
        if (_disposed) return;
        var now = DateTime.UtcNow;
        if (_running && now - _lastBeat > Silence) Restart("silent for " + (now - _lastBeat).TotalSeconds.ToString("0.0") + " s");
        else if (!_running && now - _startedAt > StartLimit) Restart("didn't start");
    }

    private void Restart(string reason)
    {
        Log.Write("widget process restarting: " + reason);
        Stop();
        Restarts++;
        StartProcess();
    }

    private void Stop()
    {
        _cts?.Cancel();
        lock (_writeLock) _writer = null;
        try { _pipe?.Dispose(); } catch (IOException) { }
        try { if (_process is { HasExited: false }) _process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        _process?.Dispose();
        _process = null;
    }

    private void Send(string line)
    {
        lock (_writeLock)
        {
            try { _writer?.WriteLine(line); }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _watchdog.Stop();
        Stop();
    }
}
