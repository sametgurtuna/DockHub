using System.Text.Json.Nodes;
using DockHub.Core.Protocol;
using DockHub.Core.Settings;
using DockHub.Widgets.BuiltIn;

namespace DockHub.Widgets.Runtime;

/// <summary>
/// The widget process's side of the protocol: runs the widgets the dock asks for, passes presses and power changes
/// to them, and sends their views. Widgets are kept apart: one that throws is reported (and stopped after
/// <see cref="MaxErrors"/> errors) while the others go on. Transport-free: messages come in through Handle and go
/// out through the send callback, which must be safe to call from any thread.
/// </summary>
public sealed class WidgetRunner : IDisposable
{
    public const int MaxErrors = 3;

    private readonly Action<JsonObject> _send;
    private readonly IReadOnlyList<WidgetKind> _kinds;
    private readonly WidgetLoop _loop = new();
    private readonly Dictionary<string, Instance> _instances = [];
    private readonly Lock _gate = new();
    private WidgetGlobals _globals = WidgetGlobals.Default;
    private bool _saving;

    public WidgetRunner(Action<JsonObject> send, IReadOnlyList<WidgetKind>? kinds = null)
    {
        _send = send;
        _kinds = kinds ?? WidgetCatalog.BuiltIn;
        _loop.Failed += OnFailed;
    }

    /// <summary>Which widget has been running for how long, if the widget thread is busy.</summary>
    public (string Owner, TimeSpan For)? Busy => _loop.Busy;

    public JsonObject Hello() => WidgetProtocol.Message(WidgetProtocol.Hello, m =>
    {
        m["v"] = WidgetProtocol.Version;
        m["pid"] = Environment.ProcessId;
        m["types"] = new JsonArray([.. _kinds.Select(k => (JsonNode)k.Id)]);
        // Added within protocol 1 (older docks ignore it): each type's variants, the default first, for the dock's menus.
        m["variants"] = new JsonObject(_kinds.Select(k => KeyValuePair.Create(k.Id, (JsonNode?)new JsonArray([.. k.Variants.Select(v => (JsonNode)v)]))));
    });

    /// <summary>A message from the dock. Unknown types are ignored (a newer dock may send more).</summary>
    public void Handle(JsonObject message)
    {
        switch (WidgetProtocol.TypeOf(message))
        {
            case WidgetProtocol.Run:
                Run(message);
                break;
            case WidgetProtocol.Action when message.GetString("id") is { } id && message.GetString("action") is { } action:
                if (message.GetString("text") is { } text) Call(id, w => w.OnInput(action, text));
                else if (action is View.PanelOpened or View.PanelClosed) Call(id, w => w.OnPanel(action == View.PanelOpened));
                else Call(id, w => w.OnAction(action));
                break;
            case WidgetProtocol.Power:
                SetPower(message.GetBool("saving", false));
                break;
            case WidgetProtocol.Facts:
                AnswerFacts(message.GetBool("news", false));
                break;
        }
    }

    private void Run(JsonObject message)
    {
        var globals = WidgetGlobals.From(message["globals"] as JsonObject);
        // New globals (another clock format, a side edge): every widget starts again and draws for them.
        bool restartAll = globals != _globals;
        _globals = globals;
        bool saving = message.GetBool("saving", _saving);
        var wanted = new Dictionary<string, JsonObject>();
        if (message["instances"] is JsonArray list)
            foreach (var entry in list.OfType<JsonObject>())
                if (entry.GetString("id") is { Length: > 0 } id) wanted[id] = entry;

        lock (_gate)
        {
            foreach (var (id, instance) in _instances.ToList())
            {
                // Removed, or changed (another variant or settings from the dock): stopped, and started again below.
                if (!restartAll && wanted.TryGetValue(id, out var entry) && instance.SameAs(entry)) continue;
                _instances.Remove(id);
                StopInstance(instance);
            }
            _saving = saving;
            foreach (var (id, entry) in wanted)
            {
                if (_instances.ContainsKey(id)) continue;
                var kind = _kinds.FirstOrDefault(k => k.Id == entry.GetString("type"));
                if (kind is null)
                {
                    Error(id, $"no widget of type \"{entry.GetString("type")}\" here", disabled: true);
                    continue;
                }
                var instance = new Instance(this, id, kind, entry);
                _instances[id] = instance;
                _loop.Post(id, () =>
                {
                    instance.Widget = kind.Create();
                    instance.Widget.Attach(instance);
                    instance.Widget.Start();
                });
            }
        }
    }

