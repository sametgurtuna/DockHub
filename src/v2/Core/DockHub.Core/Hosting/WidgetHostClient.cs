using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DockHub.Core.Diagnostics;
using DockHub.Core.Protocol;

namespace DockHub.Core.Hosting;

/// <summary>
/// The dock's side of the widget process: starts it, talks to it over a named pipe only the current user can open,
/// and keeps it alive. If it exits, crashes or stops sending heartbeats, it is killed and started again, and the
/// widgets come back by themselves. A widget the host names as stuck twice, or stops for errors, is left out from
/// then on. After five restarts within a minute it gives up (<see cref="HostState.Failed"/>). The dock never waits on it.
/// </summary>
public sealed class WidgetHostClient : IDisposable
{
    public static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(8);
    public const int RestartsPerMinute = 5;
    public const int StuckLimit = 2;

    private readonly Func<string, ProcessStartInfo> _startInfo;
    private readonly Lock _gate = new();
    private readonly Timer _watchdog;
    private readonly Dictionary<string, int> _stuck = [];
    private readonly HashSet<string> _quarantined = [];
    private readonly Queue<long> _restartTimes = new();
    private readonly Dictionary<string, double> _recovery = [];
    private HashSet<string> _types = [];
    private Dictionary<string, IReadOnlyList<string>> _variants = [];
    private Process? _process;
    private NamedPipeServerStream? _pipe;
    private StreamWriter? _writer;
    private CancellationTokenSource? _cancel;
    private int _generation;
    private long _startedAt;
    private long _lastBeat;
    private bool _running;
    private bool _disposed;
    private JsonObject _run = WidgetProtocol.Message(WidgetProtocol.Run, m => m["instances"] = new JsonArray());
    private (string Kind, long At, int Restarts)? _fault;

    /// <param name="startInfo">How to start the host for a pipe name (the dock passes its own folder's exe).</param>
    public WidgetHostClient(Func<string, ProcessStartInfo> startInfo)
    {
        _startInfo = startInfo;
        _watchdog = new Timer(_ => Check());
    }

    public event Action<HostEvent>? Event;

    public HostState State { get; private set; } = HostState.Stopped;

    public int Restarts { get; private set; }

    public int? ProcessId
    {
        get
        {
            lock (_gate)
            {
                try { return _process is { HasExited: false } p ? p.Id : null; }
                catch (InvalidOperationException) { return null; }
            }
        }
    }

    /// <summary>For the crash and hang tests: milliseconds from the fault to the first widget view after the restart.</summary>
    public IReadOnlyDictionary<string, double> RecoveryMs
    {
        get { lock (_gate) return new Dictionary<string, double>(_recovery); }
    }

    public IReadOnlyCollection<string> Quarantined
    {
        get { lock (_gate) return [.. _quarantined]; }
    }

    /// <summary>
    /// The widget types the host said it has (empty until it first said hello). Widgets of other types are never
    /// sent to it: the dock keeps them in config.json and doesn't show them.
    /// </summary>
    public IReadOnlyCollection<string> Types
    {
        get { lock (_gate) return [.. _types]; }
    }

