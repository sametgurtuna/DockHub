using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json.Nodes;
using DockHub.Spike.Shared;
using Microsoft.UI.Dispatching;

namespace DockHub.Spike;

/// <summary>
/// Starts the widget process, talks to it over a named pipe (local, current user only, no network) and keeps it
/// alive: if it exits, or sends no heartbeat for two seconds, it is killed and started again. The dock never waits on it.
/// Heartbeats and the watchdog stay off the UI thread: an idle dock's UI thread only wakes when a widget changes.
/// </summary>
internal sealed class WidgetHostClient : IDisposable
{
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(6);

    private readonly DispatcherQueue _ui;
    private readonly Timer _watchdog;
    private readonly object _writeLock = new();
    private Process? _process;
    private NamedPipeServerStream? _pipe;
    private StreamWriter? _writer;
    private CancellationTokenSource? _cts;
    private int _generation;
    // Read by the watchdog off the UI thread.
    private long _lastBeatTicks;
    private long _startedAtTicks;
    private volatile bool _running;
    private int _restartQueued;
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
        _watchdog = new Timer(_ => Check());
    }

    public void Start()
    {
        StartProcess();
        _watchdog.Change(TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500));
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
        Volatile.Write(ref _startedAtTicks, DateTime.UtcNow.Ticks);
        Volatile.Write(ref _restartQueued, 0);
        string exe = Path.Combine(AppContext.BaseDirectory, "DockHub.Spike.WidgetHost.exe");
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
                Volatile.Write(ref _lastBeatTicks, DateTime.UtcNow.Ticks);
                if (_running && message["t"]?.GetValue<string>() == Protocol.Heartbeat) continue;
                _ui.TryEnqueue(() => { if (generation == _generation) Handle(message); });
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    private void Handle(JsonNode message)
    {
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

    /// <summary>On a pool thread every half second; touches the UI thread only to restart.</summary>
    private void Check()
    {
        if (_disposed) return;
        var now = DateTime.UtcNow;
        var silent = now - new DateTime(Volatile.Read(ref _lastBeatTicks), DateTimeKind.Utc);
        var starting = now - new DateTime(Volatile.Read(ref _startedAtTicks), DateTimeKind.Utc);
        string? reason = _running && silent > Silence ? "silent for " + silent.TotalSeconds.ToString("0.0") + " s"
            : !_running && starting > StartLimit ? "didn't start"
            : null;
        if (reason is null || Interlocked.Exchange(ref _restartQueued, 1) == 1) return;
        int generation = _generation;
        _ui.TryEnqueue(() => { if (generation == _generation && !_disposed) Restart(reason); });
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
        _watchdog.Dispose();
        Stop();
    }
}