    /// <summary>
    /// What the widgets know about today, gathered off the widget thread. Their settings are copied on it, where they
    /// change.
    /// </summary>
    private void AnswerFacts(bool news)
    {
        Instance[] instances;
        lock (_gate) instances = [.. _instances.Values];
        var globals = _globals;
        _loop.Post("", () =>
        {
            var widgets = instances.Select(i => new DailyFacts.Source(i.Kind.Id, (JsonObject)i.Settings.DeepClone(), i.Kind.Id is "todo" ? i.LoadData() : i.Kind.Id is "reminders" ? i.LoadData("reminders") : [])).ToList();
            _ = Task.Run(async () =>
            {
                var facts = await DailyFacts.Gather(widgets, news, globals.Code, DateTime.Now).ConfigureAwait(false);
                _send(WidgetProtocol.Message(WidgetProtocol.Facts, m =>
                {
                    foreach (var (name, value) in facts.ToList())
                    {
                        facts.Remove(name);
                        m[name] = value;
                    }
                }));
            });
        });
    }

    private void SetPower(bool saving)
    {
        List<Instance> instances;
        lock (_gate)
        {
            if (saving == _saving) return;
            _saving = saving;
            instances = [.. _instances.Values];
        }
        foreach (var instance in instances)
        {
            instance.Retime();
            Call(instance.Id, w => w.OnPowerChanged());
        }
    }

    /// <summary>Tests only: keeps the widget thread busy for good, as a widget stuck in a loop would.</summary>
    public void Hang() => _loop.Post("hang-test", () => Thread.Sleep(Timeout.Infinite));

    private void Call(string id, Action<Widget> call)
    {
        Instance? instance;
        lock (_gate) _instances.TryGetValue(id, out instance);
        if (instance is null) return;
        _loop.Post(id, () =>
        {
            if (!instance.Stopped && instance.Widget is { } widget) call(widget);
        });
    }

    private void StopInstance(Instance instance)
    {
        instance.StopTimers();
        _loop.Post(instance.Id, () =>
        {
            instance.Stopped = true;
            instance.Widget?.Stop();
        });
    }

    private void OnFailed(string owner, Exception e)
    {
        Instance? instance;
        lock (_gate) _instances.TryGetValue(owner, out instance);
        if (instance is null) return;
        int errors = Interlocked.Increment(ref instance.Errors);
        bool disable = errors >= MaxErrors;
        Error(owner, $"{e.GetType().Name}: {e.Message}", disable);
        if (disable)
        {
            lock (_gate) _instances.Remove(owner);
            instance.StopTimers();
            instance.Stopped = true;
        }
    }

    private void Error(string id, string text, bool disabled) => _send(WidgetProtocol.Message(WidgetProtocol.Error, m =>
    {
        m["id"] = id;
        m["message"] = text;
        if (disabled) m["disabled"] = true;
    }));

    /// <summary>Waits until the widget thread has run what was posted so far (tests).</summary>
    internal void Drain() => _loop.Drain(TimeSpan.FromSeconds(5));