    /// <summary>A widget type's variants, the default first; empty when the host didn't say.</summary>
    public IReadOnlyList<string> VariantsOf(string type)
    {
        lock (_gate) return _variants.TryGetValue(type, out var list) ? list : [];
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || State != HostState.Stopped) return;
            StartProcess();
        }
        _watchdog.Change(TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500));
    }

    /// <summary>Exactly these widgets should run (the host starts, stops and restarts what differs).</summary>
    public void Run(IReadOnlyList<WidgetInstance> instances, JsonObject? globals, bool saving)
    {
        var list = new JsonArray();
        foreach (var instance in instances)
        {
            var entry = new JsonObject { ["id"] = instance.Id, ["type"] = instance.Type };
            if (instance.Variant is not null) entry["variant"] = instance.Variant;
            if (instance.Settings is not null) entry["settings"] = instance.Settings.DeepClone();
            if (instance.Place is not null) entry["place"] = instance.Place;
            if (instance.Compact is { } compact) entry["compact"] = compact;
            list.Add(entry);
        }
        lock (_gate)
        {
            _run = WidgetProtocol.Message(WidgetProtocol.Run, m =>
            {
                m["instances"] = list;
                m["globals"] = globals?.DeepClone() ?? new JsonObject();
                m["saving"] = saving;
            });
            if (_running) SendRun();
        }
    }

    public void Press(string id, string action, string? text = null) => Send(WidgetProtocol.Message(WidgetProtocol.Action, m =>
    {
        m["id"] = id;
        m["action"] = action;
        if (text is not null) m["text"] = text.Length > 2000 ? text[..2000] : text;
    }));

    /// <summary>Asks what the widgets know about today; a <see cref="WidgetFactsEvent"/> follows if a host runs.</summary>
    public void AskFacts(bool news) => Send(WidgetProtocol.Message(WidgetProtocol.Facts, m => m["news"] = news));

    public void SetPower(bool saving)
    {
        lock (_gate) _run["saving"] = saving;
        Send(WidgetProtocol.Message(WidgetProtocol.Power, m => m["saving"] = saving));
    }

    /// <summary>Tests: crashes ("crash") or hangs ("hang") the widget process and measures how long the widgets take to come back.</summary>
    public void Fault(string kind)
    {
        lock (_gate) _fault = (kind, Stopwatch.GetTimestamp(), Restarts);
        Log.Info($"widget process: {kind} test");
        Send(WidgetProtocol.Message(WidgetProtocol.Fault, m => m["kind"] = kind));
    }

    // ------------------------------------------------------------------ Process

    private void StartProcess()
    {
        int generation = ++_generation;
        string name = "dockhub-widgets-" + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var cancel = new CancellationTokenSource();
        _pipe = pipe;
        _cancel = cancel;
        _writer = null;
        _running = false;
        _startedAt = Stopwatch.GetTimestamp();
        SetState(Restarts == 0 ? HostState.Starting : HostState.Restarting, null);
        var reading = ReadAsync(pipe, generation, cancel.Token);
        try
        {
            var process = Process.Start(_startInfo(name));
            if (process is not null)
            {
                process.EnableRaisingEvents = true;
                // Never handled on the thread that raises it: that thread can hold a lock Process.Dispose needs,
                // while Restart waits for ours (a deadlock seen on Linux).
                // What it said last (which widget was stuck) may still be in the pipe: read to its end first.
                process.Exited += (_, _) => _ = Task.WhenAny(reading, Task.Delay(1000)).ContinueWith(_ => Restart(generation, "exited"),
                    CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                _process = process;
            }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            Log.Error("widget process didn't start", e);
        }
    }

    private async Task ReadAsync(NamedPipeServerStream pipe, int generation, CancellationToken cancel)
    {
        try
        {
            await pipe.WaitForConnectionAsync(cancel).ConfigureAwait(false);
            lock (_gate)
            {
                if (generation != _generation) return;
                _writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            }
            var reader = new LineReader(pipe);
            while (!cancel.IsCancellationRequested && await reader.ReadLineAsync(cancel).ConfigureAwait(false) is { } line)
            {
                JsonObject? message;
                try { message = JsonNode.Parse(line) as JsonObject; }
                catch (JsonException) { continue; }
                if (message is not null) Handle(message, generation);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // The watchdog notices.
        }
    }

    private void Handle(JsonObject message, int generation)
    {
        HostEvent? raised = null;
        lock (_gate)
        {
            if (generation != _generation || _disposed) return;
            _lastBeat = Stopwatch.GetTimestamp();
            switch (WidgetProtocol.TypeOf(message))
            {
                case WidgetProtocol.Hello:
                    int version = message["v"] is JsonValue v && v.TryGetValue(out int n) ? n : 0;
                    if (version != WidgetProtocol.Version)
                    {
                        Fail($"the widget process speaks protocol {version}, the dock {WidgetProtocol.Version}");
                        return;
                    }
                    _running = true;
                    if (message["types"] is JsonArray types)
                        _types = [.. types.OfType<JsonValue>().Select(t => t.TryGetValue(out string? name) ? name : null).OfType<string>()];
                    if (message["variants"] is JsonObject variants)
                        _variants = variants.Where(p => p.Value is JsonArray).ToDictionary(
                            p => p.Key,
                            p => (IReadOnlyList<string>)[.. ((JsonArray)p.Value!).OfType<JsonValue>().Select(v => v.TryGetValue(out string? name) ? name : null).OfType<string>()]);
                    Log.Info($"widget process {message["pid"]} running, {_types.Count} widget types");
                    SendRun();
                    SetState(HostState.Running, null);
                    return;
                case WidgetProtocol.View when Text(message, "id") is { } id:
                    var root = ViewTree.Validate(message["root"], out string? error);
                    if (root is null)
                    {
                        raised = new WidgetErrorEvent(id, "view refused: " + error, false);
                        break;
                    }
                    if (_fault is { } f && Restarts > f.Restarts)
                    {
                        _recovery[f.Kind] = Stopwatch.GetElapsedTime(f.At).TotalMilliseconds;
                        Log.Info($"widgets back {_recovery[f.Kind]:0} ms after the {f.Kind} test");
                        _fault = null;
                    }
                    double width = message["width"] is JsonValue w && w.TryGetValue(out double d) ? d : 80;
                    JsonObject? panel = null;
                    if (message["panel"] is JsonObject sent && (panel = ViewTree.Validate(sent, out string? panelError)) is null)
                        Log.Warn($"widget {id}: panel refused: {panelError}");
                    raised = new WidgetViewEvent(id, width, root, panel);
                    break;
                case WidgetProtocol.Error when Text(message, "id") is { } id:
                    bool disabled = message["disabled"] is JsonValue dv && dv.TryGetValue(out bool b) && b;
                    if (message["stuck"] is JsonValue sv && sv.TryGetValue(out bool stuck) && stuck)
                        disabled |= (_stuck[id] = _stuck.GetValueOrDefault(id) + 1) >= StuckLimit;
                    if (disabled && _quarantined.Add(id)) RemoveFromRun(id);
                    string text = Text(message, "message") ?? "";
                    Log.Warn($"widget {id}: {text}{(disabled ? " (stopped)" : "")}");
                    raised = new WidgetErrorEvent(id, text, disabled);
                    break;
                case WidgetProtocol.Notify when Text(message, "id") is { } id && Text(message, "title") is { Length: > 0 } title:
                    // Short, plain text: a widget can't flood the screen with a novel.
                    string body = Text(message, "body") ?? "";
                    raised = new WidgetNotifyEvent(id, title.Length > 80 ? title[..80] : title, body.Length > 240 ? body[..240] : body);
                    break;
                case WidgetProtocol.State when Text(message, "id") is { } id && Text(message, "name") is { } name:
                    raised = new WidgetStateEvent(id, name, message["on"] is JsonValue ov && ov.TryGetValue(out bool on) && on);
                    break;
                case WidgetProtocol.Facts:
                    raised = new WidgetFactsEvent(Lines(message, "calendar"), Lines(message, "todos"), Text(message, "weather"),
                        Lines(message, "reminders"), Lines(message, "headlines"));
                    break;
                case WidgetProtocol.Save when Text(message, "id") is { } id && message["settings"] is JsonObject settings:
                    raised = new WidgetSaveEvent(id, (JsonObject)settings.DeepClone());
                    UpdateRunSettings(id, settings);
                    break;
            }
        }
        if (raised is not null) Event?.Invoke(raised);
    }

    private static List<string> Lines(JsonObject o, string name) => o[name] is JsonArray list
        ? [.. list.OfType<JsonValue>().Select(v => v.TryGetValue(out string? s) ? s : null).OfType<string>().Where(s => s.Trim().Length > 0).Take(12).Select(s => s.Length > 200 ? s[..200] : s)]
        : [];

    private static string? Text(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    private void SendRun()
    {
        var run = (JsonObject)_run.DeepClone();
        if (run["instances"] is JsonArray list)
            foreach (var entry in list.OfType<JsonObject>().Where(Excluded).ToList())
                list.Remove(entry);
        Write(run);
    }

    private bool Excluded(JsonObject entry)
        => _quarantined.Contains(Text(entry, "id") ?? "") || (_types.Count > 0 && !_types.Contains(Text(entry, "type") ?? ""));

    private void RemoveFromRun(string id)
    {
        if (_running) SendRun();
    }

    /// <summary>So a restarted host starts the widget with what it saved, not with what it was first given.</summary>
    private void UpdateRunSettings(string id, JsonObject settings)
    {
        if (_run["instances"] is not JsonArray list) return;
        foreach (var entry in list.OfType<JsonObject>())
            if (Text(entry, "id") == id) entry["settings"] = settings.DeepClone();
    }

    private void Send(JsonObject message)
    {
        lock (_gate) Write(message);
    }

    private void Write(JsonObject message)
    {
        try { _writer?.WriteLine(WidgetProtocol.Serialize(message)); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The watchdog notices.
        }
    }

    private void Check()
    {
        int generation;
        string? reason = null;
        lock (_gate)
        {
            if (_disposed || State is HostState.Failed or HostState.Stopped) return;
            generation = _generation;
            if (_running && Stopwatch.GetElapsedTime(_lastBeat) > WidgetProtocol.SilenceLimit)
                reason = $"silent for {Stopwatch.GetElapsedTime(_lastBeat).TotalSeconds:0.0} s";
            else if (!_running && Stopwatch.GetElapsedTime(_startedAt) > StartLimit)
                reason = "didn't start";
        }
        if (reason is not null) Restart(generation, reason);
    }

    private void Restart(int generation, string reason)
    {
        lock (_gate)
        {
            if (_disposed || generation != _generation || State is HostState.Failed or HostState.Stopped) return;
            Log.Warn("widget process restarting: " + reason);
            StopProcess();
            long now = Stopwatch.GetTimestamp();
            _restartTimes.Enqueue(now);
            while (_restartTimes.Count > 0 && Stopwatch.GetElapsedTime(_restartTimes.Peek(), now) > TimeSpan.FromMinutes(1)) _restartTimes.Dequeue();
            if (_restartTimes.Count > RestartsPerMinute)
            {
                Fail($"it stopped {_restartTimes.Count} times within a minute");
                return;
            }
            Restarts++;
            StartProcess();
        }
    }

    private void Fail(string reason)
    {
        Log.Error("widget process given up: " + reason);
        StopProcess();
        _generation++;
        SetState(HostState.Failed, reason);
    }

    private void SetState(HostState state, string? reason)
    {
        State = state;
        // Raised outside the caller's lock would be nicer; the dock only queues it to its UI thread.
        Event?.Invoke(new HostStateEvent(state, reason));
    }

    private void StopProcess()
    {
        _running = false;
        _cancel?.Cancel();
        _writer = null;
        try { _pipe?.Dispose(); }
        catch (IOException) { }
        try
        {
            if (_process is { HasExited: false }) _process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // Already gone.
        }
        _process?.Dispose();
        _process = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            StopProcess();
            State = HostState.Stopped;
        }
        _watchdog.Dispose();
    }
}