    /// <summary>The periods of a widget's timers right now (tests).</summary>
    internal IReadOnlyList<TimeSpan> PeriodsOf(string id)
    {
        Instance? instance;
        lock (_gate) _instances.TryGetValue(id, out instance);
        return instance?.Periods ?? [];
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var instance in _instances.Values) StopInstance(instance);
            _instances.Clear();
        }
        _loop.Dispose();
    }

    /// <summary>One running widget and what it was given.</summary>
    private sealed class Instance(WidgetRunner runner, string id, WidgetKind kind, JsonObject entry) : IWidgetContext
    {
        private readonly List<Ticker> _tickers = [];
        private string? _lastView;

        public int Errors;

        public WidgetRunner Runner { get; } = runner;

        public Widget? Widget { get; set; }

        public volatile bool Stopped;

        public string Id { get; } = id;

        public string InstanceId => Id;

        public string Variant { get; } = kind.VariantOrDefault(entry.GetString("variant"));

        public JsonObject Settings { get; } = entry["settings"] is JsonObject s ? (JsonObject)s.DeepClone() : [];

        /// <summary>The app's globals, with this widget's own small layout if the dock sent one (a top bar across
        /// the screen while the dock stands on a side).</summary>
        public WidgetGlobals Globals => _compact is { } compact && compact != Runner._globals.Compact
            ? Runner._globals with { Compact = compact }
            : Runner._globals;

        private readonly bool? _compact = entry["compact"] is JsonValue c && c.TryGetValue<bool>(out bool value) ? value : null;

        public bool PowerSaving => Runner._saving;

        private readonly JsonObject _entryNode = (JsonObject)entry.DeepClone();
        private volatile string _entry = entry.ToJsonString();

        /// <summary>The dock's entry is what this instance runs with (its own saved settings included).</summary>
        public bool SameAs(JsonObject other) => other.ToJsonString() == _entry;

        public void Show(JsonObject view, double width, JsonObject? panel = null)
        {
            if (Stopped) return;
            var clean = ViewTree.Validate(view, out string? error);
            if (clean is null) throw new InvalidOperationException("view refused: " + error);
            JsonObject? cleanPanel = null;
            if (panel is not null && (cleanPanel = ViewTree.Validate(panel, out string? panelError)) is null)
                throw new InvalidOperationException("panel refused: " + panelError);
            width = Math.Clamp(double.IsFinite(width) ? width : 80, 24, 480);
            string text = clean.ToJsonString() + "|" + width + "|" + cleanPanel?.ToJsonString();
            if (text == _lastView) return;
            _lastView = text;
            Runner._send(WidgetProtocol.Message(WidgetProtocol.View, m =>
            {
                m["id"] = Id;
                m["width"] = width;
                m["root"] = clean;
                if (cleanPanel is not null) m["panel"] = cleanPanel;
            }));
        }

        /// <summary>Data files when the dock sent no data folder (tests): kept in memory.</summary>
        private static readonly Dictionary<string, string> s_memory = [];

        private string DataName(string? name)
        {
            name ??= Kind.Id + "-" + Id;
            return string.Concat(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_'));
        }

        public JsonObject LoadData(string? name = null)
        {
            string file = DataName(name);
            try
            {
                string? text;
                if (Globals.DataDir is { } dir)
                {
                    string path = Path.Combine(dir, file + ".json");
                    text = File.Exists(path) ? File.ReadAllText(path) : null;
                }
                else lock (s_memory) text = s_memory.GetValueOrDefault(file);
                return text is null ? [] : JsonNode.Parse(text, documentOptions: new() { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject ?? [];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                Log("data " + file + ": " + e.Message);
                return [];
            }
        }

        public void SaveData(JsonObject data, string? name = null)
        {
            string file = DataName(name);
            string text = data.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            if (Globals.DataDir is not { } dir)
            {
                lock (s_memory) s_memory[file] = text;
                return;
            }
            try
            {
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, file + ".json"), temp = path + ".tmp";
                File.WriteAllText(temp, text);
                File.Move(temp, path, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log("data " + file + ": " + e.Message);
            }
        }

        public JsonObject? SettingsOf(string type)
        {
            lock (Runner._gate)
                return Runner._instances.Values.FirstOrDefault(i => i.Kind.Id == type)?.Settings;
        }

        public WidgetKind Kind { get; } = kind;

        public void Run<T>(Func<Task<T>> work, Action<T> done, Action<Exception>? failed = null)
        {
            Task.Run(work).ContinueWith(task =>
            {
                if (Stopped) return;
                Runner._loop.Post(Id, () =>
                {
                    if (Stopped) return;
                    if (task.IsCompletedSuccessfully) done(task.Result);
                    else failed?.Invoke(task.Exception?.GetBaseException() ?? new OperationCanceledException());
                });
            }, TaskScheduler.Default);
        }

        public void SaveSettings()
        {
            var copy = (JsonObject)Settings.DeepClone();
            // The dock writes these into config.json and sends them back in its next run: that is no change.
            lock (_entryNode)
            {
                _entryNode["settings"] = copy.DeepClone();
                _entry = _entryNode.ToJsonString();
            }
            Runner._send(WidgetProtocol.Message(WidgetProtocol.Save, m =>
            {
                m["id"] = Id;
                m["settings"] = copy;
            }));
        }

        public IDisposable Every(TimeSpan interval, Action tick, bool followsPower = true)
        {
            var ticker = new Ticker(this, interval, tick, followsPower);
            lock (_tickers) _tickers.Add(ticker);
            return ticker;
        }

        public void Log(string message) => DockHub.Core.Diagnostics.Log.Info($"widget {Id}: {message}");

        public void Notify(string title, string body = "")
        {
            if (Stopped) return;
            Runner._send(WidgetProtocol.Message(WidgetProtocol.Notify, m =>
            {
                m["id"] = Id;
                m["title"] = title;
                m["body"] = body;
            }));
        }

        public void Report(string name, bool on)
        {
            if (Stopped) return;
            Runner._send(WidgetProtocol.Message(WidgetProtocol.State, m =>
            {
                m["id"] = Id;
                m["name"] = name;
                m["on"] = on;
            }));
        }

        public void Retime()
        {
            lock (_tickers) foreach (var ticker in _tickers) ticker.Retime();
        }

        public IReadOnlyList<TimeSpan> Periods
        {
            get { lock (_tickers) return [.. _tickers.Select(t => t.Period)]; }
        }

        public void StopTimers()
        {
            lock (_tickers)
            {
                foreach (var ticker in _tickers) ticker.Dispose();
                _tickers.Clear();
            }
        }

        /// <summary>A timer whose ticks run on the widget thread, at most one waiting at a time.</summary>
        private sealed class Ticker : IDisposable
        {
            private readonly Instance _owner;
            private readonly TimeSpan _interval;
            private readonly Action _tick;
            private readonly bool _followsPower;
            private readonly Timer _timer;
            private int _pending;

            public Ticker(Instance owner, TimeSpan interval, Action tick, bool followsPower)
            {
                _owner = owner;
                _interval = interval < TimeSpan.FromMilliseconds(100) ? TimeSpan.FromMilliseconds(100) : interval;
                _tick = tick;
                _followsPower = followsPower;
                _timer = new Timer(_ => Fire());
                Retime();
            }

            public TimeSpan Period { get; private set; }

            public void Retime()
            {
                var period = _followsPower && _owner.PowerSaving ? _interval * 3 : _interval;
                Period = period;
                try { _timer.Change(period, period); }
                catch (ObjectDisposedException) { }
            }

            private void Fire()
            {
                if (_owner.Stopped || Interlocked.Exchange(ref _pending, 1) == 1) return;
                _owner.Runner._loop.Post(_owner.Id, () =>
                {
                    Volatile.Write(ref _pending, 0);
                    if (!_owner.Stopped) _tick();
                });
            }

            public void Dispose() => _timer.Dispose();
        }
    }
}
